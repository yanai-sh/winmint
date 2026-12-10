using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WinMint.WinPeApply;

/// <summary>
/// Fullscreen black boot surface for the WinPE apply. The desktop itself is the black
/// <c>winpe.jpg</c> in the image; this window paints the WinMint mark and a progress row on that field.
/// </summary>
internal static class ApplyBootSplash
{
    internal const string EscapeVariable = "WINMINT_SPLASH_ESCAPE";

    private static int s_escapeRequested;

    internal static bool EscapeRequested => Volatile.Read(ref s_escapeRequested) != 0;

    internal static string LastStatusLine(string text)
    {
        string chosen = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0)
            {
                chosen = line;
            }
        }

        return chosen;
    }

    internal static void RequestEscape() => Interlocked.Exchange(ref s_escapeRequested, 1);

    internal static void EnablePerMonitorV2()
    {
        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2. A second call fails once a context is set.
        _ = PInvoke.SetProcessDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4)));
    }

    internal static IDisposable TryShow()
    {
        Interlocked.Exchange(ref s_escapeRequested, 0);
        BootSurface surface = new();
        if (!surface.Start())
        {
            surface.Dispose();
            return Nop.Instance;
        }

        return surface;
    }

    private sealed class Nop : IDisposable
    {
        internal static readonly Nop Instance = new();

        public void Dispose()
        {
        }
    }

    /// <summary>Owns the fullscreen window for the duration of LaunchApply.</summary>
    private sealed class BootSurface : IDisposable
    {
        private const uint WmClose = 0x0010;
        private const uint WmPaint = 0x000F;
        private const uint WmTick = 0x0400;
        private const int VkEscape = 0x1B;

        private readonly bool _escapeEnabled = string.Equals(
            Environment.GetEnvironmentVariable(EscapeVariable),
            "1",
            StringComparison.Ordinal);

        private readonly ManualResetEventSlim _ready = new(false);
        private Thread? _uiThread;
        private SafeHwnd? _hwnd;
        private int _phase;
        private bool _shown;
        private bool _disposed;

        public bool Start()
        {
            _uiThread = new Thread(UiMain)
            {
                IsBackground = true,
                Name = "WinMint.BootSplash",
            };
            _uiThread.SetApartmentState(ApartmentState.STA);
            _uiThread.Start();
            _ = _ready.Wait(TimeSpan.FromSeconds(2));
            return _shown;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_hwnd is { IsInvalid: false } hwnd)
            {
                _ = PInvoke.PostMessage(hwnd.Hwnd, WmClose, default, default);
            }

            if (_uiThread is { IsAlive: true } ui)
            {
                _ = ui.Join(TimeSpan.FromSeconds(2));
            }

            _ready.Dispose();
        }

        private void UiMain()
        {
            try
            {
                EnsureWindow();
                HWND hwnd = _hwnd!.Hwnd;
                _ = PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOW);
                _ = PInvoke.UpdateWindow(hwnd);
                Cover(hwnd);
                _shown = true;
                _ready.Set();

                Paint(hwnd, beginPaint: false);
                using Timer tick = new(_ =>
                {
                    if (_hwnd is { IsInvalid: false } open)
                    {
                        _ = PInvoke.PostMessage(open.Hwnd, WmTick, default, default);
                    }
                }, null, 140, 140);
                DismissIfEscape();

                while (PInvoke.GetMessage(out MSG msg, HWND.Null, 0, 0))
                {
                    if (msg.message == WmPaint)
                    {
                        Paint(hwnd, beginPaint: true);
                        continue;
                    }

                    if (msg.message == WmTick)
                    {
                        _phase++;
                        Paint(hwnd, beginPaint: false);
                        DismissIfEscape();
                        continue;
                    }

                    if (msg.message == WmClose)
                    {
                        _hwnd?.Dispose();
                        _hwnd = null;
                        PInvoke.PostQuitMessage(0);
                        continue;
                    }

                    _ = PInvoke.TranslateMessage(msg);
                    _ = PInvoke.DispatchMessage(msg);
                }
            }
            catch (Exception)
            {
                _shown = false;
            }
            finally
            {
                _ready.Set();
            }
        }

        private void DismissIfEscape()
        {
            if (!_escapeEnabled || EscapeRequested)
            {
                return;
            }

            if ((PInvoke.GetAsyncKeyState(VkEscape) & 0x8000) == 0)
            {
                return;
            }

            RequestEscape();
            if (_hwnd is { IsInvalid: false } hwnd)
            {
                _ = PInvoke.PostMessage(hwnd.Hwnd, WmClose, default, default);
            }
        }

        private void EnsureWindow()
        {
            // Primary panel at 0,0. Virtual-screen origin on this Surface puts the window off the glass.
            int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
            int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);
            if (width <= 0)
            {
                width = 800;
            }

            if (height <= 0)
            {
                height = 600;
            }

            FreeLibrarySafeHandle module = PInvoke.GetModuleHandle((string?)null);
            try
            {
                HWND created;
                unsafe
                {
                    created = PInvoke.CreateWindowEx(
                        WINDOW_EX_STYLE.WS_EX_TOPMOST,
                        "STATIC",
                        "WinMint",
                        WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_VISIBLE,
                        0,
                        0,
                        width,
                        height,
                        HWND.Null,
                        null,
                        module,
                        null);
                }

                if (created.IsNull)
                {
                    throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastPInvokeError()}");
                }

                _hwnd = new SafeHwnd(created);
            }
            finally
            {
                module.SetHandleAsInvalid();
                module.Dispose();
            }
        }

        private static void Cover(HWND hwnd)
        {
            HDC hdc = PInvoke.GetDC(hwnd);
            if (hdc.IsNull)
            {
                return;
            }

            try
            {
                if (PInvoke.GetClientRect(hwnd, out RECT rect))
                {
                    Fill(hdc, rect);
                }
            }
            finally
            {
                _ = PInvoke.ReleaseDC(hwnd, hdc);
            }
        }

        private static void Fill(HDC hdc, RECT rect)
        {
            HBRUSH black = PInvoke.CreateSolidBrush(new COLORREF(0));
            HGDIOBJ previous = PInvoke.SelectObject(hdc, black);
            _ = PInvoke.PatBlt(
                hdc,
                rect.left,
                rect.top,
                rect.right - rect.left,
                rect.bottom - rect.top,
                ROP_CODE.PATCOPY);
            _ = PInvoke.SelectObject(hdc, previous);
            _ = PInvoke.DeleteObject(black);
        }

        private void Paint(HWND hwnd, bool beginPaint)
        {
            PAINTSTRUCT paint = default;
            HDC hdc = beginPaint ? PInvoke.BeginPaint(hwnd, out paint) : PInvoke.GetDC(hwnd);
            if (hdc.IsNull)
            {
                return;
            }

            try
            {
                if (!PInvoke.GetClientRect(hwnd, out RECT rect))
                {
                    return;
                }

                Fill(hdc, rect);

                int cx = (rect.left + rect.right) / 2;
                int cy = (rect.top + rect.bottom) / 2;
                BrandMark.Draw(hdc, cx, cy - 28);
                DrawProgress(hdc, cx, cy + 78);
                DrawStatus(hdc, rect, cy + 78);
            }
            finally
            {
                if (beginPaint)
                {
                    _ = PInvoke.EndPaint(hwnd, paint);
                }
                else
                {
                    _ = PInvoke.ReleaseDC(hwnd, hdc);
                }
            }
        }

        private void DrawProgress(HDC hdc, int cx, int cy)
        {
            const int count = 5;
            const int radius = 4;
            const int gap = 18;
            int lit = _phase % count;
            int origin = cx - (((count - 1) * gap) / 2);
            for (int i = 0; i < count; i++)
            {
                COLORREF color = i == lit ? new COLORREF(0x00FFFFFF) : new COLORREF(0x005C5C5C);
                int x = origin + (i * gap);
                FillEllipse(hdc, x - radius, cy - radius, x + radius, cy + radius, color);
            }
        }

        private static void DrawStatus(HDC hdc, RECT rect, int y)
        {
            string text = ApplyBootSplash.LastStatusLine(ReadStatusFile());
            if (text.Length == 0)
            {
                return;
            }

            unsafe
            {
                fixed (char* face = "Segoe UI")
                fixed (char* chars = text)
                {
                    HFONT font = PInvoke.CreateFont(
                        -18,
                        0,
                        0,
                        0,
                        400,
                        0,
                        0,
                        0,
                        FONT_CHARSET.DEFAULT_CHARSET,
                        FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
                        FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
                        FONT_QUALITY.CLEARTYPE_QUALITY,
                        0,
                        face);
                    if (font.IsNull)
                    {
                        return;
                    }

                    HGDIOBJ old = PInvoke.SelectObject(hdc, font);
                    _ = PInvoke.SetBkMode(hdc, BACKGROUND_MODE.TRANSPARENT);
                    _ = PInvoke.SetTextColor(hdc, new COLORREF(0x00FFFFFF));
                    RECT box = new()
                    {
                        left = rect.left + 24,
                        top = y + 16,
                        right = rect.right - 24,
                        bottom = y + 52,
                    };
                    _ = PInvoke.DrawText(
                        hdc,
                        chars,
                        text.Length,
                        ref box,
                        DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_NOPREFIX | DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_END_ELLIPSIS);
                    _ = PInvoke.SelectObject(hdc, old);
                    _ = PInvoke.DeleteObject(font);
                }
            }
        }

        private static string ReadStatusFile()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "winmint-status.txt");
                return File.Exists(path) ? File.ReadAllText(path) : "";
            }
            catch (IOException)
            {
                return "";
            }
        }

        private static void FillEllipse(HDC hdc, int left, int top, int right, int bottom, COLORREF color)
        {
            HBRUSH brush = PInvoke.CreateSolidBrush(color);
            HGDIOBJ old = PInvoke.SelectObject(hdc, brush);
            _ = PInvoke.Ellipse(hdc, left, top, right, bottom);
            _ = PInvoke.SelectObject(hdc, old);
            _ = PInvoke.DeleteObject(brush);
        }

        private sealed class SafeHwnd : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeHwnd(HWND hwnd)
                : base(ownsHandle: true)
            {
                SetHandle(hwnd);
            }

            public HWND Hwnd => (HWND)handle;

            protected override bool ReleaseHandle() => PInvoke.DestroyWindow((HWND)handle);
        }
    }
}
