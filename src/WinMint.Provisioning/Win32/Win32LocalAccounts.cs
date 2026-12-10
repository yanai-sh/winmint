using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

using Microsoft.Win32;

using Windows.Win32;

namespace WinMint.Provisioning;

/// <summary>
/// Deletes a local user + profile (OOBE <c>defaultuser0</c> leftover). SetupComplete/SYSTEM only.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Win32LocalAccounts : ILocalAccounts
{
    private const uint NerrSuccess = 0;
    private const uint NerrUserNotFound = 2221;
    private const string DeferredTaskName = @"WinMint\RemoveOobeTempUser";

    public void TryDeleteLocalUserAndProfile(string username, string? deferUntilUserLogon = null)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        string trimmed = username.Trim();
        if (!IsOobeInProgress())
        {
            string? sid = TryFindProfileSid(trimmed);
            uint result = PInvoke.NetUserDel(null, trimmed);
            if (result is not NerrSuccess and not NerrUserNotFound)
            {
                // ponytail: still attempt profile + deferred; account may appear after OOBE
            }

            if (sid is not null)
            {
                _ = PInvoke.DeleteProfile(sid, null, null);
            }

            TryDeleteProfileDirectory(trimmed);
        }

        EnsureDeferredSystemCleanup(trimmed, deferUntilUserLogon);
    }

    internal static string BuildDeferredCleanupTaskXml(string usernameToDelete, string triggerUsername)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(usernameToDelete);
        ArgumentException.ThrowIfNullOrWhiteSpace(triggerUsername);

        string target = usernameToDelete.Trim();
        if (!target.All(static c => char.IsAsciiLetterOrDigit(c)))
        {
            throw new ArgumentException(
                "Target username must contain only ASCII letters and digits.",
                nameof(usernameToDelete));
        }

        string trigger = triggerUsername.Trim();
        if (string.Equals(trigger, target, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trigger, ProvisioningSession.ForbiddenAutologonUser, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Trigger username must not match the deleted account or defaultuser0.",
                nameof(triggerUsername));
        }

        string arguments =
            $"/c net user {target} /delete "
            + $"& if exist \"%SystemDrive%\\Users\\{target}\" rmdir /s /q \"%SystemDrive%\\Users\\{target}\" "
            + $"& schtasks /Delete /TN \"{DeferredTaskName}\" /F";

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XDocument doc = new(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(
                ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(
                    ns + "Triggers",
                    new XElement(
                        ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "UserId", trigger))),
                new XElement(
                    ns + "Principals",
                    new XElement(
                        ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", "S-1-5-18"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(
                    ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "false"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "true"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT5M"),
                    new XElement(ns + "Priority", "7")),
                new XElement(
                    ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(
                        ns + "Exec",
                        new XElement(ns + "Command", "cmd.exe"),
                        new XElement(ns + "Arguments", arguments)))));

        using StringWriter writer = new(CultureInfo.InvariantCulture);
        doc.Save(writer);
        return writer.ToString();
    }

    private static bool IsOobeInProgress()
    {
        try
        {
            using RegistryKey? setup = Registry.LocalMachine.OpenSubKey(@"SYSTEM\Setup");
            return setup?.GetValue("OOBEInProgress") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryFindProfileSid(string username)
    {
        using RegistryKey? list = Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null)
        {
            return null;
        }

        foreach (string sid in list.GetSubKeyNames())
        {
            using RegistryKey? sub = list.OpenSubKey(sid);
            string? path = sub?.GetValue("ProfileImagePath") as string;
            if (path is null)
            {
                continue;
            }

            string expanded = Environment.ExpandEnvironmentVariables(path).TrimEnd('\\');
            if (expanded.EndsWith('\\' + username, StringComparison.OrdinalIgnoreCase)
                || expanded.EndsWith('/' + username, StringComparison.OrdinalIgnoreCase))
            {
                return sid;
            }
        }

        return null;
    }

    private static void TryDeleteProfileDirectory(string username)
    {
        string root = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
        string dir = Path.Combine(root + Path.DirectorySeparatorChar, "Users", username);
        if (!Directory.Exists(dir))
        {
            return;
        }

        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // ponytail: profile lock / in-use — deferred task retries after logon
        }
    }

    /// <summary>
    /// SetupComplete can run while OOBE is still using defaultuser0. Register a SYSTEM logon task
    /// scoped strictly to the configured non-OOBE user so it cannot fire mid-OOBE.
    /// </summary>
    private static void EnsureDeferredSystemCleanup(string username, string? deferUntilUserLogon)
    {
        if (!WindowsIdentity.GetCurrent().IsSystem)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(deferUntilUserLogon))
        {
            return;
        }

        string trimmedTrigger = deferUntilUserLogon.Trim();
        // Literal OOBE name only from MachineSetup — no shell metacharacters, and never trigger on OOBE user.
        if (!username.All(static c => char.IsAsciiLetterOrDigit(c))
            || string.Equals(trimmedTrigger, username, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmedTrigger, ProvisioningSession.ForbiddenAutologonUser, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string tempXmlPath = Path.Combine(
            Path.GetTempPath(),
            $"winmint-remove-oobe-{Guid.NewGuid():N}.xml");

        try
        {
            string xml = BuildDeferredCleanupTaskXml(username, trimmedTrigger);
            File.WriteAllText(tempXmlPath, xml, Encoding.Unicode);

            string schtasks = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "schtasks.exe");
            _ = Process.Run(
                schtasks,
                [
                    "/Create",
                    "/TN",
                    DeferredTaskName,
                    "/XML",
                    tempXmlPath,
                    "/F",
                ],
                silent: true,
                timeout: TimeSpan.FromSeconds(15));
        }
        catch
        {
            // ponytail: immediate delete may still have worked
        }
        finally
        {
            try
            {
                if (File.Exists(tempXmlPath))
                {
                    File.Delete(tempXmlPath);
                }
            }
            catch
            {
                // ponytail: best-effort temp XML cleanup
            }
        }
    }
}
