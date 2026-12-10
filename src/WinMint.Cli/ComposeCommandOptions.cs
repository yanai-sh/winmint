using System.CommandLine;
using System.CommandLine.Parsing;

using WinMint.Orchestrator;

namespace WinMint.Cli;

/// <summary>Shared composition CLI options and binding for validate, plan, pack, and build commands.</summary>
internal sealed class ComposeCommandOptions
{
    public Option<string> ImageQuality { get; } = new("--image-quality")
    {
        Description = "Image quality lane: Test (default) or Release.",
        DefaultValueFactory = _ => "Test",
    };

    public Option<string?> ImageArchitecture { get; } = new("--image-architecture")
    {
        Description = "Target image CPU architecture for package validation (default arm64).",
    };

    public Option<bool> PackageAuditStrict { get; } = new("--package-audit-strict")
    {
        Description = "Fail closed when native ARM64 audit finds x64/emulated winget GUI binaries.",
    };

    public Option<bool> PackageStrict { get; } = new("--package-strict")
    {
        Description = "Force package jobs fail closed; otherwise Test is best-effort and Release is strict.",
    };

    public Option<bool> IncludeSmokeStubs { get; } = new("--include-smoke-stubs")
    {
        Description = "Include smoke.stub.* FirstLogon jobs (Smoke/acceptance harness). Default off.",
    };

    public Option<bool> SmokePlumbing { get; } = new("--smoke-plumbing")
    {
        Description =
            "Smoke plumbing: omit outbound package jobs and requiresNetwork=false. Requires --include-smoke-stubs; Test lane only.",
    };

    public Option<bool> IncludeWslPlatform { get; } = new("--include-wsl-platform")
    {
        Description =
            "Plan wsl.platform (Hyper-V Smoke mocks it). No stubs; no real WSL distro install required.",
    };

    public Option<bool> IncludeUsbMedia { get; } = new("--include-usb-media")
    {
        Description = "Plan PublishUsbMedia and write usb-media.json. Default off.",
    };

    public void AddTo(Command command)
    {
        command.Add(ImageQuality);
        command.Add(ImageArchitecture);
        command.Add(PackageAuditStrict);
        command.Add(PackageStrict);
        command.Add(IncludeSmokeStubs);
        command.Add(SmokePlumbing);
        command.Add(IncludeWslPlatform);
        command.Add(IncludeUsbMedia);
    }

    public bool TryBind(
        ParseResult parseResult,
        out HostComposeOptions options,
        out int exitCode,
        string sourceIsoPath = "",
        string? workDirectory = null,
        string? outputIsoPath = null,
        int? wimIndex = null)
    {
        if (!TryParseImageQuality(parseResult.GetValue(ImageQuality)!, out ImageQualityLane lane, out exitCode))
        {
            options = new HostComposeOptions();
            return false;
        }

        options = new HostComposeOptions(
            SourceIsoPath: sourceIsoPath,
            ImageQuality: lane,
            WorkDirectory: workDirectory,
            OutputIsoPath: outputIsoPath,
            WimIndex: wimIndex,
            PackageStrict: ParsePackageStrictOverride(parseResult, PackageStrict),
            PackageAuditStrict: parseResult.GetValue(PackageAuditStrict),
            IncludeSmokeStubs: parseResult.GetValue(IncludeSmokeStubs),
            SmokePlumbing: parseResult.GetValue(SmokePlumbing),
            IncludeWslPlatform: parseResult.GetValue(IncludeWslPlatform),
            ImageArchitecture: parseResult.GetValue(ImageArchitecture),
            IncludeUsbMedia: parseResult.GetValue(IncludeUsbMedia));
        return true;
    }

    internal static PackageStrictOverride ParsePackageStrictOverride(
        ParseResult parseResult,
        Option<bool> option)
    {
        OptionResult? result = parseResult.GetResult(option);
        if (result is null || result.Implicit)
        {
            return PackageStrictOverride.FromLane;
        }

        return result.GetValueOrDefault<bool>()
            ? PackageStrictOverride.Force
            : PackageStrictOverride.Suppress;
    }

    internal static bool TryParseImageQuality(string raw, out ImageQualityLane lane, out int exitCode)
    {
        if (Enum.TryParse(raw, true, out lane) && Enum.IsDefined(lane))
        {
            exitCode = 0;
            return true;
        }

        CliCommandHandlers.WriteErr($"Unsupported --image-quality '{raw}' (expected Test|Release).");
        lane = ImageQualityLane.Test;
        exitCode = 1;
        return false;
    }
}
