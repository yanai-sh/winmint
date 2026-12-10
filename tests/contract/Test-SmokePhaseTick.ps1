#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'tools/vm/SmokeStatus.ps1')
. (Join-Path $repo 'tools/host/Write-WinMintHostProgress.ps1')

$smoke = @(
    Read-RepoText -RelativePath 'tools/vm/Invoke-Smoke.ps1' -RepoRoot $repo
    Read-RepoText -RelativePath 'tools/vm/SmokeVmLifecycle.ps1' -RepoRoot $repo
    Read-RepoText -RelativePath 'tools/vm/SmokeGuestProbe.ps1' -RepoRoot $repo
) -join "`n"
if ($smoke -notmatch 'tools[/\\]vm[/\\]SmokeStatus\.ps1') { throw 'Invoke-Smoke must dot-source SmokeStatus.ps1' }
if ($smoke -notmatch 'Get-WinMintApplyHostFailure') { throw 'Apply wait must use Get-WinMintApplyHostFailure' }
if ($smoke -notmatch 'Format-WinMintServicingLockFailure') { throw 'Apply catch must rewrite servicing already active' }
if ($smoke -notmatch 'Resolve-SmokePhase -HostStage failed') { throw 'Apply/wait failures must write phase=failed' }
if ($smoke -match 'Get-Content[^\n]*smoke-status\.json') { throw 'must not read smoke-status.json as control plane' }
$liveFn = [regex]::Match($smoke, '(?ms)function Test-ScratchWorkDirLiveHeavy \{.*?^\}').Value
if ([string]::IsNullOrWhiteSpace($liveFn)) { throw 'Test-ScratchWorkDirLiveHeavy missing' }
if ($liveFn -match 'smoke-status|waiterPid|Get-Content') { throw 'scratch liveness must not read smoke-status.json' }
if ($smoke -notmatch 'Get-SmokeWaitTick') { throw 'Invoke-Smoke wait loop must call Get-SmokeWaitTick' }

