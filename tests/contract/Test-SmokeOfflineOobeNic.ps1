#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'tools/vm/SmokeStatus.ps1')

$smoke = @(
    Read-RepoText -RelativePath 'tools/vm/Invoke-Smoke.ps1' -RepoRoot $repo
    Read-RepoText -RelativePath 'tools/vm/SmokeVmLifecycle.ps1' -RepoRoot $repo
) -join "`n"
$convergeSrc = Read-RepoText -RelativePath 'tools/vm/SmokeConverge.ps1' -RepoRoot $repo
$watchSrc = Read-RepoText -RelativePath 'tools/vm/SmokeWatchStatus.ps1' -RepoRoot $repo
$statusSrc = $convergeSrc + "`n" + $watchSrc

function Invoke-NicTick {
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

# Offline OOBE (default): defer NAT until Supervisor; -OnlineOobe escape (#155).
if ($statusSrc -notmatch 'function New-SmokeOfflineOobeProfile') {
    throw 'SmokeStatus must define New-SmokeOfflineOobeProfile'
}
if ((Get-SmokeNicAttachAtCreateDecision -OnlineOobe:$false) -cne 'defer') { throw 'offline OOBE defers NIC at create' }
if ((Get-SmokeNicAttachAtCreateDecision -OnlineOobe:$true) -cne 'connect') { throw 'OnlineOobe connects at create' }
if ((Get-SmokeNicAttachAtCreateDecision -OnlineOobe:$false -PlanRequiresNetwork:$true) -cne 'connect') {
    throw 'plan requiresNetwork must attach NAT before Start-VM (FirstLogon outbound gate)'
}
if ($smoke -notmatch 'attachNicAtCreate' -or $smoke -notmatch 'PlanRequiresNetwork') {
    throw 'Invoke-Smoke must decide NIC attach at create from OnlineOobe|requiresNetwork before Start-VM'
}
if ($smoke -notmatch 'Disconnect-VMNetworkAdapter') {
    throw 'Invoke-Smoke must Disconnect Default Switch on ReuseVm when Offline OOBE defers NAT'
}

# requiresNetwork: capture payload/bundle BEFORE staging clear; Work/manifest after clear; both before Hyper-V.
$bundleReadIdx = $smoke.IndexOf('SmokePlanRequiresNetworkFromBundle')
# Call site (not the earlier comment that names the function).
$clearIdx = $smoke.IndexOf('Clear-WinMintApplyStaging -WorkDirectory')
$manifestReadIdx = $smoke.IndexOf('planManifestPath')
$hyperVIdx = $smoke.IndexOf('# --- Hyper-V ---')
if ($bundleReadIdx -lt 0 -or $clearIdx -lt 0 -or $bundleReadIdx -gt $clearIdx) {
    throw 'Invoke-Smoke must read payload/bundle.json requiresNetwork before Clear-WinMintApplyStaging'
}
if ($manifestReadIdx -lt 0 -or $hyperVIdx -lt 0 -or $manifestReadIdx -gt $hyperVIdx) {
    throw 'Invoke-Smoke must read manifest.json requiresNetwork before Hyper-V Start-VM'
}
if ($smoke -notmatch 'requiresNetwork unknown after Apply') {
    throw 'Invoke-Smoke must fail closed when requiresNetwork is unreadable after Apply'
}
if ($smoke -notmatch 'Plan requiresNetwork=') {
    throw 'Invoke-Smoke must log Plan requiresNetwork before Hyper-V'
}
if ($smoke -notmatch 'bundle\.json') {
    throw 'Invoke-Smoke must reference payload bundle.json for requiresNetwork'
}
if ($smoke -notmatch 'SmokePlanRequiresNetwork' -or $smoke -notmatch 'PlanRequiresNetwork') {
    throw 'Invoke-Smoke must pass plan requiresNetwork into NIC reconnect'
}
if ($smoke -notmatch 'manifest\.json') {
    throw 'Invoke-Smoke must read Apply manifest.json for requiresNetwork'
}

if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$false -GuestUpSticky:$false) -cne 'hold') {
    throw 'offline hold before guest-up / Supervisor'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$true -GuestUpSticky:$false) -cne 'connect') {
    throw 'offline reconnect on Supervisor'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$false -GuestUpSticky:$true -GuestUpStickySeconds:60) -cne 'hold') {
    throw 'offline must not attach NAT at bare guest-up (CXH / ZDP)'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$false -GuestUpSticky:$true -GuestUpStickySeconds:360) -cne 'connect') {
    throw 'offline fallback reconnect after guest-up defer window'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$false -GuestUpSticky:$true -GuestUpStickySeconds:30 -PlanRequiresNetwork:$true) -cne 'hold') {
    throw 'requiresNetwork guest-up defer must still clear early CXH window'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$false -SupervisorRunning:$false -GuestUpSticky:$true -GuestUpStickySeconds:45 -PlanRequiresNetwork:$true) -cne 'connect') {
    throw 'requiresNetwork plans attach NAT after short guest-up defer (PS Direct may miss Supervisor)'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$false -AlreadyConnected:$true -SupervisorRunning:$true -GuestUpSticky:$true) -cne 'skip') {
    throw 'already connected skips reconnect'
}
if ((Get-SmokeNicReconnectDecision -OnlineOobe:$true -AlreadyConnected:$false -SupervisorRunning:$true -GuestUpSticky:$true) -cne 'skip') {
    throw 'OnlineOobe skips reconnect path'
}

