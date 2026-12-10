using System.Security;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

internal static class UnattendXmlBuilder
{
    /// <summary>OOBE-phase unattend (specialize + oobeSystem) for WinPE apply — no windowsPE disk/ImageInstall.</summary>
    internal static string BuildOobeUnattendXml(Profile profile)
    {
        // Official Unattend: show Network when false/omit; hide when true (Smoke headless). See BUILDPLAN.
        string hideWireless = profile.Account.RequireWifiDuringOobe ? "false" : "true";
        string specialize = BuildSpecializeXml(profile);
        // OOBE answers always emit; DMA enabled only chooses Ireland vs dma.settle locales.
        string oobeLocale = XmlEscape(profile.Dma.Enabled ? BuildPlan.IrelandSetupLocale : profile.Dma.Settle.Locale ?? "");
        string oobeIntl = BuildInternationalCoreXml(oobeLocale);
        string timeZone = XmlEscape(profile.Dma.Settle.TimeZoneId ?? "");
        string timeZoneXml = string.IsNullOrEmpty(timeZone) ? "" : $"<TimeZone>{timeZone}</TimeZone>";
        string accountBlocks = BuildOobeAccountBlocksXml(profile);

        return $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              {{specialize}}
              <settings pass="oobeSystem">
                {{oobeIntl}}
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="arm64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                  {{timeZoneXml}}
                  <OOBE>
                    <HideEULAPage>true</HideEULAPage>
                    <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>
                    <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
                    <HideWirelessSetupInOOBE>{{hideWireless}}</HideWirelessSetupInOOBE>
                    <ProtectYourPC>3</ProtectYourPC>
                  </OOBE>
                  {{accountBlocks}}
                </component>
              </settings>
            </unattend>
            """;
    }

    /// <summary>Bake-in LocalAccounts + AutoLogon (ADR-017 — credentials required at build).</summary>
    private static string BuildOobeAccountBlocksXml(Profile profile)
    {
        string user = XmlEscape(profile.Account.Username);
        string pass = XmlEscape(profile.Account.Password ?? "");
        return $$"""
                  <UserAccounts>
                    <LocalAccounts>
                      <LocalAccount wcm:action="add">
                        <Name>{{user}}</Name>
                        <Group>Administrators</Group>
                        <Password>
                          <Value>{{pass}}</Value>
                          <PlainText>true</PlainText>
                        </Password>
                      </LocalAccount>
                    </LocalAccounts>
                  </UserAccounts>
                  <AutoLogon>
                    <Enabled>true</Enabled>
                    <Username>{{user}}</Username>
                    <Password>
                      <Value>{{pass}}</Value>
                      <PlainText>true</PlainText>
                    </Password>
                    <LogonCount>5</LogonCount>
                  </AutoLogon>
            """;
    }

    private static string BuildInternationalCoreXml(string locale) =>
        $$"""
                <component name="Microsoft-Windows-International-Core" processorArchitecture="arm64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                  <InputLocale>{{locale}}</InputLocale>
                  <SystemLocale>{{locale}}</SystemLocale>
                  <UILanguage>{{BuildPlan.SourceUiLanguage}}</UILanguage>
                  <UILanguageFallback>{{BuildPlan.SourceUiLanguage}}</UILanguageFallback>
                  <UserLocale>{{locale}}</UserLocale>
                </component>
                """;

    private static string BuildSpecializeXml(Profile profile) =>
        profile.Dma.Enabled
            ? $$"""
              <settings pass="specialize">
                <component name="Microsoft-Windows-Deployment" processorArchitecture="arm64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                  <RunSynchronous>
                    <RunSynchronousCommand wcm:action="add">
                      <Order>1</Order>
                      <Description>WinMint DMA DeviceRegion latch (Ireland {{BuildPlan.IrelandSetupGeoId}})</Description>
                      <Path>reg add "HKLM\{{DmaInterop.DeviceRegionSubKey}}" /v DeviceRegion /t REG_DWORD /d {{BuildPlan.IrelandSetupGeoId}} /f</Path>
                    </RunSynchronousCommand>
                    <RunSynchronousCommand wcm:action="add">
                      <Order>2</Order>
                      <Description>WinMint DMA .DEFAULT Geo Nation (Ireland {{BuildPlan.IrelandSetupGeoId}})</Description>
                      <Path>reg add "HKU\{{DmaInterop.DefaultUserGeoSubKey}}" /v Nation /t REG_SZ /d {{BuildPlan.IrelandSetupGeoId}} /f</Path>
                    </RunSynchronousCommand>
                    <RunSynchronousCommand wcm:action="add">
                      <Order>3</Order>
                      <Description>WinMint DMA .DEFAULT Geo Name ({{BuildPlan.IrelandSetupGeoName}})</Description>
                      <Path>reg add "HKU\{{DmaInterop.DefaultUserGeoSubKey}}" /v Name /t REG_SZ /d {{BuildPlan.IrelandSetupGeoName}} /f</Path>
                    </RunSynchronousCommand>
                  </RunSynchronous>
                </component>
              </settings>
              """
            : string.Empty;

    private static string XmlEscape(string value) =>
        SecurityElement.Escape(value) ?? string.Empty;
}
