using System.CommandLine;

using WinMint.Orchestrator;

namespace WinMint.Cli;

internal static class Program
{
    private static Task<int> Main(string[] args)
    {
        Argument<FileInfo> profileArgument = new("profile")
        {
            Description = "Path to a winmint.profile/v1 JSON document.",
        };

        Option<DirectoryInfo> outOption = new("--out", "-o")
        {
            Description = "Directory to write plan artifacts into.",
            Required = true,
        };

        Option<FileInfo> isoOption = new("--iso")
        {
            Description = "Path to the user-supplied Source ISO.",
            Required = true,
        };

        Option<DirectoryInfo> workOption = new("--work")
        {
            Description = "Servicing work directory (preserved on failure).",
            Required = true,
        };

        Option<FileInfo?> outIsoOption = new("--out-iso")
        {
            Description = "Output ISO path (defaults to <work>/winmint_{profile}_{lane}.iso).",
        };

        Option<int?> wimIndexOption = new("--wim-index")
        {
            Description = "install.wim index (default: 3 = Windows 11 Pro on consumer multi-edition ISOs).",
        };

        ComposeCommandOptions compose = new();

        Command validateCommand = new("validate", "Parse and plan a Profile; write nothing.")
        {
            profileArgument,
        };
        compose.AddTo(validateCommand);
        validateCommand.SetAction(parseResult =>
        {
            if (!compose.TryBind(parseResult, out HostComposeOptions options, out int exit))
            {
                return exit;
            }

            return CliCommandHandlers.RunValidate(parseResult.GetValue(profileArgument)!, options);
        });

        Command planCommand = new("plan", "Parse and plan a Profile; emit plan artifacts.")
        {
            profileArgument,
            outOption,
        };
        compose.AddTo(planCommand);
        planCommand.SetAction(parseResult =>
        {
            if (!compose.TryBind(parseResult, out HostComposeOptions options, out int exit))
            {
                return exit;
            }

            return CliCommandHandlers.RunPlan(
                parseResult.GetValue(profileArgument)!,
                parseResult.GetValue(outOption)!,
                options);
        });

        Command buildCommand = new("build", "Plan a Profile and apply ImageServicing (one elevated Invoke-ServicingPlan).")
        {
            profileArgument,
            isoOption,
            workOption,
            outIsoOption,
            wimIndexOption,
        };
        compose.AddTo(buildCommand);
        buildCommand.SetAction(async (parseResult, ct) =>
        {
            FileInfo iso = parseResult.GetValue(isoOption)!;
            DirectoryInfo work = parseResult.GetValue(workOption)!;
            FileInfo? outIso = parseResult.GetValue(outIsoOption);
            int? wimIndex = parseResult.GetValue(wimIndexOption);
            if (!compose.TryBind(
                    parseResult,
                    out HostComposeOptions options,
                    out int exit,
                    sourceIsoPath: iso.FullName,
                    workDirectory: work.FullName,
                    outputIsoPath: outIso?.FullName,
                    wimIndex: wimIndex))
            {
                return exit;
            }

            return await CliCommandHandlers.RunBuildAsync(
                    parseResult.GetValue(profileArgument)!,
                    work,
                    options,
                    ct)
                .ConfigureAwait(false);
        });

        Command packagesCheckCommand = new(
            "packages-check",
            "Refresh the live ARM64 package catalog proof.");
        packagesCheckCommand.SetAction(
            async (_, ct) => await CliCommandHandlers.RunPackagesCheckAsync(ct).ConfigureAwait(false));

        Option<DirectoryInfo> emitOutOption = new("--out", "-o")
        {
            Description = "Directory for curated Profile + bootstrap.password.",
            Required = true,
        };
        Command emitDefaultsCommand = new(
            "emit-defaults",
            "Write product-curated Profile ids + generated bootstrap password (issue #136).")
        {
            emitOutOption,
        };
        emitDefaultsCommand.SetAction(parseResult =>
            CliCommandHandlers.RunEmitDefaults(parseResult.GetValue(emitOutOption)!));

        Option<DirectoryInfo> packOutOption = new("--out", "-o")
        {
            Description = "Directory for the Station pack (Profile + plan siblings).",
            Required = true,
        };
        Command packCommand = new(
            "pack",
            "Export a Station pack: Profile (Apply intent) plus plan/configure siblings (#141).")
        {
            profileArgument,
            packOutOption,
        };
        compose.AddTo(packCommand);
        packCommand.SetAction(parseResult =>
        {
            if (!compose.TryBind(parseResult, out HostComposeOptions options, out int exit))
            {
                return exit;
            }

            return CliCommandHandlers.RunPack(
                parseResult.GetValue(profileArgument)!,
                parseResult.GetValue(packOutOption)!,
                options);
        });

        RootCommand root = new("WinMint — Profile plan and ImageServicing build")
        {
            validateCommand,
            planCommand,
            packCommand,
            buildCommand,
            packagesCheckCommand,
            emitDefaultsCommand,
        };

        return root.Parse(args).InvokeAsync();
    }

    internal static PackageStrictOverride ParsePackageStrictOverride(
        ParseResult parseResult,
        Option<bool> option) =>
        ComposeCommandOptions.ParsePackageStrictOverride(parseResult, option);

    internal static bool TryParseImageQuality(string raw, out ImageQualityLane lane, out int exitCode) =>
        ComposeCommandOptions.TryParseImageQuality(raw, out lane, out exitCode);

    internal static bool TryLoadPlan(
        FileInfo profilePath,
        out HostPlan? plan,
        out Profile? profile,
        out int exitCode,
        HostComposeOptions? options = null) =>
        CliCommandHandlers.TryLoadPlan(profilePath, out plan, out profile, out exitCode, options);

    internal static void OnApplyProgress(string line) =>
        CliCommandHandlers.OnApplyProgress(line);

    internal static void WritePlanHonesty(HostReview review) =>
        CliCommandHandlers.WritePlanHonesty(review);
}
