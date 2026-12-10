using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WinMint.Orchestrator;

/// <summary>Stage-flush-replace atomic writes for host-owned documents.</summary>
public static class AtomicFileWriter
{
    public static void WriteBytes(string destinationPath, ReadOnlySpan<byte> content)
    {
        string stagedPath = StageBytes(destinationPath, content);
        try
        {
            CommitStaged(stagedPath, destinationPath);
        }
        finally
        {
            TryDelete(stagedPath);
        }
    }

    public static void WriteJson<T>(
        string destinationPath,
        T value,
        JsonTypeInfo<T> typeInfo)
    {
        string stagedPath = StageJson(destinationPath, value, typeInfo);
        try
        {
            CommitStaged(stagedPath, destinationPath);
        }
        finally
        {
            TryDelete(stagedPath);
        }
    }

    public static string StageBytes(string destinationPath, ReadOnlySpan<byte> content)
    {
        string temporaryPath = CreateTemporaryPath(destinationPath);
        try
        {
            using FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            stream.Write(content);
            stream.Flush(flushToDisk: true);
            return temporaryPath;
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    public static string StageJson<T>(
        string destinationPath,
        T value,
        JsonTypeInfo<T> typeInfo)
    {
        string temporaryPath = CreateTemporaryPath(destinationPath);
        try
        {
            using FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            JsonSerializer.Serialize(stream, value, typeInfo);
            stream.WriteByte((byte)'\n');
            stream.Flush(flushToDisk: true);
            return temporaryPath;
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    public static void CommitStaged(string stagedPath, string destinationPath)
    {
        if (File.Exists(destinationPath))
        {
            File.Replace(stagedPath, destinationPath, destinationBackupFileName: null);
        }
        else
        {
            File.Move(stagedPath, destinationPath);
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string CreateTemporaryPath(string destinationPath)
    {
        string directory = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException($"Path has no parent directory: {destinationPath}");
        Directory.CreateDirectory(directory);
        return Path.Combine(
            directory,
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
    }
}
