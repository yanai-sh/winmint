# Can ordinary Windows Setup preserve the Ireland DMA region?

Open a trusted WinMint checkout in local Codex on the **x64 PC**. Use a read-only
parent session. Paste this request to start.

> Use the dma_x64 subagent to check this host and guide one manual test. I will
> operate the disposable VM and send the observations here. Relay the checklist
> and use the same agent to assess my record. Do not start a VM or change files.

If the client cannot select custom agents, ask it to follow this guide directly.
No WinMint build, Surface, test binaries or results from previous runs are needed.

## Preflight on the host

Allow ten minutes within the total budget. In Windows PowerShell, check the host
without elevation. Processor architecture 9 means x64. A running hypervisor alone
does not establish that the VM can boot.

```powershell
Get-CimInstance Win32_Processor | Select-Object Architecture, NumberOfLogicalProcessors, VirtualizationFirmwareEnabled
Get-CimInstance Win32_OperatingSystem | Select-Object Caption, OSArchitecture, FreePhysicalMemory
Get-CimInstance Win32_ComputerSystem | Select-Object HypervisorPresent
```

Confirm with the operator that hardware acceleration is available, a hypervisor
is already installed, and a new disposable Windows 11 VM is authorized. Check for
an [official x64 ISO](https://www.microsoft.com/en-us/software-download/windows11)
in English (United States), Windows 11 Home licensing, internet access and an
account suitable for a clean setup. Agree on the ordered languages, keyboard
layouts and active default before boot. Record them as the target.

Use the VM console from boot. For [VirtualBox 7.2](https://docs.oracle.com/en/virtualization/virtualbox/7.2/user/EN-VBOX-7-2-USER.pdf#page=42),
clear **Install OS Using Unattended Installation**. Suggested settings are 4 vCPUs,
8 GiB RAM, a new 80 GiB virtual disk, UEFI, Secure Boot, virtual TPM 2.0 and NAT.
Check [Windows 11 VM requirements](https://learn.microsoft.com/en-us/windows/whats-new/windows-11-requirements)
and leave capacity for the host. Attach only the stock ISO and the new virtual
disk. No host disks, shared folders, old guests, restored checkpoints or USB.

Report **Blocked** if the setup is unavailable or unconfirmed, including on an
ARM64 host. Stop before boot. Otherwise return **Ready** and the checklist.
Do not change host features, firmware, edition or security settings to proceed.

## One attempt, operated by the maintainer

Allow 60 active minutes total, 20 attended, one guest and one planned desktop
restart. Count automatic Setup restarts separately. Use a host stopwatch.
After ten minutes without a new milestone, reassess and stop if still stalled.
Stop on an unexpected prompt requiring intervention, an OOBE error, an unusable
desktop, missing evidence or an exhausted budget. Record the last good stage.
No repair, retry, manual update, policy override, region script or second guest.

1. Boot the blank VM from the ISO. Install Windows 11 Home x64 in US English.
   On the first-run country or region screen deliberately choose **Ireland**.
   Select the intended keyboard. Complete normal online setup as a new PC
   without restoring a backup. If the region screen was skipped, stop.
2. **A — First desktop.** Before changing preferences, collect the observations
   below. A visibly disabled action is a valid observation. Continue to B.
3. **B — Preferences applied.** In Settings → Time & language → Language & region
   set Country or region to **Israel** and Regional format to **English (United States)**.
   Keep the display language US English. Apply the agreed language order and keyboards.
   Set the time zone to Jerusalem. Close and reopen Settings, then observe again.
4. **C — After restart.** Use Start → Power → Restart inside the VM once.
   Sign back into the same user. Repeat the observations before changing anything.
   Preserve the record in the conversation and stop. Leave disposal to the operator.

## Record A, B and C inside the guest

Confirm Start, Explorer and Settings respond. Run `winver` and record the
edition, version and build. In a **fresh guest Windows PowerShell** window run
these read-only commands at each stage.

```powershell
$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion'
[pscustomobject]@{
    DeviceRegion = Get-ItemPropertyValue -LiteralPath $key -Name DeviceRegion
    VisibleGeoId = (Get-WinHomeLocation).GeoId
    Format       = (Get-Culture).Name
    Display      = (Get-UICulture).Name
    TimeZone     = (Get-TimeZone).Id
    BootTime     = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
} | Format-List
Get-WinUserLanguageList | Select-Object LanguageTag, InputMethodTips
```

Check the active keyboard in the taskbar input selector. In **Settings → Apps →
Installed apps → Microsoft Edge → …**, record the Edge version and whether
**Uninstall** is enabled or greyed out. Check the stable browser entry, excluding
WebView2 and other channels. Leave the menu without clicking Uninstall. A missing
entry, menu or action is unknown. Registry metadata cannot substitute for the UI.

Copy this record back to the same conversation. Share only these facts.

```text
Attempt / hypervisor / guest architecture / Ireland selected during Setup
Target language order / layouts / default keyboard
  | Windows / Edge | boot time | desktop | device / visible GeoID | format / UI | zone | languages / layouts / active keyboard | Uninstall
A |
B |
C |
Observed restart / unexpected interventions / active and attended minutes / stop reason
```

## Decision

- **Inconclusive** takes precedence if the run was interrupted, exceeded budget,
  skipped Ireland selection, used a different edition or architecture, or lacks
  required observations from the same guest and user. A and B must share one
  boot and C must follow the observed restart on a different boot. Note any
  version changes. Do not infer what caused a change.
- **Pass** with complete observations, Ireland device region 68 throughout,
  Israel 117, en-US formatting and display, Israel Standard Time and the intended
  input configuration at B and C, and enabled Uninstall at C. Report A and B
  explicitly. If B was disabled, the action became available after restart.
  Only enabled at both B and C demonstrates persistence across that restart.
- **Fail** with a valid, complete run if any pass condition is unmet,
  including a clearly greyed-out Uninstall at C. Identify the
  mismatch. This result applies to the tested configuration only.

A pass keeps ordinary Setup plus post-install configuration viable for ARM64
validation. A failure leaves the WinMint workaround relevant. Neither outcome
establishes causation, actual Edge removal, full provisioning, unattended Setup,
SL7 readiness or permission to install. Keep [WinMint's original DMA checks](../decisions/ADR-003-dma-interop.md)
separate, including the first-desktop result. No automatic follow-up.
