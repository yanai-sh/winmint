using Spectre.Console;
using Spectre.Console.Rendering;

using WinMint.Orchestrator;

namespace WinMint.Watch;

/// <summary>Builds Spectre live dashboard frames and liveness indicators for apply/smoke watch.</summary>
internal static class WatchFrameBuilder
{
    /// <summary>Unchanged <c>seq=</c> reads before the line says stale. 60 reads at 2s refresh is the old 120s window.</summary>
    internal const int StaleAfterUnchangedReads = 60;

    internal static Rows BuildFrame(
        string title,
        string applyStage,
        string alive,
        double? proofPct,
        bool isSmoke,
        string verdict,
        string phase,
        int stallLeft,
        int wallLeft,
        int smokeStatusAgeSeconds,
        string lastHostLine,
        IReadOnlyList<ApplyEvent> displayEvents,
        int summaryWidth,
        ServicingWorkspace workspace,
        IReadOnlyList<ApplyEvent> events)
    {
        List<IRenderable> header = [new Markup($"[bold]{Markup.Escape(title)}[/]")];
        if (isSmoke)
        {
            header.Add(new Markup(SmokeWatchDisplay.BuildSmokeHeaderMarkup(
                verdict, phase, stallLeft, wallLeft, smokeStatusAgeSeconds)));
            if (SmokeWatchDisplay.IsAlarmVerdict(verdict) && !string.IsNullOrWhiteSpace(lastHostLine))
            {
                int clipWidth = Math.Max(24, Math.Min(80, GetConsoleWidth() - 44));
                string clipped = SmokeWatchDisplay.ClipHostLine(lastHostLine.Trim(), clipWidth);
                header.Add(new Markup($"last  {Markup.Escape(clipped)}"));
            }
        }

        applyStage ??= string.Empty;
        displayEvents ??= [];
        events ??= [];

        string stageLine = string.IsNullOrWhiteSpace(applyStage) ? "-" : applyStage;
        string proof = proofPct is null ? string.Empty : $"  proof {proofPct.Value:0.#}%";
        header.Add(new Markup($"stage [cyan]{Markup.Escape(stageLine)}[/]  {Markup.Escape(alive)}{proof}"));

        Table table = new();
        table.AddColumn("Time", c => c.NoWrap());
        table.AddColumn("Opcode", c => c.NoWrap());
        table.AddColumn("Outcome", c => c.NoWrap().Width(6));
        table.AddColumn("Summary");
        table.Border(TableBorder.Rounded);
        foreach (ApplyEvent ev in displayEvents)
        {
            (string time, string opcode, string outcome, string summary) = ApplyWatchDisplay.Cells(ev, summaryWidth);
            table.AddRow(
                new Markup(Markup.Escape(time)),
                new Markup(Markup.Escape(opcode)),
                ApplyWatchDisplay.ColorOutcome(outcome),
                new Markup(Markup.Escape(summary)));
        }

        string footer = "[dim]Ctrl+C to quit[/]";
        ApplyEvent? lastFail = events.LastOrDefault(e =>
            e is not null
            && string.Equals(e.Kind, "opcode.end", StringComparison.Ordinal)
            && string.Equals(e.Outcome, "fail", StringComparison.Ordinal));
        if (lastFail is not null)
        {
            string hint = lastFail.Error?.TranscriptHint ?? lastFail.Error?.Message ?? lastFail.Summary ?? "failed";
            footer = $"[red]{Markup.Escape(hint)}[/]  " + footer;
        }
        else if (applyStage.StartsWith("failed", StringComparison.OrdinalIgnoreCase))
        {
            string failPath = workspace.Failure;
            footer = File.Exists(failPath)
                ? $"[red]see {Markup.Escape(failPath)}[/]  " + footer
                : "[red]Apply failed[/]  " + footer;
        }

        return new Rows([.. header, new Rule(), table, new Markup(footer)]);
    }

    internal static string FormatAlive(int unchangedReads) =>
        unchangedReads > StaleAfterUnchangedReads ? "status stale" : "alive";

    internal static string NoteApplySeq(long? seq, ref long? lastSeq, ref int unchangedReads)
    {
        if (seq is not long current)
        {
            return "alive -";
        }

        if (lastSeq != current)
        {
            lastSeq = current;
            unchangedReads = 0;
            return FormatAlive(0);
        }

        unchangedReads++;
        return FormatAlive(unchangedReads);
    }

    internal static int GetConsoleWidth()
    {
        try
        {
            int width = Console.WindowWidth;
            return width >= 40 ? width : 100;
        }
        catch (IOException)
        {
            return 100;
        }
    }
}
