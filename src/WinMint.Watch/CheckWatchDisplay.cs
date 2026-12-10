using System.Globalization;

using Spectre.Console;
using Spectre.Console.Rendering;

namespace WinMint.Watch;

internal static class CheckWatchDisplay
{
    internal static string GetVerdict(string? phase) =>
        phase is not null
            && (phase.Equals("passed", StringComparison.OrdinalIgnoreCase)
                || phase.Equals("failed", StringComparison.OrdinalIgnoreCase))
            ? "done"
            : "continue";

    internal static string VerdictSpectreColor(string verdict)
    {
        if (verdict.Equals("done", StringComparison.OrdinalIgnoreCase)
            || verdict.Equals("green", StringComparison.OrdinalIgnoreCase))
        {
            return "green";
        }

        if (verdict.Equals("failed", StringComparison.OrdinalIgnoreCase)
            || verdict.Equals("fail", StringComparison.OrdinalIgnoreCase))
        {
            return "red";
        }

        if (verdict.Equals("continue", StringComparison.OrdinalIgnoreCase))
        {
            return "cyan";
        }

        return "white";
    }

    internal static string PhaseSpectreColor(string? phase)
    {
        if (string.IsNullOrWhiteSpace(phase))
        {
            return "white";
        }

        if (phase.Equals("done", StringComparison.OrdinalIgnoreCase)
            || phase.Equals("green", StringComparison.OrdinalIgnoreCase)
            || phase.Equals("passed", StringComparison.OrdinalIgnoreCase))
        {
            return "green";
        }

        if (phase.Equals("failed", StringComparison.OrdinalIgnoreCase)
            || phase.Equals("fail", StringComparison.OrdinalIgnoreCase))
        {
            return "red";
        }

        return "white";
    }

    internal static Rows BuildCheckFrame(
        string title,
        string verdict,
        string? phase,
        string? leaf,
        string? lastHostLine,
        int index,
        int count,
        int consoleWidth)
    {
        List<IRenderable> rows = [new Markup($"[bold]{Markup.Escape(title)}[/]"), new Rule()];

        string verdictText = string.IsNullOrWhiteSpace(verdict) ? "continue" : verdict;
        string verdictColor = VerdictSpectreColor(verdictText);
        rows.Add(new Markup($"[dim]{"verdict",-10}[/][{verdictColor}]{Markup.Escape(verdictText)}[/]"));

        string phaseText = string.IsNullOrWhiteSpace(phase) ? "-" : phase;
        string phaseColor = PhaseSpectreColor(phase);
        string stepSuffix = index > 0 && count > 0
            ? $"  [dim]({index.ToString(CultureInfo.InvariantCulture)}/{count.ToString(CultureInfo.InvariantCulture)})[/]"
            : string.Empty;
        rows.Add(new Markup($"[dim]{"phase",-10}[/][{phaseColor}]{Markup.Escape(phaseText)}[/]{stepSuffix}"));

        if (!string.IsNullOrWhiteSpace(leaf))
        {
            rows.Add(new Markup($"[dim]{"leaf",-10}[/]{Markup.Escape(leaf.Trim())}"));
        }

        if (!string.IsNullOrWhiteSpace(lastHostLine))
        {
            int valueWidth = Math.Max(24, consoleWidth - 12);
            string clipped = SmokeWatchDisplay.ClipHostLine(lastHostLine.Trim(), valueWidth);
            rows.Add(new Markup($"[dim]{"host",-10}[/]{Markup.Escape(clipped)}"));
        }

        rows.Add(new Rule());
        rows.Add(new Markup("[dim]Close this window or Ctrl+C to stop watching. just check keeps running.[/]"));
        return new Rows(rows);
    }
}
