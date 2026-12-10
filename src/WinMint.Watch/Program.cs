using System.Globalization;

using Spectre.Console;
using Spectre.Console.Rendering;

using WinMint.Orchestrator;

namespace WinMint.Watch;

internal static class Program
{
    private const int RefreshSeconds = 2;
    private const int DoneTicksToExit = 3;
    private const string DefaultCheckStatusFileName = "check-status.json";

    /// <summary>Unchanged <c>seq=</c> reads before the line says stale. 60 reads at <see cref="RefreshSeconds"/> is the old 120s window.</summary>
    internal const int StaleAfterUnchangedReads = WatchFrameBuilder.StaleAfterUnchangedReads;

    private static int Main(string[] args)
    {
        if (!TryParseArgs(args, out string work, out string path, out string kind, out string priorRunId, out string markerPath))
        {
            AnsiConsole.MarkupLine("[red]Usage:[/] WinMint.Watch (--work <dir> | --path <file>) [--kind smoke|apply|check] [--prior-run-id id] [--marker-path file]");
            return 2;
        }

        bool isCheck = string.Equals(kind, "check", StringComparison.OrdinalIgnoreCase);
        bool isSmoke = string.Equals(kind, "smoke", StringComparison.OrdinalIgnoreCase);

        if (!isCheck && !Directory.Exists(work))
        {
            AnsiConsole.MarkupLine($"[red]Work directory not found:[/] {Markup.Escape(work)}");
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(markerPath))
        {
            try
            {
                File.WriteAllText(markerPath, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            }
            catch (IOException)
            {
                // ponytail: marker is best-effort for spawn polling
            }
        }

        using CancellationTokenSource cts = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        if (isCheck)
        {
            string checkStatusPath = ResolveCheckStatusPath(work, path);
            return RunCheckWatch(checkStatusPath, cts.Token);
        }

        return RunServicingWatch(Path.GetFullPath(work), isSmoke, priorRunId, cts.Token);
    }

    private static int RunCheckWatch(string checkStatusPath, CancellationToken cancellationToken)
    {
        string title = $"WinMint check watch — {checkStatusPath}";
        int doneTicks = 0;

        try
        {
            RunLoop(update =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    CheckStatusSnap? check = ReadCheckStatus(checkStatusPath);
                    string phase = check?.Phase ?? string.Empty;
                    string verdict = CheckWatchDisplay.GetVerdict(phase);
                    update(CheckWatchDisplay.BuildCheckFrame(
                        title,
                        verdict,
                        phase,
                        check?.Leaf,
                        check?.LastHostLine,
                        check?.Index ?? 0,
                        check?.Count ?? 0,
                        WatchFrameBuilder.GetConsoleWidth()));

                    if (string.Equals(verdict, "done", StringComparison.Ordinal))
                    {
                        doneTicks++;
                        if (doneTicks >= DoneTicksToExit)
                        {
                            break;
                        }
                    }
                    else
                    {
                        doneTicks = 0;
                    }

                    if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(RefreshSeconds)))
                    {
                        break;
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C
        }

        return 0;
    }

    private static void RunLoop(Action<Action<IRenderable>> loop)
    {
        if (Console.IsOutputRedirected)
        {
            loop(AnsiConsole.Write);
            return;
        }

        AnsiConsole.Live(new Markup("…"))
            .AutoClear(false)
            .Overflow(VerticalOverflow.Ellipsis)
            .Start(ctx => loop(ctx.UpdateTarget));
    }

    private static int RunServicingWatch(
        string work,
        bool isSmoke,
        string priorRunId,
        CancellationToken cancellationToken)
    {
        ServicingWorkspace workspace = new(work);
        string smokeStatusPath = Path.Combine(work, "smoke-status.json");
        string title = isSmoke ? $"WinMint host watch — {work}" : $"WinMint apply watch — {work}";

        System.Diagnostics.Stopwatch? statusAge = null;
        string lastSmokeFingerprint = string.Empty;
        int doneTicks = 0;
        long? lastApplySeq = null;
        int unchangedApplyReads = 0;

        try
        {
            RunLoop(update =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    ApplyProgress? apply = workspace.TryReadProgress(cancellationToken);
                    SmokeStatusSnap? smoke = isSmoke ? ReadSmokeStatus(smokeStatusPath) : null;
                    string eventsPath = !string.IsNullOrWhiteSpace(apply?.LogPath)
                        ? apply.Value.LogPath!
                        : ApplyEvents.PathFor(work);
                    // Raw window larger than display: ForDisplay coalesces proofs then TakeLast(40).
                    IReadOnlyList<ApplyEvent> events = ApplyEvents.ReadTail(eventsPath, maxEvents: 256);
                    int summaryWidth = Math.Max(24, Math.Min(80, WatchFrameBuilder.GetConsoleWidth() - 44));
                    IReadOnlyList<ApplyEvent> displayEvents = ApplyEvents.ForDisplay(events);

                    string verdict = string.Empty;
                    string phase = string.Empty;
                    int stallLeft = 0;
                    int wallLeft = 0;
                    int smokeStatusAgeSeconds = 0;
                    string lastHostLine = string.Empty;
                    if (isSmoke && smoke is not null)
                    {
                        string fp = $"{smoke.RunId}|{smoke.Phase}|{smoke.UpdatedAt}|{smoke.VmState}|{smoke.VhdFileSizeMB}";
                        if (!string.Equals(fp, lastSmokeFingerprint, StringComparison.Ordinal))
                        {
                            lastSmokeFingerprint = fp;
                            statusAge = System.Diagnostics.Stopwatch.StartNew();
                        }

                        smokeStatusAgeSeconds = statusAge is null ? 0 : (int)statusAge.Elapsed.TotalSeconds;
                        int emptyVhdSeconds = smoke.VmState == "Running" && smoke.VhdFileSizeMB < 1024 ? smokeStatusAgeSeconds : 0;
                        verdict = GetSmokeWatchVerdict(
                            smoke.Phase,
                            smoke.VmState,
                            smoke.VhdFileSizeMB,
                            smokeStatusAgeSeconds,
                            emptyVhdSeconds,
                            smoke.RunId,
                            priorRunId);
                        phase = smoke.Phase;
                        stallLeft = smoke.StallMinutesLeft;
                        wallLeft = smoke.WallMinutesLeft;
                        lastHostLine = smoke.LastHostLine ?? string.Empty;
                    }

                    string alive = NoteApplySeq(apply?.Seq, ref lastApplySeq, ref unchangedApplyReads);
                    double? proofPct = ApplyEvents.TryLatestProofPercent(events);
                    update(BuildFrame(
                        title,
                        apply?.Stage ?? string.Empty,
                        alive,
                        proofPct,
                        isSmoke,
                        verdict,
                        phase,
                        stallLeft,
                        wallLeft,
                        smokeStatusAgeSeconds,
                        lastHostLine,
                        displayEvents,
                        summaryWidth,
                        workspace,
                        events));

                    if (isSmoke && string.Equals(verdict, "done", StringComparison.Ordinal))
                    {
                        doneTicks++;
                        if (doneTicks >= DoneTicksToExit)
                        {
                            break;
                        }
                    }
                    else
                    {
                        doneTicks = 0;
                    }

                    if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(RefreshSeconds)))
                    {
                        break;
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C
        }

        return 0;
    }

    internal static string FormatAlive(int unchangedReads) =>
        WatchFrameBuilder.FormatAlive(unchangedReads);

    internal static string ResolveCheckStatusPath(string work, string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            return Path.GetFullPath(path);
        }

        return Path.Combine(Path.GetFullPath(work), DefaultCheckStatusFileName);
    }

