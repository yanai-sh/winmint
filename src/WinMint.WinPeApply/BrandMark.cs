using System.Drawing;
using System.Globalization;
using System.Text;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace WinMint.WinPeApply;

/// <summary>
/// Pure-GDI renderer for the WinMint brand mark parsed from embedded <c>assets/brand/readme/dark.svg</c>.
/// Uses only WinPE-safe <c>gdi32.dll</c> path primitives (no Direct2D, Direct3D, or COM).
/// </summary>
internal static class BrandMark
{
    internal const int MarkSize = 120;
    internal const string ResourceName = "WinMint.WinPeApply.BrandMark.svg";

    // Solid fills in the lockup are the icon plus the two wordmark i-dots.
    // The icon starts span about 370 user units; the next solid fill is the WIN i-dot, much further right.
    private const float IconClusterReach = 500f;

    private static readonly MarkShape[] Cached = Parse(ReadEmbedded());

    internal static MarkShape[] Shapes => Cached;

    internal static void Draw(HDC hdc, int cx, int cy) => Draw(hdc, cx, cy, MarkSize);

    internal static MarkPlacement Placement(int size)
    {
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        bool any = false;
        foreach (MarkShape shape in Shapes)
        {
            foreach (MarkFigure figure in shape.Figures)
            {
                Include(ref minX, ref minY, ref maxX, ref maxY, figure.StartX, figure.StartY);
                any = true;
                foreach (MarkSeg seg in figure.Segs)
                {
                    if (!seg.IsLine)
                    {
                        Include(ref minX, ref minY, ref maxX, ref maxY, seg.X1, seg.Y1);
                        Include(ref minX, ref minY, ref maxX, ref maxY, seg.X2, seg.Y2);
                    }

                    Include(ref minX, ref minY, ref maxX, ref maxY, seg.X, seg.Y);
                }
            }
        }

        float span = MathF.Max(maxX - minX, maxY - minY);
        if (!any || span <= 0)
        {
            throw new InvalidOperationException("Brand mark has no extent.");
        }

        return new MarkPlacement(size / span, (minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
    }

    internal static byte[] EmbeddedSvg()
    {
        using Stream stream = OpenEmbedded();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    internal static MarkShape[] Parse(string svg)
    {
        List<(uint Rgb, string Data, float StartX)> solids = [];
        for (int pos = 0; ;)
        {
            int at = svg.IndexOf("<path", pos, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            int end = svg.IndexOf('>', at);
            if (end < 0)
            {
                break;
            }

            ReadOnlySpan<char> tag = svg.AsSpan(at, end - at);
            pos = end + 1;
            if (!TryAttr(tag, "fill", out ReadOnlySpan<char> fill)
                || !TryAttr(tag, "d", out ReadOnlySpan<char> data)
                || fill.Length != 7
                || fill[0] != '#'
                || !uint.TryParse(fill[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)
                || !TryStartX(data, out float startX))
            {
                continue;
            }

            solids.Add((rgb, new string(data), startX));
        }

        if (solids.Count == 0)
        {
            throw new InvalidOperationException("Brand lockup has no solid-fill paths.");
        }

        float origin = solids.Min(static solid => solid.StartX);
        List<MarkShape> mark = [];
        foreach ((uint rgb, string data, float startX) in solids)
        {
            if (startX > (origin + IconClusterReach))
            {
                continue;
            }

            mark.Add(new MarkShape(rgb, ParsePath(data)));
        }

        return mark.Count > 0
            ? [.. mark]
            : throw new InvalidOperationException("Brand lockup mark cluster is empty.");
    }

    /// <summary>Off-screen paint of the boot-splash mark for tests. Trimmed out of AOT builds.</summary>
    internal static uint[] Rasterize(int canvas, int markSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(canvas);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(markSize);

        HDC screen = PInvoke.GetDC(HWND.Null);
        if (screen.IsNull)
        {
            throw new InvalidOperationException("GetDC failed.");
        }

        HDC mem = default;
        HBITMAP bmp = default;
        HGDIOBJ previous = default;
        try
        {
            mem = PInvoke.CreateCompatibleDC(screen);
            bmp = mem.IsNull ? default : PInvoke.CreateCompatibleBitmap(screen, canvas, canvas);
            if (mem.IsNull || bmp.IsNull)
            {
                throw new InvalidOperationException("Off-screen GDI surface creation failed.");
            }

            previous = PInvoke.SelectObject(mem, bmp);
            HBRUSH black = PInvoke.CreateSolidBrush(new COLORREF(0));
            HGDIOBJ prevBrush = PInvoke.SelectObject(mem, black);
            _ = PInvoke.PatBlt(mem, 0, 0, canvas, canvas, ROP_CODE.PATCOPY);
            _ = PInvoke.SelectObject(mem, prevBrush);
            _ = PInvoke.DeleteObject(black);

            Draw(mem, canvas / 2, canvas / 2, markSize);

            uint[] pixels = new uint[canvas * canvas];
            for (int y = 0; y < canvas; y++)
            {
                for (int x = 0; x < canvas; x++)
                {
                    uint value = PInvoke.GetPixel(mem, x, y).Value;
                    if (value == 0xFFFFFFFFu)
                    {
                        throw new InvalidOperationException($"GetPixel failed at {x},{y}.");
                    }

                    pixels[(y * canvas) + x] = value;
                }
            }

            return pixels;
        }
        finally
        {
            if (!previous.IsNull && !mem.IsNull)
            {
                _ = PInvoke.SelectObject(mem, previous);
            }

            if (!bmp.IsNull)
            {
                _ = PInvoke.DeleteObject(bmp);
            }

            if (!mem.IsNull)
            {
                _ = PInvoke.DeleteDC(mem);
            }

            _ = PInvoke.ReleaseDC(HWND.Null, screen);
        }
    }

    internal static uint ToColorRef(uint rgb) =>
        ((rgb & 0xFFu) << 16) | (rgb & 0x00FF00u) | ((rgb >> 16) & 0xFFu);

    private static void Draw(HDC hdc, int cx, int cy, int size)
    {
        MarkPlacement place = Placement(size);
        Span<Point> curve = stackalloc Point[3];
        foreach (MarkShape shape in Shapes)
        {
            if (!PInvoke.BeginPath(hdc))
            {
                continue;
            }

            foreach (MarkFigure figure in shape.Figures)
            {
                _ = PInvoke.MoveToEx(hdc, place.MapX(figure.StartX, cx), place.MapY(figure.StartY, cy));
                foreach (MarkSeg seg in figure.Segs)
                {
                    if (seg.IsLine)
                    {
                        _ = PInvoke.LineTo(hdc, place.MapX(seg.X, cx), place.MapY(seg.Y, cy));
                    }
                    else
                    {
                        curve[0] = new Point(place.MapX(seg.X1, cx), place.MapY(seg.Y1, cy));
                        curve[1] = new Point(place.MapX(seg.X2, cx), place.MapY(seg.Y2, cy));
                        curve[2] = new Point(place.MapX(seg.X, cx), place.MapY(seg.Y, cy));
                        _ = PInvoke.PolyBezierTo(hdc, curve);
                    }
                }

                _ = PInvoke.CloseFigure(hdc);
            }

            if (!PInvoke.EndPath(hdc))
            {
                _ = PInvoke.AbortPath(hdc);
                continue;
            }

            HBRUSH brush = PInvoke.CreateSolidBrush(new COLORREF(ToColorRef(shape.Rgb)));
            HGDIOBJ old = PInvoke.SelectObject(hdc, brush);
            _ = PInvoke.SetPolyFillMode(hdc, CREATE_POLYGON_RGN_MODE.WINDING);
            _ = PInvoke.FillPath(hdc);
            _ = PInvoke.SelectObject(hdc, old);
            _ = PInvoke.DeleteObject(brush);
        }
    }

    private static void Include(ref float minX, ref float minY, ref float maxX, ref float maxY, float x, float y)
    {
        minX = MathF.Min(minX, x);
        minY = MathF.Min(minY, y);
        maxX = MathF.Max(maxX, x);
        maxY = MathF.Max(maxY, y);
    }

    private static string ReadEmbedded()
    {
        using Stream stream = OpenEmbedded();
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static Stream OpenEmbedded() =>
        typeof(BrandMark).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Missing embedded brand mark " + ResourceName + ".");

    private static bool TryAttr(ReadOnlySpan<char> tag, string name, out ReadOnlySpan<char> value)
    {
        string key = name + "=\"";
        int at = tag.IndexOf(key, StringComparison.Ordinal);
        if (at < 0)
        {
            value = default;
            return false;
        }

        at += key.Length;
        int end = tag[at..].IndexOf('"');
        if (end < 0)
        {
            value = default;
            return false;
        }

        value = tag.Slice(at, end);
        return true;
    }

    private static bool TryStartX(ReadOnlySpan<char> data, out float x)
    {
        x = 0;
        int i = 0;
        Skip(data, ref i);
        if (i >= data.Length || data[i] is not ('M' or 'm'))
        {
            return false;
        }

        i++;
        return TryRead(data, ref i, out x) && TryRead(data, ref i, out _);
    }

    private static MarkFigure[] ParsePath(string data)
    {
        ReadOnlySpan<char> d = data.AsSpan();
        List<MarkFigure> figures = [];
        List<MarkSeg> segs = [];
        float sx = 0, sy = 0, x = 0, y = 0;
        bool open = false, hasPoint = false;
        char repeat = '\0';
        int i = 0;

        void Flush()
        {
            if (open && segs.Count > 0)
            {
                figures.Add(new MarkFigure(sx, sy, [.. segs]));
            }

            segs.Clear();
            open = false;
        }

        void EnsureOpen()
        {
            if (!hasPoint)
            {
                throw new InvalidOperationException("Brand mark path segment before moveto.");
            }

            if (!open)
            {
                sx = x;
                sy = y;
                open = true;
            }
        }

        while (true)
        {
            Skip(d, ref i);
            if (i >= d.Length)
            {
                break;
            }

            char cmd;
            if (IsCommand(d[i]))
            {
                cmd = d[i++];
                repeat = cmd switch { 'M' => 'L', 'm' => 'l', 'Z' or 'z' => '\0', _ => cmd };
            }
            else if (repeat != '\0')
            {
                cmd = repeat;
            }
            else
            {
                throw new InvalidOperationException("Brand mark path expected a command.");
            }

            bool rel = char.IsLower(cmd);
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    (float mx, float my) = ReadPair(d, ref i);
                    Flush();
                    sx = x = rel && hasPoint ? x + mx : mx;
                    sy = y = rel && hasPoint ? y + my : my;
                    open = true;
                    hasPoint = true;
                    repeat = rel ? 'l' : 'L';
                    break;
                case 'L':
                    (float lx, float ly) = ReadPair(d, ref i);
                    EnsureOpen();
                    x = rel ? x + lx : lx;
                    y = rel ? y + ly : ly;
                    segs.Add(MarkSeg.LineTo(x, y));
                    break;
                case 'H':
                    float hx = ReadOne(d, ref i);
                    EnsureOpen();
                    x = rel ? x + hx : hx;
                    segs.Add(MarkSeg.LineTo(x, y));
                    break;
                case 'V':
                    float vy = ReadOne(d, ref i);
                    EnsureOpen();
                    y = rel ? y + vy : vy;
                    segs.Add(MarkSeg.LineTo(x, y));
                    break;
                case 'C':
                    (float x1, float y1) = ReadPair(d, ref i);
                    (float x2, float y2) = ReadPair(d, ref i);
                    (float cx, float cy) = ReadPair(d, ref i);
                    EnsureOpen();
                    if (rel)
                    {
                        x1 += x;
                        y1 += y;
                        x2 += x;
                        y2 += y;
                        cx += x;
                        cy += y;
                    }

                    segs.Add(MarkSeg.Curve(x1, y1, x2, y2, cx, cy));
                    x = cx;
                    y = cy;
                    break;
                case 'Z':
                    if (!open && !hasPoint)
                    {
                        throw new InvalidOperationException("Brand mark closepath before moveto.");
                    }

                    Flush();
                    x = sx;
                    y = sy;
                    repeat = '\0';
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported brand mark path command '{cmd}'.");
            }
        }

        Flush();
        return figures.Count > 0
            ? [.. figures]
            : throw new InvalidOperationException("Brand mark path has no figure.");
    }

    private static bool IsCommand(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');

    private static void Skip(ReadOnlySpan<char> data, ref int i)
    {
        while (i < data.Length && data[i] is ' ' or '\t' or '\r' or '\n' or ',')
        {
            i++;
        }
    }

    private static float ReadOne(ReadOnlySpan<char> data, ref int i) =>
        TryRead(data, ref i, out float value)
            ? value
            : throw new InvalidOperationException("Brand mark path expected a number.");

    private static (float X, float Y) ReadPair(ReadOnlySpan<char> data, ref int i) =>
        (ReadOne(data, ref i), ReadOne(data, ref i));

    private static bool TryRead(ReadOnlySpan<char> data, ref int i, out float value)
    {
        value = 0;
        Skip(data, ref i);
        if (i >= data.Length || IsCommand(data[i]))
        {
            return false;
        }

        int start = i;
        if (data[i] is '+' or '-')
        {
            i++;
        }

        bool any = false;
        while (i < data.Length && data[i] is >= '0' and <= '9')
        {
            any = true;
            i++;
        }

        if (i < data.Length && data[i] == '.')
        {
            i++;
            while (i < data.Length && data[i] is >= '0' and <= '9')
            {
                any = true;
                i++;
            }
        }

        if (!any || !float.TryParse(
            data[start..i],
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value))
        {
            i = start;
            return false;
        }

        return true;
    }
}

internal sealed class MarkShape(uint rgb, MarkFigure[] figures)
{
    internal uint Rgb { get; } = rgb;

    internal MarkFigure[] Figures { get; } = figures;
}

internal sealed class MarkFigure(float startX, float startY, MarkSeg[] segs)
{
    internal float StartX { get; } = startX;

    internal float StartY { get; } = startY;

    internal MarkSeg[] Segs { get; } = segs;
}

internal readonly record struct MarkSeg(bool IsLine, float X1, float Y1, float X2, float Y2, float X, float Y)
{
    internal static MarkSeg LineTo(float x, float y) => new(true, 0, 0, 0, 0, x, y);

    internal static MarkSeg Curve(float x1, float y1, float x2, float y2, float x, float y) =>
        new(false, x1, y1, x2, y2, x, y);
}

internal readonly record struct MarkPlacement(float Scale, float MidX, float MidY)
{
    internal int MapX(float x, int cx) => (int)MathF.Round(cx + ((x - MidX) * Scale));

    internal int MapY(float y, int cy) => (int)MathF.Round(cy + ((y - MidY) * Scale));
}
