using Avalonia.Platform.Storage;

using WinMint.Orchestrator;

namespace WinMint.Wizard.ViewModels;

/// <summary>Profile save and Station pack export actions backed by Avalonia storage pickers.</summary>
internal sealed class ProfileExportActions(IStorageProvider? storage, WizardSession session)
{
    public async Task SaveProfileAsync(
        Func<CancellationToken, Task<bool>> ensurePlanned,
        Func<ReviewStageViewModel?> getReviewStage,
        Action<string, string> reportError,
        Action refreshCanBuild,
        CancellationToken cancellationToken)
    {
        if (!await ensurePlanned(cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        if (storage is null)
        {
            reportError("wizard.save.storage", "Save failed: no storage provider.");
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save WinMint Profile",
            SuggestedFileName = "winmint.profile.json",
            FileTypeChoices = [new FilePickerFileType("Profile JSON") { Patterns = ["*.json"] }],
        }).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        string? path = file?.TryGetLocalPath();
        if (file is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(path))
        {
            reportError("wizard.save.path", "Save failed: could not resolve local path.");
            return;
        }

        Result<Unit, Failure> saved = session.Save(path);
        if (!saved.IsOk)
        {
            reportError(saved.Error.Code, saved.Error.Message);
            return;
        }

        ReviewStageViewModel reviewStage = getReviewStage()!;
        reviewStage.Build.SaveStatus = $"Saved → {path}";
        reviewStage.Status.Set(reviewStage.Build.SaveStatus, false);
        refreshCanBuild();
    }

    public async Task ExportStationPackAsync(
        Func<CancellationToken, Task<bool>> ensurePlanned,
        Func<ReviewStageViewModel?> getReviewStage,
        Action<string, string> reportError,
        Action refreshCanBuild,
        CancellationToken cancellationToken)
    {
        if (!await ensurePlanned(cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        if (storage is null)
        {
            reportError("wizard.pack.storage", "Export failed: no storage provider.");
            return;
        }

        Result<HostComposition, Failure> approved = session.TryGetApplyComposition();
        if (!approved.IsOk)
        {
            reportError(approved.Error.Code, approved.Error.Message);
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Export Station pack",
                AllowMultiple = false,
            }).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        if (folders.Count == 0)
        {
            return;
        }

        string? path = folders[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            reportError("wizard.pack.path", "Export failed: could not resolve local folder path.");
            return;
        }

        Result<StationPackResult, Failure> packed =
            HostCompile.ExportStationPack(approved.Value, path);
        if (!packed.IsOk)
        {
            reportError(packed.Error.Code, packed.Error.Message);
            return;
        }

        ReviewStageViewModel reviewStage = getReviewStage()!;
        reviewStage.Build.SaveStatus = $"Station pack → {packed.Value.Directory}";
        reviewStage.Status.Set(reviewStage.Build.SaveStatus, false);
        refreshCanBuild();
    }
}