$t = Invoke-NicTick @{}
if ($t.NicAttach -cne 'defer') { throw 'tick: offline OOBE defers NIC at create' }
if ($t.NicReconnect -cne 'hold') { throw 'tick: offline hold before guest-up / Supervisor' }
$t = Invoke-NicTick @{ OnlineOobe = $true }
if ($t.NicAttach -cne 'connect') { throw 'tick: OnlineOobe connects at create' }
if ($t.NicReconnect -cne 'skip') { throw 'tick: OnlineOobe skips reconnect' }
$t = Invoke-NicTick @{ PlanRequiresNetwork = $true }
if ($t.NicAttach -cne 'connect') { throw 'tick: plan requiresNetwork attaches NAT at create' }
if ($t.NicReconnect -cne 'hold') { throw 'tick: requiresNetwork holds before guest-up' }
$t = Invoke-NicTick @{ SupervisorRunning = $true }
if ($t.NicAttach -cne 'defer') { throw 'tick: Supervisor does not change attach-at-create' }
if ($t.NicReconnect -cne 'connect') { throw 'tick: offline reconnect on Supervisor' }
$t = Invoke-NicTick @{ GuestUpSticky = $true; GuestUpStickySeconds = 60 }
if ($t.NicReconnect -cne 'hold') { throw 'tick: bare guest-up holds (CXH / ZDP)' }
$t = Invoke-NicTick @{ GuestUpSticky = $true; GuestUpStickySeconds = 360 }
if ($t.NicReconnect -cne 'connect') { throw 'tick: offline fallback reconnect after guest-up defer window' }
$t = Invoke-NicTick @{ GuestUpSticky = $true; GuestUpStickySeconds = 30; PlanRequiresNetwork = $true }
if ($t.NicAttach -cne 'connect') { throw 'tick: requiresNetwork connects at create' }
if ($t.NicReconnect -cne 'hold') { throw 'tick: requiresNetwork guest-up defer must still clear early CXH window' }
$t = Invoke-NicTick @{ GuestUpSticky = $true; GuestUpStickySeconds = 45; PlanRequiresNetwork = $true }
if ($t.NicReconnect -cne 'connect') { throw 'tick: requiresNetwork attaches NAT after short guest-up defer' }
$t = Invoke-NicTick @{ NicConnected = $true; SupervisorRunning = $true; GuestUpSticky = $true; GuestUpStickySeconds = 360 }
if ($t.NicReconnect -cne 'skip') { throw 'tick: already connected skips reconnect' }
$t = Invoke-NicTick @{ OnlineOobe = $true; NicConnected = $false; SupervisorRunning = $true; GuestUpSticky = $true }
if ($t.NicReconnect -cne 'skip') { throw 'tick: OnlineOobe skips reconnect path' }
$t = Invoke-NicTick @{ HeartbeatOk = $true; ConsecutiveHeartbeatOk = 1; GuestUpSticky = $false; GuestUpStickySeconds = 400 }
if (-not [bool]$t.GuestUpSticky) { throw 'tick: second heartbeat arms sticky' }
if ($t.NicReconnect -cne 'hold') { throw 'tick: arming guest-up restarts the NIC defer clock' }
$t = Invoke-NicTick @{ VmState = 'Off'; GuestUpSticky = $true; GuestUpStickySeconds = 400 }
if ([bool]$t.GuestUpSticky) { throw 'tick: Off clears sticky' }
if ($t.NicReconnect -cne 'hold') { throw 'tick: Off does not attach from a stale guest-up clock' }

if ($smoke -match 'Get-SmokeNicAttachAtCreateDecision|Get-SmokeNicReconnectDecision') {
    throw 'Invoke-Smoke must not re-decide NIC — the wait tick returns NicAttach and NicReconnect'
}
if ($smoke -notmatch 'NicAttach' -or $smoke -notmatch 'NicReconnect') {
    throw 'Invoke-Smoke must perform tick NicAttach and NicReconnect'
}
if ($smoke -notmatch '\[switch\] \$OnlineOobe') { throw 'Invoke-Smoke must expose -OnlineOobe' }
if ($smoke -notmatch 'New-SmokeOfflineOobeProfile') { throw 'Invoke-Smoke must build offline-OOBE Apply overlay' }
if ($smoke -notmatch 'GuestUpStickySeconds') { throw 'Invoke-Smoke must pass guest-up age into the wait snap' }
if ($smoke -notmatch 'NicConnected') { throw 'Invoke-Smoke must pass live NIC state into the wait snap' }

$oobeSrc = Join-Path $repo 'samples/smoke.profile.json'
$oobeDir = New-ContractTempDir -Prefix 'winmint-offline-oobe'
$oobeDest = Join-Path $oobeDir 'offline-oobe.profile.json'
try {
    New-SmokeOfflineOobeProfile -SourceProfilePath $oobeSrc -DestPath $oobeDest | Out-Null
    $oobeDoc = Get-Content -LiteralPath $oobeDest -Raw -Encoding utf8 | ConvertFrom-Json
    if ([bool]$oobeDoc.account.requireWifiDuringOobe) { throw 'offline overlay must set requireWifiDuringOobe false' }
}
finally {
    Remove-Item -LiteralPath $oobeDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output 'Test-SmokeOfflineOobeNic ok'
exit 0
