using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Xml.Linq;

using Microsoft.Win32;

using Windows.Win32;
using Windows.Win32.Globalization;

using WinMint.Contracts;

namespace WinMint.Provisioning;

/// <summary>
/// Restores visible region via Win32 NLS / Geo / time zone + location-services consent registry.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Win32RegionSnapshot : IRegionSnapshot
{
    private const string LocationConsentSubKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";

    public void Apply(DmaSettleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.Locale)
            || target.GeoId is null
            || string.IsNullOrWhiteSpace(target.TimeZoneId)
            || target.LocationServicesEnabled is null)
        {
            throw new ArgumentException(
                "DMA settle Apply requires locale, geoId, timeZoneId, and locationServicesEnabled.",
                nameof(target));
        }

        SetUserLocaleName(target.Locale);

        if (!PInvoke.SetUserGeoID(target.GeoId.Value))
        {
            throw new InvalidOperationException(
                $"SetUserGeoID({target.GeoId.Value}) failed: {Marshal.GetLastPInvokeError()}");
        }

        if (!TrySetTimeZone(target.TimeZoneId))
        {
            throw new InvalidOperationException($"Set time zone '{target.TimeZoneId}' failed.");
        }

        // Soft field: Shell is medium-IL; HKLM ConsentStore may deny. MachineSetup stamps as SYSTEM.
        TrySetLocationServices(target.LocationServicesEnabled.Value);
    }

    /// <summary>SYSTEM MachineSetup / elevated stamp for location consent. Soft — never throws to callers.</summary>
    public static bool TrySetLocationServices(bool enabled)
    {
        try
        {
            SetLocationServices(enabled);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }

    public RegionState Read()
    {
        string? locale = GetUserDefaultLocaleName();
        int geoId = PInvoke.GetUserGeoID(SYSGEOCLASS.GEOCLASS_NATION);
        string? tz = TimeZoneInfo.Local.Id;
        bool? location = ReadLocationServices();
        return new RegionState(locale, geoId, tz, location);
    }

    /// <summary>
    /// Uses the inbox regional settings importer for the current user only.
    /// System and default-user settings are not copied.
    /// </summary>
    public static void SetUserLocaleName(string localeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localeName);
        CultureInfo culture = CultureInfo.GetCultureInfo(localeName);
        string control = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "control.exe");
        if (!File.Exists(control))
        {
            throw new InvalidOperationException($"Windows regional settings tool missing: {control}");
        }

        string settingsPath = Path.GetTempFileName();
        try
        {
            // Microsoft KB2764405: Current user, with no system/default-user copy flags.
            XNamespace gs = "urn:longhornGlobalizationUnattend";
            XElement settings = new(gs + "GlobalizationServices",
                new XAttribute(XNamespace.Xmlns + "gs", gs.NamespaceName),
                new XElement(gs + "UserList",
                    new XElement(gs + "User", new XAttribute("UserID", "Current"))),
                new XElement(gs + "UserLocale",
                    new XElement(gs + "Locale",
                        new XAttribute("Name", culture.Name),
                        new XAttribute("SetAsCurrent", true),
                        new XAttribute("ResetAllSettings", false))));
            File.WriteAllText(settingsPath, settings.ToString(SaveOptions.DisableFormatting));

            // Sync Apply contract: bounded process wait; cancellation is checked between settle probes.
            ProcessExitStatus status = Process.Run(
                new ProcessStartInfo(control)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    Arguments = $"intl.cpl,,/f:\"{settingsPath}\"",
                },
                timeout: TimeSpan.FromSeconds(60));
            if (status.Canceled)
            {
                throw new InvalidOperationException($"Apply user locale '{culture.Name}' timed out.");
            }

            // control.exe can exit 1 after a successful import; native NLS readback is authoritative.
            string? read = GetUserDefaultLocaleName();
            if (!string.Equals(read, culture.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"User locale apply verify failed after importer exit {status.ExitCode}: expected '{culture.Name}', GetUserDefaultLocaleName returned '{read}'.");
            }
        }
        finally
        {
            try { File.Delete(settingsPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Temporary XML contains only the requested locale; cleanup must not mask the apply result.
            }
        }
    }

    private static string? GetUserDefaultLocaleName()
    {
        Span<char> buffer = stackalloc char[85];
        int written = PInvoke.GetUserDefaultLocaleName(buffer);
        if (written <= 0)
        {
            return null;
        }

        return buffer[..(written - 1)].ToString(); // drop trailing null
    }

    private static void SetLocationServices(bool enabled)
    {
        using RegistryKey key = Registry.LocalMachine.CreateSubKey(LocationConsentSubKey, writable: true)
            ?? throw new InvalidOperationException($"Cannot open HKLM\\{LocationConsentSubKey}.");
        // ValueAllow=0x1, ValueDeny=0x0 — same tokens Settings uses for system location.
        key.SetValue("Value", enabled ? "Allow" : "Deny", RegistryValueKind.String);
    }

    private static bool? ReadLocationServices()
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(LocationConsentSubKey, writable: false);
        if (key?.GetValue("Value") is not string raw)
        {
            return null;
        }

        return raw.Equals("Allow", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TrySetTimeZone(string timeZoneId)
    {
        // ponytail: TZUtil is the supported user-mode setter; P/Invoke DYNAMIC_TIME_ZONE is larger.
        // Sync Process.Run: same bounded Apply contract as SetUserLocaleName.
        string tzutil = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "tzutil.exe");
        if (!File.Exists(tzutil))
        {
            return false;
        }

        ProcessExitStatus status = Process.Run(
            tzutil,
            ["/s", timeZoneId],
            silent: true,
            timeout: TimeSpan.FromSeconds(30));

        if (status.Canceled || status.ExitCode != 0)
        {
            return false;
        }

        // BCL caches TimeZoneInfo.Local — flush so the next Read() sees the new zone.
        TimeZoneInfo.ClearCachedData();
        return true;
    }
}
