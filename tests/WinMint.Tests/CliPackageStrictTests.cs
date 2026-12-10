using System.CommandLine;

using WinMint.Orchestrator;

using CliProgram = WinMint.Cli.Program;

namespace WinMint.Tests;

public sealed class CliPackageStrictTests
{
    [Theory]
    [InlineData(null, PackageStrictOverride.FromLane)]
    [InlineData(true, PackageStrictOverride.Force)]
    [InlineData(false, PackageStrictOverride.Suppress)]
    public void Package_strict_flag_preserves_absence_and_explicit_bool(
        bool? flag,
        PackageStrictOverride expected)
    {
        Option<bool> option = new("--package-strict");
        RootCommand root = new() { option };
        string[] args = flag switch
        {
            null => [],
            true => ["--package-strict"],
            false => ["--package-strict", "false"],
        };
        ParseResult parsed = root.Parse(args);

        Assert.Equal(expected, CliProgram.ParsePackageStrictOverride(parsed, option));
    }
}