$statusFacade = Read-RepoText -RelativePath 'tools/vm/SmokeStatus.ps1' -RepoRoot $repo
if ($statusFacade -notmatch 'SmokeConverge\.ps1') { throw 'SmokeStatus facade must load SmokeConverge.ps1' }
if ($statusFacade -notmatch 'SmokeWatchStatus\.ps1') { throw 'SmokeStatus facade must load SmokeWatchStatus.ps1' }
$convergeSrc = Read-RepoText -RelativePath 'tools/vm/SmokeConverge.ps1' -RepoRoot $repo
$watchSrc = Read-RepoText -RelativePath 'tools/vm/SmokeWatchStatus.ps1' -RepoRoot $repo
$statusSrc = $convergeSrc + "`n" + $watchSrc
if ($convergeSrc -notmatch 'EMPTY_VHD:') { throw 'empty-VHD throw prefix missing (operator copy)' }
if ($smoke -notmatch '\[Diagnostics\.Stopwatch\]') { throw 'stall/wall/empty-vhd must use Stopwatch, not UtcNow deadlines' }
if ($convergeSrc -notmatch 'function Get-SmokeStallFailVerdict') {
    throw 'SmokeConverge must define Get-SmokeStallFailVerdict'
}
if ($smoke -notmatch 'HandoffIncomplete') {
    throw 'Invoke-Smoke must pass HandoffIncomplete into Get-SmokeWaitTick'
}
if ($smoke -notmatch 'ProbeTransportError') {
    throw 'Invoke-Smoke must pass ProbeTransportError into Get-SmokeWaitTick'
}
if ($smoke -match 'process-exited-early' -or $smoke -match 'Find-SmokePids') {
    throw 'Invoke-Smoke must not infer harness death from process lists'
}
if ($smoke -notmatch 'priorProjections' -or $smoke -notmatch "'evidence\.json'" -or $smoke -notmatch "'stages\.json'" -or $smoke -notmatch "'expected-evidence\.json'") {
    throw 'Invoke-Smoke must clear prior-run Apply projections (apply-status/failure/evidence/stages/expected) before Apply'
}
if ($smoke -notmatch "'apply-events\.jsonl'") {
    throw 'Invoke-Smoke must clear apply-events.jsonl with prior-run Apply projections'
}
if ($smoke -notmatch 'if \(\$SkipApply\) \{ Resolve-WinMintOutputIso') {
    throw 'Full runs must not resolve the Output ISO before Apply (stale winmint_*.iso would fail-close a fresh Apply)'
}
if ($smoke -notmatch 'Save-SmokeVmScreenshot') {
    throw 'Invoke-Smoke must capture a VM console screenshot on failure/half-stall'
}
if ($smoke -notmatch 'Get-SmokeSuspendVmDecision') {
    throw 'Invoke-Smoke must Suspend-VM on stall/wall/reboot-loop via Get-SmokeSuspendVmDecision'
}
if ($smoke -notmatch 'Stop-SmokeVmGuest') {
    throw 'Invoke-Smoke must ACPI-stop leftover/assert-fail VMs (TurnOff is DirtyShutdown)'
}
if ($smoke -notmatch "failVmAction -eq 'shutdown'") {
    throw 'assert/guest fail must ACPI-stop when Get-SmokeSuspendVmDecision returns shutdown'
}
if ($smoke -notmatch 'PrimaryOperationalStatus') {
    throw 'Heartbeat must use PrimaryOperationalStatus, not a localized OK string'
}
if ($smoke -notmatch 'LastProbeError') {
    throw 'Invoke-Smoke must surface the last PS Direct probe error'
}
if ($smoke -notmatch 'ProfilePath') {
    throw 'Invoke-Smoke must take -ProfilePath (not the automatic $PROFILE)'
}
if ($smoke -notmatch 'Invoke-WinMintSmokeApplyMaintainer') {
    throw 'Invoke-Smoke must Apply via Invoke-WinMintSmokeApplyMaintainer (job-wrapped just apply-smoke-maintainer)'
}
if ($smoke -notmatch 'WinMintSmokeApplyJob') {
    throw 'Invoke-Smoke must dot-source WinMintSmokeApplyJob for Apply lifetime'
}
if ($smoke -match 'apply-maintainer \$Iso \$Work \$applyProfilePath true') {
    throw 'Invoke-Smoke must not use opaque apply-maintainer ... true for Smoke Apply'
}
if ($smoke -notmatch '(?s)LastProbeError = \[string\]\$_\.Exception\.Message\s+\$script:LastSupervisorRunning = \$false') {
    throw 'probe-fail must not keep Supervisor-alive'
}

$justfile = Read-RepoText -RelativePath 'Justfile' -RepoRoot $repo
if ($justfile -notmatch 'NonInteractive') {
    throw 'just smoke / smoke-assert must pass -NonInteractive'
}
if ($justfile -notmatch 'STALL=') {
    throw 'just smoke must expose STALL'
}
if ($justfile -notmatch 'MONITOR="0" STALL="45"') {
    throw 'just smoke must default MONITOR=0 (PowerShell treats empty string as truthy in recipe bodies)'
}
if ($justfile -match '(?ms)^smoke-maintainer[^\n]*:\s*\r?\n\s+just smoke ') {
    throw 'smoke-maintainer must not nest `just smoke` (Windows positional forwarding breaks WALL/MONITOR)'
}
if ($justfile -notmatch 'Invoke-SmokeRecipe\.ps1') {
    throw 'just smoke recipes must call tools/vm/Invoke-SmokeRecipe.ps1'
}
if ($justfile -notmatch '(?m)^apply-smoke-maintainer ') {
    throw 'Justfile must define apply-smoke-maintainer (Smoke Apply intent)'
}
if ($justfile -notmatch '--smoke-plumbing') {
    throw 'apply-smoke-maintainer must pass --smoke-plumbing'
}
$recipe = Read-RepoText -RelativePath 'tools\vm\Invoke-SmokeRecipe.ps1' -RepoRoot $repo
if ($recipe -notmatch 'Invoke-Smoke\.ps1') { throw 'Invoke-SmokeRecipe must delegate to Invoke-Smoke.ps1' }
if ($recipe -notmatch 'Maintainer') { throw 'Invoke-SmokeRecipe must support -Maintainer' }

