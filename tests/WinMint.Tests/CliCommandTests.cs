using System.Reflection;

using WinMint.Orchestrator;

using CliProgram = WinMint.Cli.Program;

namespace WinMint.Tests;

[Collection(ConsoleCaptureDefinition.Name)]
public sealed class CliCommandTests
{
    private static readonly MethodInfo MainMethod =
        typeof(CliProgram).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(CliProgram).FullName, "Main");

    private static readonly MethodInfo TryParseImageQualityMethod =
        typeof(CliProgram).GetMethod("TryParseImageQuality", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(CliProgram).FullName, "TryParseImageQuality");

    private static readonly MethodInfo TryLoadPlanMethod =
        typeof(CliProgram).GetMethod("TryLoadPlan", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(CliProgram).FullName, "TryLoadPlan");

    private static readonly MethodInfo WritePlanHonestyMethod =
        typeof(CliProgram).GetMethod("WritePlanHonesty", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(CliProgram).FullName, "WritePlanHonesty");

    private static readonly MethodInfo OnApplyProgressMethod =
        typeof(CliProgram).GetMethod("OnApplyProgress", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(CliProgram).FullName, "OnApplyProgress");

    [Fact]
    public async Task Validate_succeeds_for_valid_profile()
    {
        using TempDir dir = new("winmint-cli-validate");
        string profilePath = WriteValidProfile(dir);

        (int exit, string stdout, string stderr) = await InvokeCliAsync("validate", profilePath);

        Assert.Equal(0, exit);
        Assert.Contains("Profile OK; plan OK.", stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.Trim());
    }

    [Fact]
    public async Task Validate_returns_nonzero_for_missing_profile()
    {
        using TempDir dir = new("winmint-cli-validate-missing");
        string missing = dir.Combine("nope.profile.json");

        (int exit, string _, string stderr) = await InvokeCliAsync("validate", missing);

        Assert.Equal(1, exit);
        Assert.Contains("Profile not found:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_returns_nonzero_for_invalid_profile_document()
    {
        using TempDir dir = new("winmint-cli-validate-bad");
        string profilePath = dir.Combine("bad.profile.json");
        File.WriteAllText(profilePath, """
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "localAutoLogon",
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
            """);

        (int exit, string _, string stderr) = await InvokeCliAsync("validate", profilePath);

        Assert.Equal(1, exit);
        Assert.Contains("account.password.missing", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_rejects_unsupported_image_quality()
    {
        using TempDir dir = new("winmint-cli-validate-lane");
        string profilePath = WriteValidProfile(dir);

        (int exit, string _, string stderr) = await InvokeCliAsync(
            "validate", profilePath, "--image-quality", "Nightly");

        Assert.Equal(1, exit);
        Assert.Contains("Unsupported --image-quality 'Nightly'", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_rejects_smoke_plumbing_without_stubs()
    {
        using TempDir dir = new("winmint-cli-validate-plumbing");
        string profilePath = WriteValidProfile(dir);

        (int exit, string _, string stderr) = await InvokeCliAsync(
            "validate", profilePath, "--smoke-plumbing");

        Assert.Equal(1, exit);
        Assert.False(string.IsNullOrWhiteSpace(stderr));
    }

    [Fact]
    public async Task Validate_accepts_release_lane_with_flags()
    {
        using TempDir dir = new("winmint-cli-validate-release");
        string profilePath = WriteValidProfile(dir);

        (int exit, string stdout, string _) = await InvokeCliAsync(
            "validate",
            profilePath,
            "--image-quality",
            "Release",
            "--package-strict",
            "false",
            "--include-usb-media");

        Assert.Equal(0, exit);
        Assert.Contains("Profile OK; plan OK.", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_exports_artifacts_and_writes_honesty()
    {
        using TempDir dir = new("winmint-cli-plan");
        string profilePath = WriteValidProfile(dir);
        string outDir = dir.Combine("plan-out");

        (int exit, string stdout, string stderr) = await InvokeCliAsync(
            "plan", profilePath, "--out", outDir);

        Assert.Equal(0, exit);
        Assert.Contains("Wrote plan artifacts to", stdout, StringComparison.Ordinal);
        Assert.Contains("Lane: Test", stdout, StringComparison.Ordinal);
        Assert.Contains("Warning:", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outDir, "unattend.xml")));
        Assert.True(File.Exists(Path.Combine(outDir, "jobs.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "manifest.json")));
    }

    [Fact]
    public async Task Plan_fails_when_required_out_option_missing()
    {
        using TempDir dir = new("winmint-cli-plan-no-out");
        string profilePath = WriteValidProfile(dir);

        (int exit, string _, string stderr) = await InvokeCliAsync("plan", profilePath);

        Assert.NotEqual(0, exit);
        Assert.Contains("--out", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_exports_station_pack_with_password_sibling()
    {
        using TempDir dir = new("winmint-cli-pack");
        string profilePath = WritePasswordPathProfile(dir);
        string outDir = dir.Combine("station-pack");

        (int exit, string stdout, string stderr) = await InvokeCliAsync(
            "pack", profilePath, "--out", outDir);

        Assert.Equal(0, exit);
        Assert.Contains("Wrote Station pack to", stdout, StringComparison.Ordinal);
        Assert.Contains("Lane: Test", stdout, StringComparison.Ordinal);
        Assert.Contains("Warning:", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outDir, "winmint.profile.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "password.txt")));
        Assert.True(File.Exists(Path.Combine(outDir, "unattend.xml")));
    }

    [Fact]
    public async Task Pack_rejects_bad_image_quality()
    {
        using TempDir dir = new("winmint-cli-pack-bad-lane");
        string profilePath = WriteValidProfile(dir);
        string outDir = dir.Combine("pack-out");

        (int exit, string _, string stderr) = await InvokeCliAsync(
            "pack", profilePath, "--out", outDir, "--image-quality", "Invalid");

        Assert.Equal(1, exit);
        Assert.Contains("Unsupported --image-quality 'Invalid'", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public async Task EmitDefaults_writes_curated_profile_and_bootstrap_password()
    {
        using TempDir dir = new("winmint-cli-emit-defaults");
        string outDir = dir.Combine("curated");

        (int exit, string stdout, string stderr) = await InvokeCliAsync("emit-defaults", "--out", outDir);

        Assert.Equal(0, exit);
        Assert.Contains("Wrote curated Profile", stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.Trim());

        string profilePath = Path.Combine(outDir, "winmint.profile.json");
        string passwordPath = Path.Combine(outDir, "bootstrap.password");
        Assert.True(File.Exists(profilePath));
        Assert.True(File.Exists(passwordPath));

        (int validateExit, string validateOut, string _) = await InvokeCliAsync("validate", profilePath);
        Assert.Equal(0, validateExit);
        Assert.Contains("Profile OK; plan OK.", validateOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmitDefaults_requires_out_option()
    {
        (int exit, string _, string stderr) = await InvokeCliAsync("emit-defaults");

        Assert.NotEqual(0, exit);
        Assert.Contains("--out", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackagesCheck_command_is_registered_and_rejects_unknown_options()
    {
        (int helpExit, string helpOut, string _) = await InvokeCliAsync("packages-check", "--help");
        Assert.Equal(0, helpExit);
        Assert.Contains("packages-check", helpOut, StringComparison.Ordinal);

        (int badExit, string _, string badErr) = await InvokeCliAsync("packages-check", "--no-such-option");
        Assert.NotEqual(0, badExit);
        Assert.Contains("--no-such-option", badErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_validates_required_options_and_image_quality()
    {
        using TempDir dir = new("winmint-cli-build-opts");
        string profilePath = WriteValidProfile(dir);
        string workDir = dir.Combine("work");
        string fakeIso = dir.Combine("missing.iso");

        (int missingOptsExit, string _, string missingOptsErr) = await InvokeCliAsync("build", profilePath);
        Assert.NotEqual(0, missingOptsExit);
        Assert.Contains("--iso", missingOptsErr, StringComparison.Ordinal);
        Assert.Contains("--work", missingOptsErr, StringComparison.Ordinal);

        (int badLaneExit, string _, string badLaneErr) = await InvokeCliAsync(
            "build", profilePath, "--iso", fakeIso, "--work", workDir, "--image-quality", "Canary");
        Assert.Equal(1, badLaneExit);
        Assert.Contains("Unsupported --image-quality 'Canary'", badLaneErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_fails_closed_before_apply_when_iso_missing_or_options_invalid()
    {
        using TempDir dir = new("winmint-cli-build-compose-fail");
        string profilePath = WriteValidProfile(dir);
        string workDir = dir.Combine("work");
        string missingIso = dir.Combine("does-not-exist.iso");

        (int missingIsoExit, string _, string missingIsoErr) = await InvokeCliAsync(
            "build", profilePath, "--iso", missingIso, "--work", workDir);
        Assert.Equal(1, missingIsoExit);
        Assert.Contains($"Work directory preserved: {workDir}", missingIsoErr, StringComparison.Ordinal);

        string existingIso = dir.Combine("stub.iso");
        File.WriteAllBytes(existingIso, [0x00, 0x01]);
        (int badPlumbingExit, string _, string badPlumbingErr) = await InvokeCliAsync(
            "build", profilePath, "--iso", existingIso, "--work", workDir, "--smoke-plumbing");
        Assert.Equal(1, badPlumbingExit);
        Assert.Contains($"Work directory preserved: {workDir}", badPlumbingErr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Test", true, ImageQualityLane.Test, 0)]
    [InlineData("test", true, ImageQualityLane.Test, 0)]
    [InlineData("Release", true, ImageQualityLane.Release, 0)]
    [InlineData("RELEASE", true, ImageQualityLane.Release, 0)]
    [InlineData("", false, ImageQualityLane.Test, 1)]
    [InlineData("Debug", false, ImageQualityLane.Test, 1)]
    [InlineData("99", false, ImageQualityLane.Test, 1)]
    public void TryParseImageQuality_handles_valid_case_insensitive_and_invalid_values(
        string raw,
        bool expectedOk,
        ImageQualityLane expectedLane,
        int expectedExit)
    {
        object?[] parameters = [raw, null, null];
        (bool ok, string _, string stderr) = CaptureConsole(() =>
            (bool)TryParseImageQualityMethod.Invoke(null, parameters)!);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedLane, Assert.IsType<ImageQualityLane>(parameters[1]));
        Assert.Equal(expectedExit, Assert.IsType<int>(parameters[2]));
        if (expectedOk)
        {
            Assert.Equal(string.Empty, stderr);
        }
        else
        {
            Assert.Contains($"Unsupported --image-quality '{raw}'", stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TryLoadPlan_handles_missing_invalid_and_valid_profiles()
    {
        using TempDir dir = new("winmint-cli-tryload");

        // Missing file
        FileInfo missing = new(dir.Combine("missing.json"));
        object?[] missingArgs = [missing, null, null, null, null];
        (bool missingOk, string _, string missingErr) = CaptureConsole(() =>
            (bool)TryLoadPlanMethod.Invoke(null, missingArgs)!);
        Assert.False(missingOk);
        Assert.Null(missingArgs[1]);
        Assert.Null(missingArgs[2]);
        Assert.Equal(1, Assert.IsType<int>(missingArgs[3]));
        Assert.Contains("Profile not found:", missingErr, StringComparison.Ordinal);

        // Invalid document
        string badPath = dir.Combine("invalid.json");
        File.WriteAllText(badPath, "{ not-json");
        object?[] badArgs = [new FileInfo(badPath), null, null, null, null];
        (bool badOk, string _, string badErr) = CaptureConsole(() =>
            (bool)TryLoadPlanMethod.Invoke(null, badArgs)!);
        Assert.False(badOk);
        Assert.Equal(1, Assert.IsType<int>(badArgs[3]));
        Assert.False(string.IsNullOrWhiteSpace(badErr));

        // Valid profile + invalid HostComposeOptions (smoke plumbing without stubs)
        string validPath = WriteValidProfile(dir);
        object?[] badPlanArgs =
        [
            new FileInfo(validPath),
            null,
            null,
            null,
            new HostComposeOptions(SmokePlumbing: true, IncludeSmokeStubs: false),
        ];
        (bool badPlanOk, string _, string badPlanErr) = CaptureConsole(() =>
            (bool)TryLoadPlanMethod.Invoke(null, badPlanArgs)!);
        Assert.False(badPlanOk);
        Assert.Equal(1, Assert.IsType<int>(badPlanArgs[3]));
        Assert.False(string.IsNullOrWhiteSpace(badPlanErr));

        // Valid profile + default options
        object?[] okArgs = [new FileInfo(validPath), null, null, null, null];
        (bool ok, string _, string okErr) = CaptureConsole(() =>
            (bool)TryLoadPlanMethod.Invoke(null, okArgs)!);
        Assert.True(ok);
        Assert.IsType<HostPlan>(okArgs[1]);
        Assert.IsType<Profile>(okArgs[2]);
        Assert.Equal(0, Assert.IsType<int>(okArgs[3]));
        Assert.Equal(string.Empty, okErr);
    }

    [Fact]
    public void WritePlanHonesty_routes_warnings_to_stderr_and_info_to_stdout()
    {
        using TempDir dir = new("winmint-cli-honesty");
        string profilePath = WriteValidProfile(dir);
        Result<Profile, IReadOnlyList<DocumentError>> parsed = ProfileFile.TryLoad(profilePath);
        Assert.True(parsed.IsOk);

        // Network-requiring plan emits a Warning: line -> routed to stderr
        Result<HostPlan, HostComposeError> networkPlan = HostCompile.PlanDocument(
            parsed.Value,
            new HostComposeOptions(ImageQuality: ImageQualityLane.Test));
        Assert.True(networkPlan.IsOk);

        (_, string netOut, string netErr) = CaptureConsole(() =>
        {
            _ = WritePlanHonestyMethod.Invoke(null, [networkPlan.Value.Review]);
            return 0;
        });

        Assert.Contains("Lane: Test", netOut, StringComparison.Ordinal);
        Assert.Contains("requiresNetwork=true", netOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Warning:", netOut, StringComparison.Ordinal);
        Assert.Contains("Warning:", netErr, StringComparison.Ordinal);

        // Smoke-plumbing plan has requiresNetwork=false -> no Warning: lines
        Result<HostPlan, HostComposeError> offlinePlan = HostCompile.PlanDocument(
            parsed.Value,
            new HostComposeOptions(
                ImageQuality: ImageQualityLane.Test,
                IncludeSmokeStubs: true,
                SmokePlumbing: true));
        Assert.True(offlinePlan.IsOk);

        (_, string offOut, string offErr) = CaptureConsole(() =>
        {
            _ = WritePlanHonestyMethod.Invoke(null, [offlinePlan.Value.Review]);
            return 0;
        });

        Assert.Contains("Lane: Test", offOut, StringComparison.Ordinal);
        Assert.Contains("requiresNetwork=false", offOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, offErr);
    }

    [Fact]
    public void OnApplyProgress_routes_quiet_lines_to_stderr_and_other_lines_to_stdout()
    {
        (_, string stdout, string stderr) = CaptureConsole(() =>
        {
            _ = OnApplyProgressMethod.Invoke(null, ["stage Mounting image"]);
            _ = OnApplyProgressMethod.Invoke(null, ["quiet 120s without log growth"]);
            return 0;
        });

        Assert.Contains("stage Mounting image", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("quiet ", stdout, StringComparison.Ordinal);
        Assert.Contains("quiet 120s without log growth", stderr, StringComparison.Ordinal);
    }

    private static string WriteValidProfile(TempDir dir)
    {
        string path = dir.Combine("test.profile.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "localAutoLogon",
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
        return path;
    }

    private static string WritePasswordPathProfile(TempDir dir)
    {
        File.WriteAllText(dir.Combine("password.txt"), "pack-secret\n");
        string path = dir.Combine("pack.profile.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "localAutoLogon",
                "username": "winmint",
                "passwordPath": "password.txt",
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
        return path;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> InvokeCliAsync(params string[] args)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalErr = Console.Error;
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            Task<int> task = (Task<int>)MainMethod.Invoke(null, [args])!;
            int exitCode = await task;
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    private static (T Result, string StdOut, string StdErr) CaptureConsole<T>(Func<T> action)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalErr = Console.Error;
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            T result = action();
            return (result, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}
