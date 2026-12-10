using WinMint.Contracts;
using WinMint.Provisioning;

namespace WinMint.Tests;

public sealed class BundleLoaderTests
{
    [Fact]
    public void LoadFromFile_unknown_job_kind_fails_closed()
    {
        using TempDir dir = new("winmint-bundle-kind");
        string path = dir.Combine("bundle.json");
        File.WriteAllText(
            path,
            $$"""
            {
              "schemaVersion": "{{BundleLoader.SchemaVersion}}",
              "supervisorPath": "C:\\Windows\\WinMint\\WinMint.Provisioning.exe",
              "username": "winmint",
              "password": "lab",
              "dmaEnabled": false,
              "settle": null
            }
            """);
        File.WriteAllText(
            dir.Combine("jobs.json"),
            $$"""
            {
              "schemaVersion": "{{BundleLoader.JobsSchemaVersion}}",
              "jobs": [{ "id": "test.browser", "kind": "browser" }]
            }
            """);

        BundleLoadResult loaded = BundleLoader.LoadFromFile(path);
        Assert.False(loaded.IsOk);
        Assert.Equal("jobs.kind.unknown", loaded.Error.Code);
        Assert.Contains("browser", loaded.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromFile_parses_known_kinds_to_enum()
    {
        using TempDir dir = new("winmint-bundle-ok");
        string path = dir.Combine("bundle.json");
        File.WriteAllText(
            path,
            $$"""
            {
              "schemaVersion": "{{BundleLoader.SchemaVersion}}",
              "supervisorPath": "C:\\Windows\\WinMint\\WinMint.Provisioning.exe",
              "username": "winmint",
              "password": "lab",
              "dmaEnabled": false,
              "settle": null
            }
            """);
        File.WriteAllText(
            dir.Combine("jobs.json"),
            $$"""
            {
              "schemaVersion": "{{BundleLoader.JobsSchemaVersion}}",
              "jobs": [
                { "id": "smoke.stub.ready", "kind": "stub" },
                { "id": "winget.jqlang.jq", "kind": "winget", "packageId": "jqlang.jq" },
                { "id": "scoop.curl", "kind": "scoop", "packageId": "curl" },
                { "id": "wsl.Ubuntu", "kind": "wsl", "packageId": "Ubuntu" },
                { "id": "debloat.appx.safetyNet", "kind": "appx.safetyNet" },
                { "id": "shell.chrome", "kind": "shell.chrome" }
              ]
            }
            """);

        BundleLoadResult loaded = BundleLoader.LoadFromFile(path);
        Assert.True(loaded.IsOk, loaded.IsOk ? null : $"{loaded.Error.Code}: {loaded.Error.Message}");
        Assert.Equal(
            [
                ProvisionJobKind.Stub,
                ProvisionJobKind.Winget,
                ProvisionJobKind.Scoop,
                ProvisionJobKind.Wsl,
                ProvisionJobKind.AppxSafetyNet,
                ProvisionJobKind.ShellChrome,
            ],
            loaded.Value.Jobs.Select(j => j.Kind).ToArray());
    }
}
