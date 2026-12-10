using WinMint.Orchestrator;

namespace WinMint.Wizard.ViewModels;

/// <summary>Pure projection from Wizard stage view models to compiled draft and footer status.</summary>
internal static class WizardDraftBuilder
{
    internal static Result<WizardDraft, Failure> TryBuild(
        SourceStageViewModel source,
        AccountStageViewModel account,
        SoftwareStageViewModel software)
    {
        Result<ChipAxisResolution, Failure> axis = ChipAxisResolve.TryResolve(
            software.SelectedToolChipKeys(),
            software.SelectedWslTokens(),
            software.TaskbarSurfaceForCompile,
            software.Desktop.Komorebi);
        if (!axis.IsOk)
        {
            return Result.Fail<WizardDraft, Failure>(axis.Error);
        }

        return WizardDraftCompile.TryCompile(
            new WizardDraftRequest(
                Username: account.Username,
                Password: account.Password,
                RequireWifi: account.RequireWifi,
                DmaEnabled: account.DmaEnabled,
                Locale: account.Locale,
                GeoId: account.GeoId,
                TimeZoneId: account.TimeZone,
                LocationServices: account.LocationServices,
                StationOutcome: software.Outcomes.Value,
                Packages: axis.Value.Packages,
                AdvancedWinget: software.Advanced.Winget,
                AdvancedScoop: software.Advanced.Scoop,
                AdvancedWsl: software.Advanced.Wsl,
                SourceIsoPath: source.SourceIsoPath,
                WimIndex: source.WimIndex,
                SelectionLabels: [.. axis.Value.SelectionLabels]));
    }

    internal static (string Status, bool Warn, bool Ready) ComputeFooter(
        bool isBusy,
        SourceStageViewModel source,
        AccountStageViewModel account)
    {
        if (isBusy)
        {
            return ("Building image…", false, true);
        }

        if (!source.IsReady)
        {
            return ("Select a Windows ISO to begin.", false, false);
        }

        if (!account.IdentityReady)
        {
            return ("Source ready · Set Account username and password", true, false);
        }

        string edition = source.SelectedWimIndex?.Name ?? "ISO";
        return ($"Ready · {edition} · {account.Username}", false, true);
    }
}
