namespace WinMint.Tests;

internal sealed class TempDir : IDisposable
{
    public string FullPath { get; }

    public TempDir(string prefix = "winmint-test")
    {
        FullPath = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(FullPath);
    }

    public string Combine(params string[] parts) => Path.Combine([FullPath, .. parts]);

    public override string ToString() => FullPath;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(FullPath))
            {
                Directory.Delete(FullPath, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
