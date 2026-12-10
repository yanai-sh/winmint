namespace WinMint.Tests;

/// <summary>
/// Serializes tests that redirect or assert on process-wide Console streams.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleCaptureDefinition
{
    public const string Name = "ConsoleCapture";
}