function Invoke-Tick {
    param([hashtable] $Over = @{})
    $s = @{
        VmState                  = 'Running'
        LastVmState              = 'Running'
        Cpu                      = 0
        VhdFileSizeBytes         = 2GB
        VhdHasImage              = $true
        HeartbeatOk              = $false
        GuestUpSticky            = $false
        ConsecutiveHeartbeatOk   = 0
        DiskBootPreferred        = $false
        DvdEjected               = $false
        SmokeRunIdStamped        = $false
        LastFingerprint          = ''
        Fingerprint              = ''
        SupervisorRunning        = $false
        SetupRebootCount         = 0
        MaxSetupReboots          = 8
        StallElapsedMinutes      = 0
        StallMinutes             = 45
        EmptyVhdRunningSeconds   = 0
        EmptyVhdFailAfterSeconds = 480
        NudgeElapsedMinutes      = 0
        HalfStallShot            = $false
    }
    foreach ($k in $Over.Keys) { $s[$k] = $Over[$k] }
    Get-SmokeWaitTick -Snap ([pscustomobject]$s)
}

if ((Resolve-SmokePhase -HostStage apply) -cne 'apply') { throw 'apply stage' }
if ((Resolve-SmokePhase -HostStage assert) -cne 'assert') { throw 'assert stage' }
if ((Resolve-SmokePhase -HostStage green) -cne 'green') { throw 'green stage' }
if ((Resolve-SmokePhase -HostStage failed) -cne 'failed') { throw 'failed stage' }
if ((Resolve-SmokePhase -HostStage wait -VmState Stopping) -cne 'setup-reboot') { throw 'setup reboot' }
if ((Resolve-SmokePhase -HostStage wait -VmState Running -VhdFileSizeBytes 100MB) -cne 'vm-boot') { throw 'empty VHD' }
if ((Resolve-SmokePhase -HostStage wait -VmState Running -VhdFileSizeBytes 1GB) -cne 'winpe-apply') { throw 'VHD has image' }
if ((Resolve-SmokePhase -HostStage wait -VmState Running -VhdFileSizeBytes 1GB -HeartbeatOk) -cne 'guest-up') { throw 'heartbeat wins VHD' }

$t = Invoke-Tick @{ HeartbeatOk = $true; ConsecutiveHeartbeatOk = 0 }
if ($t.Phase -cne 'guest-up') { throw 'first HB still guest-up' }
if ([bool]$t.GuestUpSticky) { throw 'sticky arms at 2' }
$t = Invoke-Tick @{ HeartbeatOk = $true; ConsecutiveHeartbeatOk = 1 }
if (-not [bool]$t.GuestUpSticky) { throw 'sticky armed' }
$t = Invoke-Tick @{ HeartbeatOk = $false; GuestUpSticky = $true; ConsecutiveHeartbeatOk = 2 }
if ($t.Phase -cne 'guest-up') { throw 'sticky survives HB blip' }
$t = Invoke-Tick @{ VmState = 'Off'; HeartbeatOk = $false; GuestUpSticky = $true; ConsecutiveHeartbeatOk = 2 }
if ($t.Phase -cne 'setup-reboot') { throw 'Off clears sticky path' }
if ([bool]$t.GuestUpSticky) { throw 'Off clears sticky flag' }

$t = Invoke-Tick @{ SmokeRunIdStamped = $true; HeartbeatOk = $true }
if ([bool]$t.TryStamp) { throw 'already stamped' }
$t = Invoke-Tick @{ SmokeRunIdStamped = $false; HeartbeatOk = $false }
if ([bool]$t.TryStamp) { throw 'no heartbeat yet' }
$t = Invoke-Tick @{ SmokeRunIdStamped = $false; HeartbeatOk = $true }
if (-not [bool]$t.TryStamp) { throw 'first contact' }