    internal static CheckStatusSnap? ReadCheckStatus(string path) =>
        SmokeWatchVerdict.ReadCheckStatus(path);

    private static Rows BuildFrame(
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
        IReadOnlyList<ApplyEvent> events) =>
        WatchFrameBuilder.BuildFrame(
            title,
            applyStage,
            alive,
            proofPct,
            isSmoke,
            verdict,
            phase,
            stallLeft,
            wallLeft,
            smokeStatusAgeSeconds,
            lastHostLine,
            displayEvents,
            summaryWidth,
            workspace,
            events);

    private static string NoteApplySeq(long? seq, ref long? lastSeq, ref int unchangedReads) =>
        WatchFrameBuilder.NoteApplySeq(seq, ref lastSeq, ref unchangedReads);

    private static string GetSmokeWatchVerdict(
        string phase,
        string vmState,
        int vhdFileSizeMb,
        int statusAgeSeconds,
        int emptyVhdRunningSeconds,
        string statusRunId,
        string priorRunId) =>
        SmokeWatchVerdict.GetSmokeWatchVerdict(
            phase,
            vmState,
            vhdFileSizeMb,
            statusAgeSeconds,
            emptyVhdRunningSeconds,
            statusRunId,
            priorRunId);

    private static SmokeStatusSnap? ReadSmokeStatus(string path) =>
        SmokeWatchVerdict.ReadSmokeStatus(path);

    internal static bool TryParseArgs(
        string[] args,
        out string work,
        out string path,
        out string kind,
        out string priorRunId,
        out string markerPath)
    {
        work = string.Empty;
        path = string.Empty;
        kind = "apply";
        priorRunId = string.Empty;
        markerPath = string.Empty;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--work", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                work = args[++i];
                continue;
            }

            if (string.Equals(arg, "--path", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                path = args[++i];
                continue;
            }

            if (string.Equals(arg, "--kind", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                kind = args[++i];
                continue;
            }

            if (string.Equals(arg, "--prior-run-id", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                priorRunId = args[++i];
                continue;
            }

            if (string.Equals(arg, "--marker-path", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                markerPath = args[++i];
            }
        }

        if (string.Equals(kind, "check", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(path) || !string.IsNullOrWhiteSpace(work);
        }

        return !string.IsNullOrWhiteSpace(work)
            && (string.Equals(kind, "smoke", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "apply", StringComparison.OrdinalIgnoreCase));
    }
}
