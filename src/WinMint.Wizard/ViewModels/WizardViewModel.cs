using Avalonia.Controls;
using Avalonia.Platform.Storage;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using WinMint.Orchestrator;

namespace WinMint.Wizard.ViewModels;

/// <summary>Wizard navigation and one Living Draft composition handle; stage authoring stays in stage view models.</summary>
public sealed partial class WizardViewModel :
    ObservableObject,
    IDisposable,
    ISourceStageHost,
    IReviewStageHost
{
    private const int SourceIndex = 0, AccountIndex = 1, SoftwareIndex = 2, ReviewIndex = 3;
    private static readonly string[] StageNames = ["Source", "Account", "Software", "Review"];

    private readonly Action? _close;
    private readonly WizardSession _session;
    private readonly SourceStageViewModel _source;
    private readonly AccountStageViewModel _account;
    private readonly SoftwareStageViewModel _software;
    private readonly ApplyExecutionController _applyController;
    private readonly ProfileExportActions _exportActions;
    private ReviewStageViewModel? _reviewStage;
    private readonly bool _ready;

    public WizardViewModel(Window window)
        : this(window.StorageProvider, window.Close, sourceMedia: null)
    {
    }

    internal WizardViewModel(
        IStorageProvider? storage,
        Action? close,
        ISourceMediaProbe? sourceMedia,
        Func<HostComposition, CancellationToken, Task<WizardBuildResult>>? apply = null)
    {
        _close = close;
        _session = new WizardSession(sourceMedia);
        Func<HostComposition, CancellationToken, Task<WizardBuildResult>> applyFn =
            apply ?? ((composition, cancellationToken) =>
                WizardBuild.TryApplyAsync(composition, cancellationToken: cancellationToken));
        _applyController = new ApplyExecutionController(_session, applyFn);
        _exportActions = new ProfileExportActions(storage, _session);
        _source = new SourceStageViewModel(storage, this);
        _account = new AccountStageViewModel(DraftChanged);
        _software = new SoftwareStageViewModel(DraftChanged, () => UseDefaultsAsync());
        _ready = true;
        SyncDraft();
        RefreshNavigation();
    }

    public SourceStageViewModel Source => _source;
    public AccountStageViewModel Account => _account;
    public SoftwareStageViewModel Software => _software;
    [ObservableProperty] private ReviewStageViewModel? _review;

    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private string _stageLabel = "Source";
    [ObservableProperty] private double _progressFraction = 0.25;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private bool _canGoNext;
    [ObservableProperty] private string _nextLabel = "Next";
    [ObservableProperty] private bool _canGoToSource = true;
    [ObservableProperty] private bool _canGoToAccount;
    [ObservableProperty] private bool _canGoToSoftware;
    [ObservableProperty] private bool _canGoToReview;
    [ObservableProperty] private bool _canBuild;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _footerStatus = "Select a Windows ISO to begin.";
    [ObservableProperty] private bool _footerWarn;
    [ObservableProperty] private bool _footerReady;

    public bool IsSourceStep => StepIndex == SourceIndex;
    public bool IsAccountStep => StepIndex == AccountIndex;
    public bool IsSoftwareStep => StepIndex == SoftwareIndex;
    public bool IsReviewStep => StepIndex == ReviewIndex;

    partial void OnStepIndexChanged(int value) => RefreshNavigation();

    partial void OnIsBusyChanged(bool value)
    {
        if (_reviewStage is not null)
        {
            _reviewStage.Build.IsBusy = value;
        }
        RefreshNavigation();
        RefreshCanBuild();
    }

    [RelayCommand]
    private void Back()
    {
        if (StepIndex > SourceIndex)
        {
            StepIndex--;
        }
    }

    [RelayCommand]
    private async Task Next(CancellationToken cancellationToken)
    {
        if (!CanAdvance(StepIndex))
        {
            ReportGateError(StepIndex == SoftwareIndex || StepIndex == ReviewIndex);
            return;
        }
        if (StepIndex == SoftwareIndex)
        {
            await TryEnterReviewAsync(cancellationToken).ConfigureAwait(true);
        }
        else
        {
            StepIndex++;
        }
    }

    [RelayCommand] private Task GoToSource(CancellationToken cancellationToken) => GoToStageAsync(SourceIndex, cancellationToken);
    [RelayCommand] private Task GoToAccount(CancellationToken cancellationToken) => GoToStageAsync(AccountIndex, cancellationToken);
    [RelayCommand] private Task GoToSoftware(CancellationToken cancellationToken) => GoToStageAsync(SoftwareIndex, cancellationToken);
    [RelayCommand] private Task GoToReview(CancellationToken cancellationToken) => GoToStageAsync(ReviewIndex, cancellationToken);

    private async Task GoToStageAsync(int targetIndex, CancellationToken cancellationToken = default)
    {
        if (targetIndex == StepIndex)
        {
            return;
        }
        if (!CanGoTo(targetIndex))
        {
            ReportGateError(targetIndex == ReviewIndex);
            return;
        }
        if (targetIndex == ReviewIndex)
        {
            await TryEnterReviewAsync(cancellationToken).ConfigureAwait(true);
        }
        else
        {
            StepIndex = targetIndex;
        }
    }

    private bool CanExecuteUseWinMintDefaults() => !IsBusy && _source.IsReady;

    [RelayCommand(CanExecute = nameof(CanExecuteUseWinMintDefaults))]
    private Task UseWinMintDefaults(CancellationToken cancellationToken) => UseDefaultsAsync(cancellationToken);

    private async Task UseDefaultsAsync(CancellationToken cancellationToken = default)
    {
        if (!_source.IsReady)
        {
            ReportGateError(identityRequired: false);
            return;
        }

        ApplyCuratedBootstrap();
        await TryEnterReviewAsync(cancellationToken).ConfigureAwait(true);
    }

    private void ApplyCuratedBootstrap()
    {
        _software.ApplyCuratedDefaults();
        _account.Username = CuratedDefaults.BootstrapUsername;
        _account.Password = CuratedDefaults.NewBootstrapPassword();
    }

    private async Task<bool> TryEnterReviewAsync(CancellationToken cancellationToken = default)
    {
        if (!await RunPlanAsync(cancellationToken).ConfigureAwait(true))
        {
            return false;
        }
        StepIndex = ReviewIndex;
        return true;
    }

    public async Task ReplanAsync(CancellationToken cancellationToken = default)
    {
        if (!IsBusy)
        {
            await RunPlanAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task<bool> RunPlanAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return false;
        }
        Result<WizardDraft, Failure> draft = BuildDraft();
        if (!draft.IsOk)
        {
            ReportCurrentError(draft.Error.Code, draft.Error.Message);
            InvalidatePresentation();
            return false;
        }

        _session.UpdateDraft(draft.Value.Profile, draft.Value.Options);
        Result<HostReview, Failure> planned =
            await _session.PlanAsync(cancellationToken).ConfigureAwait(true);
        if (!planned.IsOk)
        {
            ReportCurrentError(planned.Error.Code, planned.Error.Message);
            InvalidatePresentation();
            RefreshCanBuild();
            return false;
        }

        _reviewStage = new ReviewStageViewModel(planned.Value);
        _reviewStage.Connect(this);
        Review = _reviewStage;
        RefreshCanBuild();
        return true;
    }

    public Task SaveProfileAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return _exportActions.SaveProfileAsync(
            RunPlanAsync,
            () => _reviewStage,
            ReportCurrentError,
            RefreshCanBuild,
            cancellationToken);
    }

    public Task ExportStationPackAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return _exportActions.ExportStationPackAsync(
            RunPlanAsync,
            () => _reviewStage,
            ReportCurrentError,
            RefreshCanBuild,
            cancellationToken);
    }

    [RelayCommand]
    public async Task BuildAsync()
    {
        if (!CanBuild || _reviewStage is null)
        {
            return;
        }

        SyncDraft();
        Result<HostComposition, Failure> approved = _session.TryGetApplyComposition();
        if (!approved.IsOk)
        {
            ReportCurrentError(approved.Error.Code, approved.Error.Message);
            return;
        }

        await _applyController.ExecuteAsync(
                approved.Value,
                _reviewStage,
                busy => IsBusy = busy,
                stage =>
                {
                    _reviewStage = stage;
                    Review = stage;
                },
                RefreshCanBuild)
            .ConfigureAwait(true);
    }

    [RelayCommand]
    public void CancelBuild() => _applyController.Cancel();

    [RelayCommand]
    private void Close() => _close?.Invoke();

    void ISourceStageHost.SourceDraftChanged() => DraftChanged();

    Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ISourceStageHost.ListSourceIndexesAsync(
        CancellationToken cancellationToken) =>
        _session.ListIndexesAsync(cancellationToken);

    void ISourceStageHost.ReportStageError(string code, string message) =>
        _source.Status.Set($"{code}: {message}", true);

    void ISourceStageHost.ClearSourceProbeError()
    {
        if (_source.Status.IsError
            && (_source.Status.Message.StartsWith("wim.probe.", StringComparison.Ordinal)
                || _source.Status.Message.StartsWith("sourceMedia.", StringComparison.Ordinal)))
        {
            _source.Status.Clear();
        }
    }

    private void DraftChanged()
    {
        if (!_ready)
        {
            return;
        }
        SyncDraft();
        RefreshNavigation();
        RefreshCanBuild();
    }

    private void SyncDraft()
    {
        Result<WizardDraft, Failure> draft = BuildDraft();
        if (draft.IsOk)
        {
            long before = _session.View.Revision;
            if (_session.UpdateDraft(draft.Value.Profile, draft.Value.Options) != before)
            {
                InvalidatePresentation();
            }
        }
        else
        {
            _session.InvalidateDraft();
            InvalidatePresentation();
        }
    }

    // ponytail: thin adapter over WizardDraftCompile for InternalsVisibleTo smoke
    internal Result<WizardDraft, Failure> BuildDraft() =>
        WizardDraftBuilder.TryBuild(_source, _account, _software);

    private void InvalidatePresentation()
    {
        _reviewStage = null;
        Review = null;
    }

    private void ReportGateError(bool identityRequired)
    {
        CurrentStatus().Set(
            identityRequired
                ? "Add username and password on Account to continue."
                : "Choose an existing Source ISO to continue.",
            true);
    }

    private void ReportCurrentError(string code, string message)
    {
        CurrentStatus().Set($"{code}: {message}", true);
    }

    private StageStatusViewModel CurrentStatus() =>
        StepIndex switch
        {
            AccountIndex => _account.Status,
            SoftwareIndex => _software.Status,
            ReviewIndex when _reviewStage is not null => _reviewStage.Status,
            _ => _source.Status,
        };

    private bool CanAdvance(int currentIndex) =>
        currentIndex switch
        {
            SourceIndex => _source.IsReady,
            AccountIndex => _source.IsReady,
            SoftwareIndex => _source.IsReady && _account.IdentityReady,
            _ => false,
        };

    private bool CanGoTo(int targetIndex) =>
        targetIndex is >= SourceIndex and <= ReviewIndex
        && (targetIndex == SourceIndex
            || (_source.IsReady && (targetIndex < ReviewIndex || _account.IdentityReady)));

    private void RefreshFooter()
    {
        (FooterStatus, FooterWarn, FooterReady) = WizardDraftBuilder.ComputeFooter(IsBusy, _source, _account);
    }

    private void RefreshCanBuild()
    {
        CanBuild = _source.IsReady && _account.IdentityReady && _session.View.CanApply && !IsBusy;
        if (_reviewStage is not null)
        {
            _reviewStage.Build.CanBuild = CanBuild;
        }
    }

    private void RefreshNavigation()
    {
        CanGoBack = !IsBusy && StepIndex > SourceIndex;
        CanGoNext = !IsBusy && StepIndex < ReviewIndex && CanAdvance(StepIndex);
        NextLabel = StepIndex == ReviewIndex ? "Finish" : "Next";
        StageLabel = StageNames[StepIndex];
        ProgressFraction = (StepIndex + 1) / (double)StageNames.Length;
        RefreshFooter();
        OnPropertyChanged(nameof(IsSourceStep));
        OnPropertyChanged(nameof(IsAccountStep));
        OnPropertyChanged(nameof(IsSoftwareStep));
        OnPropertyChanged(nameof(IsReviewStep));
        CanGoToSource = !IsBusy && CanGoTo(SourceIndex);
        CanGoToAccount = !IsBusy && CanGoTo(AccountIndex);
        CanGoToSoftware = !IsBusy && CanGoTo(SoftwareIndex);
        CanGoToReview = !IsBusy && CanGoTo(ReviewIndex);
        UseWinMintDefaultsCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        _applyController.Dispose();
        _source.Dispose();
        _session.Dispose();
    }
}