# Guest PSD is Windows PowerShell 5.1 — stamp must not use Set-Content -Encoding + -NoNewline.
if ($statusSrc -notmatch 'function Write-SmokeRunIdFile') { throw 'SmokeStatus must define Write-SmokeRunIdFile' }
if ($statusSrc -notmatch 'WriteAllText') { throw 'Write-SmokeRunIdFile must use WriteAllText' }
if ($smoke -match 'Set-Content[^\n]*smoke-run\.id') {
    throw 'Invoke-Smoke must not Set-Content smoke-run.id (5.1 -Encoding/-NoNewline clash)'
}
$stampDir = New-ContractTempDir -Prefix 'winmint-smoke-run-id'
$stampPath = Join-Path $stampDir 'smoke-run.id'
try {
    Write-SmokeRunIdFile -Path $stampPath -RunId "  abc123`n"
    $raw = [System.IO.File]::ReadAllBytes($stampPath)
    if ([Text.Encoding]::UTF8.GetString($raw) -cne 'abc123') { throw 'Write-SmokeRunIdFile must trim and write exact id bytes' }
    if ($raw.Length -ge 3 -and $raw[0] -eq 0xEF -and $raw[1] -eq 0xBB -and $raw[2] -eq 0xBF) {
        throw 'Write-SmokeRunIdFile must write UTF-8 without BOM'
    }
}
finally {
    Remove-Item -LiteralPath $stampDir -Recurse -Force -ErrorAction SilentlyContinue
}
if ($smoke -notmatch 'Write-SmokeRunIdFile') { throw 'Invoke-Smoke must call Write-SmokeRunIdFile for PSD stamp' }
if ($smoke -notmatch 'guest-up: stall only on Supervisor/evidence') {
    throw 'Invoke-Smoke must announce sticky guest-up stall policy once'
}
# New-PSSession -VMName cannot take -SessionOption (own parameter set) — #120 stall root cause.
if ($smoke -match 'New-PSSessionOption') {
    throw 'Invoke-Smoke must not build New-PSSessionOption for VMName PSD (parameter-set clash)'
}

$t = Invoke-Tick @{ VmState = 'Starting'; Cpu = 0 }
if (-not [bool]$t.ExtendStall) { throw 'reboot churn extends' }
$t = Invoke-Tick @{ Cpu = 40; GuestUpSticky = $false }
if (-not [bool]$t.ExtendStall) { throw 'pre-guest-up CPU extends' }
$t = Invoke-Tick @{ Cpu = 90; GuestUpSticky = $true; SupervisorRunning = $false; Fingerprint = '1:Reboot'; LastFingerprint = '1:Reboot' }
if ([bool]$t.ExtendStall) { throw 'CEH spinner after guest-up does not extend' }
$t = Invoke-Tick @{ Cpu = 0; GuestUpSticky = $true; Fingerprint = '2:Complete'; LastFingerprint = '1:Reboot' }
if (-not [bool]$t.ExtendStall) { throw 'new evidence extends after guest-up' }
$t = Invoke-Tick @{ GuestUpSticky = $true; SupervisorRunning = $true }
if (-not [bool]$t.ExtendStall) { throw 'Supervisor alive extends after guest-up' }

$t = Invoke-Tick @{ LastVmState = 'Running'; VmState = 'Stopping'; VhdHasImage = $true }
if ([int]$t.SetupRebootCount -ne 1) { throw 'image + Stopping counts' }
$t = Invoke-Tick @{ LastVmState = 'Running'; VmState = 'Stopping'; VhdHasImage = $false; VhdFileSizeBytes = 100MB }
if ([int]$t.SetupRebootCount -ne 0) { throw 'empty VHD is WinPE churn' }
$t = Invoke-Tick @{ LastVmState = 'Off'; VmState = 'Running'; VhdHasImage = $true }
if ([int]$t.SetupRebootCount -ne 0) { throw 'Off->Running is start, not leave-Running' }
$t = Invoke-Tick @{ SetupRebootCount = 8 }
if ($t.FailReason) { throw 'at cap continues' }
$t = Invoke-Tick @{ SetupRebootCount = 9 }
if ($t.FailReason -cne 'REBOOT_LOOP') { throw 'past cap is a loop' }

$t = Invoke-Tick @{ LastVmState = 'Off'; VmState = 'Running'; DiskBootPreferred = $false; VhdHasImage = $false; VhdFileSizeBytes = 100MB }
if (-not [bool]$t.RearmNudge) { throw 'Off->Running re-arms while DVD first' }
$t = Invoke-Tick @{ LastVmState = 'Off'; VmState = 'Running'; DiskBootPreferred = $true }
if ([bool]$t.RearmNudge) { throw 'HDD-first does not re-arm' }

