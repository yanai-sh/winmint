using System.Text.Json;
using System.Xml.Linq;

using WinMint.Contracts;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

public class MachineSetupTests
{
    [Fact]
    public async Task MachineSetup_rejects_defaultuser0_with_AutoAdminLogon()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle(ProvisioningSession.ForbiddenAutologonUser, "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.account.forbidden", result.FinalStatus.Code);
        Assert.False(winlogon.AutoAdminLogon);
        Assert.Null(winlogon.DefaultUserName);
        Assert.Equal(0, secrets.WipeCount);
    }

    [Fact]
    public async Task MachineSetup_stamps_autologon_and_wipes_secrets_when_Shell_ok()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.True(winlogon.AutoAdminLogon);
        Assert.Equal("winmint", winlogon.DefaultUserName);
        Assert.Equal("lab-only", winlogon.DefaultPassword);
        Assert.Equal(SupervisorPath, winlogon.Shell);
        Assert.Equal(1, secrets.WipeCount);
        Assert.Equal("", secrets.LastBundle!.Account.Password);
    }

    [Fact]
    public async Task MachineSetup_empty_credentials_fails()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = "explorer.exe" };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("", "");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.account.empty", result.FinalStatus.Code);
        Assert.Equal(0, secrets.WipeCount);
    }

    [Fact]
    public async Task MachineSetup_stamps_oobe_complete_as_system()
    {
        int stampCount = 0;
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets, stampOobeComplete: () => stampCount++),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(1, stampCount);
    }

    [Fact]
    public async Task MachineSetup_completes_when_oobe_stamp_throws()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(
                winlogon,
                secrets,
                stampOobeComplete: () => throw new InvalidOperationException("simulated stamp failure")),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
    }

    [Fact]
    public async Task MachineSetup_restamps_Shell_when_mismatched_then_succeeds()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = "explorer.exe" };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(SupervisorPath, winlogon.Shell);
        Assert.Equal(1, secrets.WipeCount);
    }

    [Fact]
    public async Task MachineSetup_fails_closed_when_Shell_restamp_does_not_stick()
    {
        FakeWinlogonRegistry winlogon = new()
        {
            Shell = "explorer.exe",
            ShellWriteNoOp = true,
        };
        RecordingWipeSecrets secrets = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.shell.verifyFailed", result.FinalStatus.Code);
        Assert.Equal(1, secrets.WipeCount);
        Assert.True(winlogon.AutoAdminLogon);
    }

    [Fact]
    public async Task MachineSetup_cancelled_returns_Failed_not_throw()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets),
            cts.Token);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.cancelled", result.FinalStatus.Code);
        Assert.False(winlogon.AutoAdminLogon);
    }

    [Fact]
    public async Task MachineSetup_repairs_winget_framework_acls_when_Appx_present()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        RecordingAppx appx = new();
        ProvisioningBundle bundle = MinimalBundle("winmint", "lab-only");

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            bundle,
            Env(winlogon, secrets, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(1, appx.EnsureSystemFullControlCalls);
    }

    [Fact]
    public async Task MachineSetup_removes_defaultuser0_via_LocalAccounts()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        RecordingLocalAccounts accounts = new();

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets, localAccounts: accounts),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal([ProvisioningSession.ForbiddenAutologonUser], accounts.Deleted);
        Assert.Equal(["winmint"], accounts.DeferredTriggerUsers);
        Assert.DoesNotContain(ProvisioningSession.ForbiddenAutologonUser, accounts.DeferredTriggerUsers);
    }

    [Fact]
    public void Win32LocalAccounts_deferred_task_xml_scopes_logon_trigger_to_configured_user()
    {
        string xml = Win32LocalAccounts.BuildDeferredCleanupTaskXml(
            ProvisioningSession.ForbiddenAutologonUser,
            "winmint");

        XDocument doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        XElement task = Assert.IsType<XElement>(doc.Root);
        Assert.Equal(ns + "Task", task.Name);
        Assert.Equal("1.2", (string?)task.Attribute("version"));

        XElement? logonTrigger = task.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
        Assert.NotNull(logonTrigger);
        Assert.Equal("true", logonTrigger.Element(ns + "Enabled")?.Value);
        Assert.Equal("winmint", logonTrigger.Element(ns + "UserId")?.Value);

        XElement? principal = task.Element(ns + "Principals")?.Element(ns + "Principal");
        Assert.NotNull(principal);
        Assert.Equal("S-1-5-18", principal.Element(ns + "UserId")?.Value);
        Assert.Equal("HighestAvailable", principal.Element(ns + "RunLevel")?.Value);

        XElement? exec = task.Element(ns + "Actions")?.Element(ns + "Exec");
        Assert.NotNull(exec);
        Assert.Equal("cmd.exe", exec.Element(ns + "Command")?.Value);
        string? arguments = exec.Element(ns + "Arguments")?.Value;
        Assert.NotNull(arguments);
        Assert.Contains("net user defaultuser0 /delete", arguments, StringComparison.Ordinal);
        Assert.Contains(@"WinMint\RemoveOobeTempUser", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Win32LocalAccounts_deferred_task_xml_rejects_triggering_on_deleted_user()
    {
        _ = Assert.Throws<ArgumentException>(() =>
            Win32LocalAccounts.BuildDeferredCleanupTaskXml(
                ProvisioningSession.ForbiddenAutologonUser,
                ProvisioningSession.ForbiddenAutologonUser));
        _ = Assert.Throws<ArgumentException>(() =>
            Win32LocalAccounts.BuildDeferredCleanupTaskXml(
                ProvisioningSession.ForbiddenAutologonUser,
                "DEFAULTUSER0"));
    }

    [Theory]
    [InlineData("", "winmint")]
    [InlineData("   ", "winmint")]
    [InlineData("defaultuser0&whoami", "winmint")]
    [InlineData("defaultuser0", "")]
    [InlineData("defaultuser0", "   ")]
    public void Win32LocalAccounts_deferred_task_xml_rejects_invalid_usernames(
        string usernameToDelete,
        string triggerUsername)
    {
        _ = Assert.Throws<ArgumentException>(() =>
            Win32LocalAccounts.BuildDeferredCleanupTaskXml(usernameToDelete, triggerUsername));
    }

    [Fact]
    public async Task MachineSetup_wipes_bundle_password_on_disk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "winmint-wipe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "bundle.json");
        try
        {
            File.WriteAllText(
                path,
                $$"""
                {
                  "schemaVersion": "{{BundleLoader.SchemaVersion}}",
                  "supervisorPath": {{JsonSerializer.Serialize(WinMint.Orchestrator.ImageServicing.ShellStampGuestPath)}},
                  "username": "winmint",
                  "password": "lab-secret",
                  "dmaEnabled": true,
                  "settle": null
                }
                """);
            File.WriteAllText(
                Path.Combine(dir, "jobs.json"),
                $$"""
                {
                  "schemaVersion": "{{BundleLoader.JobsSchemaVersion}}",
                  "jobs": []
                }
                """);

            BundleLoadResult loaded = BundleLoader.LoadFromFile(path);
            Assert.True(loaded.IsOk, loaded.IsOk ? null : $"{loaded.Error.Code}: {loaded.Error.Message}");
            ProvisioningBundle bundle = loaded.Value;
            Assert.Equal("lab-secret", bundle.Account.Password);

            FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
            SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
                bundle,
                Env(
                    winlogon,
                    wipeSecrets: _ => BundlePasswordWipe.WipeBundlePassword(path)),
                TestContext.Current.CancellationToken);

            Assert.Equal(SessionOutcome.Complete, result.Outcome);

            string onDisk = File.ReadAllText(path);
            Assert.DoesNotContain("lab-secret", onDisk, StringComparison.Ordinal);

            using JsonDocument doc = JsonDocument.Parse(onDisk);
            Assert.Equal("", doc.RootElement.GetProperty("password").GetString());
            Assert.Equal("winmint", doc.RootElement.GetProperty("username").GetString());

            BundleLoadResult reloadedResult = BundleLoader.LoadFromFile(path);
            Assert.True(reloadedResult.IsOk);
            Assert.Equal("", reloadedResult.Value.Account.Password);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // ponytail: best-effort temp cleanup
            }
        }
    }

    [Fact]
    public async Task MachineSetup_completes_when_LocalAccounts_delete_throws()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ThrowingLocalAccounts accounts = new();

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets, localAccounts: accounts),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.True(winlogon.AutoAdminLogon);
        Assert.Equal(1, secrets.WipeCount);
    }

    [Fact]
    public async Task MachineSetup_repairs_device_region_when_dma_on()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ScriptedDmaSetupRegion dmaSetup = new(ScriptedDmaSetupRegion.DmaSetupStep.Repaired);

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets, dmaSetup: dmaSetup),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(1, dmaSetup.EnsureCalls);
    }

    [Fact]
    public async Task MachineSetup_completes_when_device_region_write_is_unauthorized()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ScriptedDmaSetupRegion dmaSetup = new(ScriptedDmaSetupRegion.DmaSetupStep.ThrowUnauthorized);

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets, dmaSetup: dmaSetup),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal("machineSetup.ok", result.FinalStatus.Code);
        Assert.True(winlogon.AutoAdminLogon);
        Assert.Equal(1, secrets.WipeCount);
        Assert.Equal(1, dmaSetup.EnsureCalls);
    }

    [Fact]
    public async Task MachineSetup_fails_when_device_region_verify_fails()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        ScriptedDmaSetupRegion dmaSetup = new(
            ScriptedDmaSetupRegion.DmaSetupStep.Throw("DeviceRegion verify failed"));

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            Env(winlogon, secrets, dmaSetup: dmaSetup),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.dmaSetupRegionFailed", result.FinalStatus.Code);
        Assert.Equal(1, secrets.WipeCount);
    }

    [Fact]
    public async Task MachineSetup_fails_closed_when_DmaSetup_is_null()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        RecordingWipeSecrets secrets = new();
        MachineSetupEnvironment env = new(
            Winlogon: winlogon,
            WipeSecrets: secrets.Wipe,
            DmaSetup: null);

        SessionResult result = await ProvisioningSession.RunMachineSetupAsync(
            MinimalBundle("winmint", "lab-only"),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("machineSetup.dmaSetupRegionFailed", result.FinalStatus.Code);
    }

    private static ProvisioningBundle MinimalBundle(string username, string password) =>
        new(
            Account: new AccountStamp(username, password),
            Dma: new DmaSettleTarget("en-GB", 242, "GMT Standard Time", true),
            Jobs: [],
            Policy: SessionPolicy.SmokeDefaults,
            SupervisorShellPath: SupervisorPath);

    private static MachineSetupEnvironment Env(
        IWinlogonRegistry winlogon,
        RecordingWipeSecrets? secrets = null,
        Action<ProvisioningBundle>? wipeSecrets = null,
        IAppxPackageManager? appx = null,
        ILocalAccounts? localAccounts = null,
        IDmaSetupRegion? dmaSetup = null,
        Action? stampOobeComplete = null) =>
        new(
            Winlogon: winlogon,
            WipeSecrets: wipeSecrets ?? secrets!.Wipe,
            Appx: appx,
            LocalAccounts: localAccounts,
            DmaSetup: dmaSetup ?? new OkDmaSetupRegion(),
            StampOobeComplete: stampOobeComplete);
}
