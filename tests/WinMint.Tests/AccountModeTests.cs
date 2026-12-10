using System.Reflection;
using System.Text;

using WinMint.Orchestrator;
using WinMint.Wizard.ViewModels;

namespace WinMint.Tests;

public sealed class AccountModeTests
{
    [Fact]
    public void AccountProfile_exposes_only_localAutoLogon_mode_constant()
    {
        Assert.Equal("localAutoLogon", AccountProfile.LocalAutoLogonMode);
        FieldInfo[] staticFields = typeof(AccountProfile).GetFields(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.DoesNotContain(
            staticFields,
            static f => f.Name.Contains("OobeLocal", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_oobeLocal_rejected()
    {
        Result<Profile, IReadOnlyList<DocumentError>> result = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes("""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "oobeLocal"
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              }
            }
            """));

        Assert.False(result.IsOk);
        Assert.Contains(result.Error, i => i.Code == "account.mode.unsupported");
    }

    [Fact]
    public void Parse_localAutoLogon_requires_username_and_password()
    {
        Result<Profile, IReadOnlyList<DocumentError>> result = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes($$"""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "{{AccountProfile.LocalAutoLogonMode}}",
                "username": "winmint"
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              }
            }
            """));

        Assert.False(result.IsOk);
        Assert.Contains(result.Error, i => i.Code == "account.password.missing");
    }

    [Fact]
    public void Parse_localAutoLogon_still_requires_username()
    {
        Result<Profile, IReadOnlyList<DocumentError>> result = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes($$"""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "{{AccountProfile.LocalAutoLogonMode}}",
                "password": "lab-only"
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              }
            }
            """));

        Assert.False(result.IsOk);
        Assert.Contains(result.Error, i => i.Code == "account.username.missing");
    }

    [Fact]
    public void Plan_localAutoLogon_emits_AutoLogon_and_StampOfflineShell()
    {
        Profile profile = Parse($$"""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "{{AccountProfile.LocalAutoLogonMode}}",
                "username": "winmint",
                "password": "lab-only",
                "requireWifiDuringOobe": false
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk, result.IsOk ? "" : result.Error.Code + ": " + result.Error.Message);
        string xml = result.Value.Unattend.Xml;
        Assert.Contains("AutoLogon", xml, StringComparison.Ordinal);
        Assert.Contains("LocalAccounts", xml, StringComparison.Ordinal);
        Assert.Contains("<Username>winmint</Username>", xml, StringComparison.Ordinal);
        Assert.Contains(ServicingOpcode.StampOfflineShell, result.Value.Stages);
        Assert.DoesNotContain("FirstLogonCommands", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void SerializeProfile_roundtrips_localAutoLogon()
    {
        Profile profile = Parse($$"""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "{{AccountProfile.LocalAutoLogonMode}}",
                "username": "winmint",
                "password": "lab-only"
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              }
            }
            """);

        string json = Encoding.UTF8.GetString(BuildPlan.SerializeProfile(profile));
        Assert.Contains($"\"mode\": \"{AccountProfile.LocalAutoLogonMode}\"", json, StringComparison.Ordinal);

        Result<Profile, IReadOnlyList<DocumentError>> again = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes(json));
        Assert.True(again.IsOk, Format(again));
        Assert.Equal(AccountProfile.LocalAutoLogonMode, again.Value.Account.Mode);
        Assert.Equal("winmint", again.Value.Account.Username);
    }

    [Fact]
    public void WizardDraftCompile_emits_localAutoLogon_and_never_oobeLocal()
    {
        WizardDraftRequest request = new(
            Username: "  alice  ",
            Password: "lab-only",
            RequireWifi: false,
            DmaEnabled: true,
            Locale: "en-GB",
            GeoId: "242",
            TimeZoneId: "GMT Standard Time",
            LocationServices: true,
            StationOutcome: StationOutcomes.Comfort,
            Packages: new PackageSelection([], [], []),
            AdvancedWinget: null,
            AdvancedScoop: null,
            AdvancedWsl: null,
            SourceIsoPath: @"C:\iso\source.iso",
            WimIndex: 3,
            SelectionLabels: []);

        Result<WizardDraft, Failure> compiled = WizardDraftCompile.TryCompile(request);

        Assert.True(compiled.IsOk, compiled.IsOk ? "" : compiled.Error.Code + ": " + compiled.Error.Message);
        Assert.Equal(AccountProfile.LocalAutoLogonMode, compiled.Value.Profile.Account.Mode);
        Assert.Equal("alice", compiled.Value.Profile.Account.Username);
        Assert.Equal("lab-only", compiled.Value.Profile.Account.Password);

        // Even an incomplete draft (empty password during WIM probe) stays on localAutoLogon.
        Result<WizardDraft, Failure> incomplete = WizardDraftCompile.TryCompile(request with { Password = "" });
        Assert.True(incomplete.IsOk);
        Assert.Equal(AccountProfile.LocalAutoLogonMode, incomplete.Value.Profile.Account.Mode);

        // Serializing and re-parsing the incomplete draft fails closed with account.password.missing.
        byte[] incompleteJson = BuildPlan.SerializeProfile(incomplete.Value.Profile);
        Result<Profile, IReadOnlyList<DocumentError>> reparsed = BuildPlan.TryParseProfile(incompleteJson);
        Assert.False(reparsed.IsOk);
        Assert.Contains(reparsed.Error, static i => i.Code == "account.password.missing");
    }

    [Fact]
    public void Wizard_AccountStageViewModel_gates_IdentityReady_without_portable_mode()
    {
        int notifications = 0;
        AccountStageViewModel vm = new(() => notifications++);

        Assert.Equal("winmint", vm.Username);
        Assert.Equal("", vm.Password);
        Assert.False(vm.IdentityReady);

        vm.Password = "lab-only";
        Assert.True(vm.IdentityReady);
        Assert.True(notifications > 0);

        vm.Username = "   ";
        Assert.False(vm.IdentityReady);

        vm.Username = "operator";
        Assert.True(vm.IdentityReady);

        vm.Password = "";
        Assert.False(vm.IdentityReady);

        Assert.Null(typeof(AccountStageViewModel).GetProperty("IsPortable"));
        Assert.Null(typeof(AccountStageViewModel).GetField("OobeLocalMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
    }

    private static Profile Parse(string json)
    {
        Result<Profile, IReadOnlyList<DocumentError>> parsed = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes(json));
        if (!parsed.IsOk)
        {
            Assert.Fail(Format(parsed));
        }

        return parsed.Value;
    }

    private static string Format(Result<Profile, IReadOnlyList<DocumentError>> result) =>
        result.IsOk ? "ok" : string.Join("; ", result.Error.Select(i => $"{i.Code}: {i.Message}"));
}
