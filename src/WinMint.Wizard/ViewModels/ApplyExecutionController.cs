using WinMint.Orchestrator;

namespace WinMint.Wizard.ViewModels;

/// <summary>Owns Wizard Apply execution lifecycle, cancellation, and progress polling.</summary>
internal sealed class ApplyExecutionController(
    WizardSession session,
    Func<HostComposition, CancellationToken, Task<WizardBuildResult>> apply) : IDisposable
{
    private CancellationTokenSource? _buildCts;

    public async Task ExecuteAsync(
        HostComposition composition,
        ReviewStageViewModel buildStage,
        Action<bool> setIsBusy,
        Action<ReviewStageViewModel> onSessionAcknowledgeFailed,
        Action onCompleted)
    {
        Directory.CreateDirectory(composition.WorkDirectory);
        _buildCts?.Cancel();
        _buildCts?.Dispose();
        _buildCts = new CancellationTokenSource();
        CancellationToken cancellationToken = _buildCts.Token;

        setIsBusy(true);
        ResetBuildPresentation(buildStage);

        using CancellationTokenSource pollCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task pollTask = PollApplyStatusAsync(
            composition.WorkDirectory,
            buildStage,
            pollCts.Token);
        WizardBuildResult result;
        try
        {
            result = await apply(composition, cancellationToken)
                .ConfigureAwait(true);
        }
        finally
        {
            await pollCts.CancelAsync().ConfigureAwait(true);
            try
            {
                await pollTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
        }

        setIsBusy(false);
        buildStage.Build.IsBusy = false;
        if (cancellationToken.IsCancellationRequested && !result.Succeeded)
        {
            buildStage.Build.BuildStatus = "Build cancelled.";
            buildStage.Status.Set(buildStage.Build.BuildStatus, true);
            return;
        }

        buildStage.Build.BuildStatus = result.Message;
        buildStage.Status.Set(result.Message, !result.Succeeded);
        if (result.Succeeded)
        {
            Result<Unit, Failure> acknowledged = session.AcknowledgeApplySuccess(composition);
            if (!acknowledged.IsOk)
            {
                buildStage.Build.BuildStatus =
                    $"{acknowledged.Error.Code}: {acknowledged.Error.Message}";
                buildStage.Build.FlashGuidanceText = "";
                buildStage.Status.Set(buildStage.Build.BuildStatus, true);
                onSessionAcknowledgeFailed(buildStage);
                onCompleted();
                return;
            }

            buildStage.Build.SaveStatus = session.View.SavedPath is { } savedPath
                ? $"Saved → {savedPath}\n{result.Message}"
                : result.Message;
            string? sha = result.Digests is not null
                && result.Digests.TryGetValue("outputIso.sha256", out string? digest)
                    ? digest
                    : null;
            buildStage.Build.FlashGuidanceText = FlashGuidance.Format(
                result.OutputIsoPath!,
                composition.Review,
                sha);
        }
        else
        {
            buildStage.Build.FlashGuidanceText = "";
        }

        onCompleted();
    }

    public void Cancel() => _buildCts?.Cancel();

    public void Dispose()
    {
        _buildCts?.Cancel();
        _buildCts?.Dispose();
    }

    private static void ResetBuildPresentation(ReviewStageViewModel buildStage)
    {
        buildStage.Build.FlashGuidanceText = "";
        buildStage.Build.StatusTail = "";
        buildStage.Build.AliveLine = "";
        buildStage.Build.FailureDetail = "";
        buildStage.Build.TranscriptHint = "";
        buildStage.Build.StepCue = "";
        buildStage.Build.ProgressValue = 0;
        buildStage.Build.IsProgressIndeterminate = true;
        buildStage.Build.BuildStatus = "Building…";
        buildStage.Status.Set(buildStage.Build.BuildStatus, false);
    }

    private static async Task PollApplyStatusAsync(
        string workDirectory,
        ReviewStageViewModel buildStage,
        CancellationToken cancellationToken)
    {
        ServicingWorkspace workspace = new(workDirectory);
        string? last = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                ApplyBuildPresentation? presentation =
                    ApplyBuildPresentationFormat.FromApplyProgress(
                        workspace.TryReadProgress(cancellationToken),
                        workDirectory: workDirectory);
                if (presentation is not null)
                {
                    ApplyBuildPresentation p = presentation.Value;
                    string key = p.ToString();
                    if (!string.Equals(key, last, StringComparison.Ordinal))
                    {
                        last = key;
                        buildStage.Build.BuildStatus = p.StageLine;
                        buildStage.Build.StatusTail = p.StatusTail;
                        buildStage.Status.Set(
                            p.StageLine,
                            p.StageLine.StartsWith("Failed:", StringComparison.Ordinal));
                    }

                    // Alive / progress / step advance every tick (heartbeat not in StatusTail key).
                    buildStage.Build.AliveLine = p.AliveLine;
                    buildStage.Build.IsProgressIndeterminate = p.IsProgressIndeterminate;
                    buildStage.Build.ProgressValue = p.ProgressPercent ?? 0;
                    buildStage.Build.StepCue = p.StepCue ?? "";
                    buildStage.Build.FailureDetail = p.FailureDetail ?? "";
                    buildStage.Build.TranscriptHint = p.TranscriptHint ?? "";
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