$t = Invoke-Tick @{ GuestUpSticky = $true; StallElapsedMinutes = 45; StallMinutes = 45; Cpu = 90 }
if ($t.FailReason -cne 'STALL') { throw 'idle guest-up with no handoff/probe signals must STALL_SUSPECT' }
if ($t.FailMessage -notmatch '^STALL_SUSPECT:') { throw 'stall FailMessage prefix' }
$t = Invoke-Tick @{ GuestUpSticky = $true; StallElapsedMinutes = 45; StallMinutes = 45; HandoffIncomplete = $true }
if ($t.FailReason -cne 'HANDOFF') { throw 'Complete wait-handoff must HANDOFF_STUCK' }
if ($t.FailMessage -notmatch '^HANDOFF_STUCK:') { throw 'handoff FailMessage prefix' }
$t = Invoke-Tick @{ GuestUpSticky = $true; StallElapsedMinutes = 45; StallMinutes = 45; ProbeTransportError = $true }
if ($t.FailReason) { throw 'probe transport error extends stall (grace), no fail this tick' }
if (-not [bool]$t.ExtendStall) { throw 'PSD flake must extend stall after guest-up' }
$t = Invoke-Tick @{ GuestUpSticky = $true; StallElapsedMinutes = 45; StallMinutes = 45; ProbeTransportError = $true; SupervisorRunning = $false; Fingerprint = '1:Complete'; LastFingerprint = '1:Complete' }
if ($t.FailReason) { throw 'probe grace still applies when fingerprint unchanged' }
if ((Get-SmokeStallFailVerdict -GuestUpSticky:$true -ProbeTransportError:$true) -cne 'psd-flake') {
    throw 'Get-SmokeStallFailVerdict psd-flake when stall fail tick has probe error'
}
$t = Invoke-Tick @{ GuestUpSticky = $true; StallElapsedMinutes = 45; StallMinutes = 45; SupervisorRunning = $true }
if ($t.FailReason) { throw 'Supervisor alive must extend stall, not fail' }
if ((Get-SmokeStallFailVerdict -GuestUpSticky:$true -HandoffIncomplete:$true -ProbeTransportError:$true) -cne 'handoff-stuck') {
    throw 'Get-SmokeStallFailVerdict handoff precedence'
}
if ((Get-SmokeStallFailVerdict -GuestUpSticky:$true -HandoffIncomplete:$false -ProbeTransportError:$true) -cne 'psd-flake') {
    throw 'Get-SmokeStallFailVerdict psd-flake'
}
if ((Get-SmokeStallExtendDecision -GuestUpSticky:$true -GuestProgress:$false -Cpu 99) -cne 'hold') {
    throw 'Get-SmokeStallExtendDecision ignores CXH CPU after guest-up'
}
if ((Get-SmokeStallExtendDecision -GuestUpSticky:$true -ProbeTransportError:$true -GuestProgress:$false -Cpu 99) -cne 'extend') {
    throw 'Get-SmokeStallExtendDecision PSD grace'
}
if ((Get-SmokeSuspendVmDecision -FailureMessage 'PSD_FLAKE: transport') -cne 'suspend') { throw 'psd-flake suspends' }
if ((Get-SmokeSuspendVmDecision -FailureMessage 'HANDOFF_STUCK: shell') -cne 'suspend') { throw 'handoff stuck suspends' }

$t = Invoke-Tick @{ VhdFileSizeBytes = 36MB; VhdHasImage = $false; EmptyVhdRunningSeconds = 60 }
if ($t.FailReason) { throw 'empty VHD under budget' }
$t = Invoke-Tick @{ VhdFileSizeBytes = 36MB; VhdHasImage = $false; EmptyVhdRunningSeconds = 480 }
if ($t.FailReason -cne 'EMPTY_VHD') { throw 'empty VHD after Running budget' }
if ($t.FailMessage -notmatch '^EMPTY_VHD:') { throw 'empty-VHD FailMessage prefix' }

$t = Invoke-Tick @{ VmState = 'Paused' }
if ($t.FailReason -cne 'UNEXPECTED') { throw 'unexpected VM state' }

if ((Get-SmokeSuspendVmDecision -FailureMessage 'STALL_SUSPECT: no guest progress') -cne 'suspend') { throw 'stall suspends' }
if ((Get-SmokeSuspendVmDecision -FailureMessage 'Wall clock elapsed without guest evidence') -cne 'suspend') { throw 'wall suspends' }
if ((Get-SmokeSuspendVmDecision -FailureMessage 'REBOOT_LOOP: 9 setup reboots') -cne 'suspend') { throw 'reboot-loop suspends' }
if ((Get-SmokeSuspendVmDecision -FailureMessage 'EMPTY_VHD: disk never grew') -cne 'suspend') { throw 'empty-vhd suspends' }
if ((Get-SmokeSuspendVmDecision -FailureMessage 'Apply failed: 1') -cne 'skip') { throw 'Apply failure does not suspend' }
if ((Get-SmokeSuspendVmDecision -FailureMessage "Smoke acceptance requires outcome Complete, got 'Failed' (Failed/Reboot is not green)") -cne 'shutdown') {
    throw 'assert fail must ACPI-shutdown (leftover Running + TurnOff is DirtyShutdown / why-did-my-PC-restart)'
}

$liveDir = Join-Path ([IO.Path]::GetTempPath()) ('winmint-scratch-live-' + [guid]::NewGuid().ToString('N'))
$liveLeaf = Split-Path -Leaf $liveDir
if (-not (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'WinMint.Cli.exe' -CommandLine "WinMint.Cli.exe build --work $liveDir")) {
    throw 'scratch liveness: WinMint.Cli command line with the workdir is live'
}
if (-not (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'pwsh.exe' -CommandLine "pwsh -File Invoke-ServicingPlan.ps1 .scratch\$liveLeaf")) {
    throw 'scratch liveness: Invoke-ServicingPlan with .scratch\leaf is live'
}
if (-not (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'pwsh.exe' -CommandLine "pwsh -File Invoke-ServicingPlan.ps1 .scratch/$liveLeaf")) {
    throw 'scratch liveness: Invoke-ServicingPlan with .scratch/leaf is live'
}
if (-not (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'dism.exe' -CommandLine "dism.exe /Image:$liveDir\mount")) {
    throw 'scratch liveness: dism command line with the workdir is live'
}
if (-not (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'WinMint.Cli.exe' -CommandLine "WinMint.Cli.exe build --work $liveDir".ToUpperInvariant())) {
    throw 'scratch liveness: workdir match is case-insensitive'
}
if (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'notepad.exe' -CommandLine "notepad $liveDir") {
    throw 'scratch liveness: unrelated process name is not live'
}
if (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'pwsh.exe' -CommandLine "pwsh -File something-else.ps1 $liveDir") {
    throw 'scratch liveness: pwsh without WinMint.Cli, Invoke-ServicingPlan, or dism is not live'
}
if (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'dism.exe' -CommandLine 'dism.exe /Image:C:\other\work') {
    throw 'scratch liveness: dism against another directory is not live'
}
if (Test-SmokeScratchWorkDirCommandLine -Dir $liveDir -ProcessName 'pwsh.exe' -CommandLine '') {
    throw 'scratch liveness: empty command line is not live'
}

$pixels = [byte[]]::new(8)
$bmp = ConvertTo-WinMintBmp565 -PixelData $pixels -Width 2 -Height 2
if ($bmp.Length -ne (14 + 40 + 12 + 8)) { throw "BMP size $($bmp.Length)" }
if ($bmp[0] -ne 0x42 -or $bmp[1] -ne 0x4D) { throw 'BMP magic' }
$fileSize = [BitConverter]::ToInt32($bmp, 2)
if ($fileSize -ne $bmp.Length) { throw "BMP file size $fileSize" }
$height = [BitConverter]::ToInt32($bmp, 22)
if ($height -ne -2) { throw "BMP height $height (want top-down -2)" }

Start-SmokeMonitor -VmName 'winmint-smoke' -ConnectExe 'C:\no-such-vmconnect.exe'
$script:launched = $null
Start-SmokeMonitor -VmName 'winmint-smoke' -ConnectExe $PSCommandPath -Launcher {
    param($Exe, $VmName)
    $script:launched = @{ Exe = $Exe; VmName = $VmName }
}
if ($null -eq $script:launched) { throw 'Launcher not called for existing ConnectExe' }
if ($script:launched.VmName -cne 'winmint-smoke') { throw 'vmconnect vm name' }
Start-SmokeMonitor -VmName 'x' -ConnectExe $PSCommandPath -Launcher { throw 'boom' }

Write-Output 'Test-SmokePhaseTick ok'
exit 0
