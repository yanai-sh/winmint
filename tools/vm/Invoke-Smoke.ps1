#requires -Version 7.6
<#
.SYNOPSIS
  Hyper-V Smoke acceptance: Apply ISO → VM install → pull evidence → assert (S4).
.DESCRIPTION
  Modes: Full run (default), -AssertOnly (validate evidence folder), -SkipApply (reuse Output ISO).
  Elapsed time uses Stopwatch (QPC). Offline OOBE is default; -OnlineOobe attaches NAT before Start-VM.
#>
param(
    [Parameter(ParameterSetName = 'Run')] [string] $Iso,
    [Parameter(ParameterSetName = 'Run')] [string] $Work = (Join-Path (Get-Location) '.scratch\smoke'),
    [Parameter(ParameterSetName = 'Run')] [Alias('Profile')] [string] $ProfilePath = 'samples/sl7.profile.json',
    [Parameter(ParameterSetName = 'Run')] [string] $VmName = 'winmint-smoke',
    [Parameter(ParameterSetName = 'Run')] [int] $StallMinutes = 45,
    [Parameter(ParameterSetName = 'Run')] [int] $WallClockMinutes = 90,
    [Parameter(ParameterSetName = 'Run')] [int] $EmptyVhdMinutes = 8,
    [Parameter(ParameterSetName = 'Run')] [int] $MaxSetupReboots = 8,
    [Parameter(ParameterSetName = 'Run')] [switch] $Monitor,
    [Parameter(ParameterSetName = 'Run')] [switch] $SkipApply,
    [Parameter(ParameterSetName = 'Run')] [switch] $ReuseVm,
    [Parameter(ParameterSetName = 'Run')] [switch] $OnlineOobe,
    [Parameter(Mandatory, ParameterSetName = 'AssertOnly')] [switch] $AssertOnly,
    [Parameter(Mandatory, ParameterSetName = 'AssertOnly')] [string] $EvidenceDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $repoRoot
. (Join-Path $PSScriptRoot '..\Resolve-OutputIso.ps1')
. (Join-Path $repoRoot 'tools\host\Invoke-ArtifactHygiene.ps1') -NoRun
. (Join-Path $repoRoot 'tools\host\Assert-DebloatDigestPins.ps1')
. (Join-Path $repoRoot 'tools/vm/SmokeStatus.ps1')
. (Join-Path $repoRoot 'tools/host/Write-WinMintHostProgress.ps1')
. (Join-Path $PSScriptRoot 'WinMintSmokeApplyJob.ps1')
. (Join-Path $repoRoot 'tools/AcceptanceManifest.ps1')
. (Join-Path $PSScriptRoot 'SmokeVmLifecycle.ps1')
. (Join-Path $PSScriptRoot 'SmokeGuestProbe.ps1')

function Test-ScratchWorkDirLiveHeavy {
    # Live Apply/Smoke in another .scratch workdir — command lines only. A status file is not a liveness input.
    param([Parameter(Mandatory)] [string] $Dir)
    foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^(WinMint\.Cli|dism|pwsh)\.exe$' })) {
        if (Test-SmokeScratchWorkDirCommandLine -Dir $Dir -ProcessName $p.Name -CommandLine ([string]$p.CommandLine)) {
            return $true
        }
    }
    return $false
}

$statusPath = Join-Path $Work 'smoke-status.json'
$assertScript = Join-Path $PSScriptRoot 'Assert-SmokeEvidence.ps1'
$manifestPath = Join-Path $Work 'smoke-evidence\acceptance.manifest.json'
$runId = [guid]::NewGuid().ToString('N')
$outIso = $null
$runScratchHygiene = $false
$workFull = if ([IO.Path]::IsPathRooted($Work)) { $Work } else { Join-Path $repoRoot $Work }
$workFull = [IO.Path]::GetFullPath($workFull).TrimEnd('\')

if ($AssertOnly) {
    & $assertScript -EvidenceDir $EvidenceDir -StaticEvidenceOnly
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    exit 0
}

try {
    if ([string]::IsNullOrWhiteSpace($Iso)) { throw 'Iso is required for a full Smoke run (user-supplied Source ISO).' }
    if (-not (Test-Path -LiteralPath $Iso)) { throw "Source ISO not found: $Iso" }
    Assert-SmokePreflight -Work $Work -WorkFull $workFull -RepoRoot $repoRoot

    $guestCred = Resolve-WinMintSmokeGuestCredential -ProfilePath $ProfilePath
    $profileDoc = Get-Content -LiteralPath $ProfilePath -Raw -Encoding utf8 | ConvertFrom-Json

    $dirs = Initialize-SmokeEvidenceDirs -Work $Work
    $evidenceOut = $dirs.EvidenceOut; $applyDir = $dirs.ApplyDir; $guestDir = $dirs.GuestDir

    $applyProfilePath = $ProfilePath
    $script:SmokeNicConnected = [bool]$OnlineOobe
    if (-not $OnlineOobe) {
        $applyProfilePath = New-SmokeOfflineOobeProfile -SourceProfilePath $ProfilePath -DestPath (Join-Path $workFull 'offline-oobe.profile.json')
        Write-SmokeHostLine -Name "Offline OOBE: Apply Profile overlay HideWireless ($applyProfilePath); NIC after Supervisor / guest-up (sooner if plan requiresNetwork)." -Activity apply
        if ($SkipApply) { Write-Warning 'SkipApply + offline OOBE: Output ISO unattend must already HideWireless — NIC still follows OnlineOobe|requiresNetwork.' }
    }
    else { Write-SmokeHostLine -Name 'Online OOBE: Default Switch attached before Start-VM (ZDP path).' -Activity vm }

    Write-SmokeStatus -Path $statusPath -Phase (Resolve-SmokePhase -HostStage apply) -VmName $VmName -StallMinutesLeft $StallMinutes -WallMinutesLeft $WallClockMinutes -LastHostLine 'Smoke run starting' -OutputIso $null -RunId $runId

    $pwshExe = Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe'
    $watcherMarker = Join-Path $workFull 'watch-smoke.pid'
    if (Test-Path -LiteralPath $watcherMarker -PathType Leaf) {
        $oldWatcher = 0
        if ([int]::TryParse((Get-Content -LiteralPath $watcherMarker -Raw).Trim(), [ref]$oldWatcher) -and $oldWatcher -gt 0) {
            if ($null -ne (Get-Process -Id $oldWatcher -ErrorAction SilentlyContinue)) {
                Write-SmokeHostLine -Name "Stopping prior host Watch (pid=$oldWatcher) before publish…" -Activity publish
                Stop-Process -Id $oldWatcher -Force -ErrorAction SilentlyContinue
                Start-Sleep -Milliseconds 500
            }
        }
        Remove-Item -LiteralPath $watcherMarker -Force -ErrorAction SilentlyContinue
    }

    Write-SmokeHostLine -Name 'Publishing host Watch (Spectre)…' -Activity publish
    & just publish-watch
    if ($LASTEXITCODE -ne 0) { throw "just publish-watch failed: $LASTEXITCODE" }
    if (-not $SkipApply) {
        Remove-Item -LiteralPath (Join-Path $Work 'apply-events.jsonl') -Force -ErrorAction SilentlyContinue
    }
    Start-WinMintHostWatchProcess -RepoRoot $repoRoot -Work $workFull -Kind smoke `
        -PriorRunId '' -MarkerPath $watcherMarker -PwshExe $pwshExe

    $applyEvidence = Join-Path $Work 'evidence.json'
    $outIso = if ($SkipApply) { Resolve-WinMintOutputIso -WorkDirectory $Work } else { $null }
    if ($SkipApply) { $runScratchHygiene = $true }
    if (-not $SkipApply) {
        Write-SmokeHostLine -Name 'Publishing Supervisor (Release AOT)…' -Activity publish
        & just publish-provisioning
        if ($LASTEXITCODE -ne 0) { throw "just publish-provisioning failed: $LASTEXITCODE" }

        $priorProjections = @(
            'apply-status.txt', 'apply-events.jsonl', 'failure.json',
            'evidence.json', 'stages.json', 'expected-evidence.json'
        ) | ForEach-Object { Join-Path $Work $_ }
        Remove-Item -LiteralPath $priorProjections -Force -ErrorAction SilentlyContinue

        $dropped = Clear-WinMintPriorOutputIsos -WorkDirectory $Work
        if ($dropped -gt 0) { Write-SmokeHostLine -Name "Dropped $dropped prior Output ISO(s) under $Work" -Activity apply }

        Write-SmokeStatus -Path $statusPath -Phase (Resolve-SmokePhase -HostStage apply) `
            -VmName $VmName -StallMinutesLeft $StallMinutes -WallMinutesLeft $WallClockMinutes `
            -LastHostLine "Applying Profile=$applyProfilePath" -OutputIso $null -RunId $runId
        Write-SmokeHostLine -Name "Applying Profile=$applyProfilePath Iso=$Iso Work=$Work (Test lane, packages on)…" -Activity apply
        $runScratchHygiene = $true
        # Job Object KILL_ON_JOB_CLOSE: killing this waiter stops Apply. `just discard-stale-mount` only after hard-kill mid-DISM Invalid mounts.
        try {
            $applyExit = Invoke-WinMintSmokeApplyMaintainer -Iso $Iso -Work $Work -ProfilePath $applyProfilePath
            $applyFail = Get-WinMintApplyHostFailure -WorkDirectory $workFull
            if ($applyFail) { throw $applyFail }
            if ($applyExit -ne 0) { throw "Apply failed: $applyExit" }
        }
        catch {
            $lock = Format-WinMintServicingLockFailure -Message "$_"
            if ($lock) { throw $lock }
            throw
        }
        $outIso = Resolve-WinMintOutputIso -WorkDirectory $Work
    }

    if ([string]::IsNullOrWhiteSpace($outIso) -or -not (Test-Path -LiteralPath $outIso)) {
        throw "Output ISO missing under $Work (run Apply or omit -SkipApply)"
    }
    if (-not (Test-Path -LiteralPath $applyEvidence)) {
        throw "Apply evidence.json missing under $Work (lane marker required for S4)"
    }

    $expectNativePackageAudit = $false
    $jobsPath = Join-Path $Work 'payload\jobs.json'
    $bundlePath = Join-Path $Work 'payload/bundle.json'
    $script:SmokePlanRequiresNetwork = $false
    $script:SmokePlanRequiresNetworkFromBundle = $false
    if (Test-Path -LiteralPath $bundlePath -PathType Leaf) {
        try {
            $bundleDoc = Get-Content -LiteralPath $bundlePath -Raw -Encoding utf8 | ConvertFrom-Json
            if ($null -ne $bundleDoc.PSObject.Properties['requiresNetwork']) {
                $script:SmokePlanRequiresNetwork = [bool]$bundleDoc.requiresNetwork
                $script:SmokePlanRequiresNetworkFromBundle = $true
            }
        }
        catch { throw "payload/bundle.json unreadable under $Work : $($_.Exception.Message)" }
    }
    if (Test-Path -LiteralPath $jobsPath -PathType Leaf) {
        try {
            $jobsDoc = Get-Content -LiteralPath $jobsPath -Raw -Encoding utf8 | ConvertFrom-Json
            $expectNativePackageAudit = @($jobsDoc.jobs | Where-Object { [string]$_.kind -ceq 'package.auditNative' }).Count -gt 0
        }
        catch { throw "payload/jobs.json unreadable under $Work : $($_.Exception.Message)" }
        Write-SmokeHostLine -Name 'Assert-ApplyEvidence (offline digests / pins) before Hyper-V…' -Activity assert
        & (Join-Path $repoRoot 'tools\apply\Assert-ApplyEvidence.ps1') -WorkDirectory $Work -RequireOutputIso
        if ($LASTEXITCODE -ne 0) { throw "Assert-ApplyEvidence exit $LASTEXITCODE (fail-fast before Hyper-V)" }
    }
    elseif ($SkipApply) {
        Write-SmokeHostLine -Name 'SkipApply: payload absent — skip Assert-ApplyEvidence (pins may be empty).' -Activity assert
    }
    else {
        throw "payload/jobs.json missing under $Work after Apply (required for Assert-ApplyEvidence fail-fast)"
    }

    $pins = Get-WinMintDebloatPinsFromStages -StagesPath (Join-Path $Work 'stages.json')
    $pinnedRemoveAppx = @($pins.PinnedRemoveAppx)
    $pinnedRemoveCapabilities = @($pins.PinnedRemoveCapabilities)
    $pinnedDisableOptionalFeatures = @($pins.PinnedDisableOptionalFeatures)
    $pinnedOnlineRemoveAppx = @()

    Copy-SmokeApplyEvidenceInputs -Work $Work -ApplyEvidencePath $applyEvidence -ApplyDir $applyDir -GuestDir $guestDir
    $null = Clear-WinMintApplyStaging -WorkDirectory $workFull -Phase Assert

    $planManifestPath = Join-Path $Work 'manifest.json'
    if (Test-Path -LiteralPath $planManifestPath -PathType Leaf) {
        try {
            $planManifest = Get-Content -LiteralPath $planManifestPath -Raw -Encoding utf8 | ConvertFrom-Json
            $manifestRequiresNetwork = [bool]$planManifest.requiresNetwork
            if (-not $script:SmokePlanRequiresNetworkFromBundle) {
                $script:SmokePlanRequiresNetwork = $manifestRequiresNetwork
            }
            elseif ([bool]$manifestRequiresNetwork -ne [bool]$script:SmokePlanRequiresNetwork) {
                throw "requiresNetwork mismatch: payload/bundle=$($script:SmokePlanRequiresNetwork) Work/manifest=$manifestRequiresNetwork"
            }
        }
        catch {
            if ($_.Exception.Message -match 'requiresNetwork mismatch') { throw }
            throw "manifest.json unreadable under $Work : $($_.Exception.Message)"
        }
    }
    elseif (-not $script:SmokePlanRequiresNetworkFromBundle -and -not $SkipApply) {
        throw 'requiresNetwork unknown after Apply: missing payload/bundle.json (pre-clear) and Work/manifest.json'
    }
    Write-SmokeHostLine -Name "Plan requiresNetwork=$($script:SmokePlanRequiresNetwork) (NAT-at-create when true)." -Activity vm

    # --- Hyper-V ---
    $attachNicAtCreate = (Get-SmokeWaitTick -Snap ([pscustomobject]@{
                VmState             = 'Off'
                OnlineOobe          = [bool]$OnlineOobe
                PlanRequiresNetwork = [bool]$script:SmokePlanRequiresNetwork
            })).NicAttach -eq 'connect'
    $null = New-SmokeVm -VmName $VmName -Work $Work -OutputIso $outIso `
        -AttachNicAtCreate $attachNicAtCreate -OnlineOobe ([bool]$OnlineOobe) `
        -PlanRequiresNetwork ([bool]$script:SmokePlanRequiresNetwork) -ReuseVm:$ReuseVm

    Write-SmokeHostLine -Name "VM ready. Waiting for guest evidence (stall=${StallMinutes}m, empty-vhd=${EmptyVhdMinutes}m, wall=${WallClockMinutes}m)…" -Activity wait
    if ($Monitor) { Start-SmokeMonitor -VmName $VmName }

    $wallSw = [Diagnostics.Stopwatch]::StartNew()
    $stallSw = [Diagnostics.Stopwatch]::StartNew()
    $nudgeSw = [Diagnostics.Stopwatch]::StartNew()
    Initialize-SmokeWaitState

    Send-VmBootNudge -VmName $VmName
    $wallLeft = [math]::Max(0, [int]($WallClockMinutes - $wallSw.Elapsed.TotalMinutes))
    while ($wallSw.Elapsed.TotalMinutes -lt $WallClockMinutes) {
        if (Test-GuestEvidenceReady -VmName $VmName -GuestCred $guestCred -GuestDir $guestDir `
                -RunId $runId -ExpectNativePackageAudit $expectNativePackageAudit) {
            Write-SmokeHostLine -Name 'Guest evidence pulled.' -Activity wait
            break
        }
        $m = Get-SmokeVmLiveMetrics -VmName $VmName
        $guestUpSecs = if ($null -ne $script:GuestUpStickySw) { [int]$script:GuestUpStickySw.Elapsed.TotalSeconds } else { 0 }
        $tick = Get-SmokeWaitTick -Snap ([pscustomobject]@{
                VmState = $m.VmState; LastVmState = $script:LastVmState; Cpu = $m.Cpu
                VhdFileSizeBytes = $m.VhdBytes; VhdHasImage = $m.VhdHasImage; HeartbeatOk = $m.HeartbeatOk
                GuestUpSticky = $script:GuestUpSticky; ConsecutiveHeartbeatOk = $script:ConsecutiveHeartbeatOk
                DiskBootPreferred = $script:DiskBootPreferred; DvdEjected = $script:DvdEjected
                SmokeRunIdStamped = $script:SmokeRunIdStamped; LastFingerprint = $script:LastGuestEvidenceFingerprint
                Fingerprint = $script:GuestEvidenceFingerprint; SupervisorRunning = $script:LastSupervisorRunning
                ProbeTransportError = ([bool]$script:GuestUpSticky -and -not [string]::IsNullOrWhiteSpace($script:LastProbeError))
                HandoffIncomplete = ([bool]$script:GuestUpSticky -and [bool]$script:LastHandoffIncomplete)
                SetupRebootCount = $script:SetupRebootCount; MaxSetupReboots = $MaxSetupReboots
                StallElapsedMinutes = $stallSw.Elapsed.TotalMinutes; StallMinutes = $StallMinutes
                EmptyVhdRunningSeconds = $m.EmptySecs; EmptyVhdFailAfterSeconds = [int]($EmptyVhdMinutes * 60)
                NudgeElapsedMinutes = $nudgeSw.Elapsed.TotalMinutes; HalfStallShot = $script:HalfStallShot
                GuestUpStickySeconds = $guestUpSecs; OnlineOobe = [bool]$OnlineOobe
                PlanRequiresNetwork = [bool]$script:SmokePlanRequiresNetwork; NicConnected = [bool]$m.NicConnected
            })
        if ($tick.FailReason) { throw $tick.FailMessage }

        Invoke-SmokeWaitTickAction -Tick $tick -Metrics $m -VmName $VmName -GuestCred $guestCred `
            -RunId $runId -GuestUpSecs $guestUpSecs -StallSw $stallSw -NudgeSw $nudgeSw

        $stallLeft = [math]::Max(0, [int]($StallMinutes - $stallSw.Elapsed.TotalMinutes))
        $wallLeft = [math]::Max(0, [int]($WallClockMinutes - $wallSw.Elapsed.TotalMinutes))
        $elapsedMin = [int]$wallSw.Elapsed.TotalMinutes
        $hbText = if ($m.HeartbeatOk) { 'OK' } else { 'No Contact' }
        $vhdMbNow = [int][math]::Round($m.VhdBytes / 1MB)
        $beat = "wait ${elapsedMin}m $($m.VmState) cpu=$($m.Cpu) heartbeat=$hbText vhd=${vhdMbNow}MB stall=${stallLeft}m"
        Write-SmokeHostLine -Name $beat -Activity wait
        $hostLine = if ($script:LastProbeError) { "PS Direct: $($script:LastProbeError)" } else { $beat }
        Write-SmokeStatus -Path $statusPath -Phase $tick.Phase -VmName $VmName -VmState $m.VmState `
            -Cpu $m.Cpu -Heartbeat $hbText -VhdFileSizeMB $vhdMbNow `
            -StallMinutesLeft $stallLeft -WallMinutesLeft $wallLeft `
            -LastHostLine $hostLine -OutputIso $outIso -RunId $runId -SetupRebootCount $script:SetupRebootCount
        if ($tick.HalfStallShot) {
            Save-SmokeVmScreenshot -VmName $VmName -Path (Join-Path $evidenceOut 'console-half-stall.bmp') | Out-Null
            $script:HalfStallShot = $true
        }
        if ($tick.SendNudge) { Send-VmBootNudge -VmName $VmName }
        Start-Sleep -Seconds 20
    }

    if (-not (Get-ChildItem -LiteralPath $guestDir -Filter 'evidence-*.json' -ErrorAction SilentlyContinue)) {
        throw "Wall clock elapsed without guest evidence under $guestDir"
    }

    Write-SmokeStatus -Path $statusPath -Phase (Resolve-SmokePhase -HostStage assert) -VmName $VmName -StallMinutesLeft 0 -WallMinutesLeft $wallLeft -LastHostLine 'Guest evidence pulled.' -OutputIso $outIso -RunId $runId
    $shellForAssert = ([string](Get-Content -LiteralPath (Join-Path $guestDir 'winlogon-shell.txt') -Raw -Encoding utf8)).Trim()
    $expectedGeoId = Get-SmokeProfileExpectedGeoId -ProfileDoc $profileDoc
    & $assertScript -EvidenceDir $evidenceOut -LiveShell $shellForAssert -SupervisorRunning:$false `
        -RequiredSmokeRunId $runId -PinnedRemoveAppx $pinnedRemoveAppx -PinnedOnlineRemoveAppx $pinnedOnlineRemoveAppx `
        -PinnedRemoveCapabilities $pinnedRemoveCapabilities -PinnedDisableOptionalFeatures $pinnedDisableOptionalFeatures `
        -ExpectNativePackageAudit:$expectNativePackageAudit -ExpectedGeoId $expectedGeoId
    if ($LASTEXITCODE -ne 0) { throw "Assert-SmokeEvidence exit $LASTEXITCODE" }
    if (-not $SkipApply) {
        $md = Get-SmokeApplyManifestDigests -ApplyEvidencePath $applyEvidence -Work $Work -OutputIso $outIso
        Write-WinMintAcceptanceManifest -Path $manifestPath -AcceptanceKind Smoke -Outcome green `
            -Lane $md.Lane -RepositoryRoot $repoRoot -ProfilePath $ProfilePath -SourceIsoPath $Iso `
            -OutputIsoPath $outIso -SourceIsoSha256 $md.SourceSha -SourceIsoLength $md.SourceLength -OutputIsoSha256 $md.OutputSha `
            -SourceEvidenceSchemas @('winmint.image.evidence/v1', 'winmint.provisioning.evidence/v1', 'winmint.smoke.acceptance/v1') `
            -ArtifactPaths @($md.OutputRelative, 'smoke-evidence/apply/evidence.json', 'smoke-evidence/guest') `
            -PackageStrict ([Nullable[bool]]$md.PackageStrict)
    }
    Write-SmokeStatus -Path $statusPath -Phase (Resolve-SmokePhase -HostStage green) -VmName $VmName -LastHostLine 'Smoke green' -OutputIso $outIso -RunId $runId
    Write-SmokeHostLine -Name "Smoke green. Evidence: $evidenceOut" -Outcome ok
    Write-WinMintHostProgress -Activity Smoke -Completed
    Stop-SmokeVmGuest -Name $VmName
    Clear-SmokeWorkVhd -WorkDirectory $workFull -VmName $VmName
}
catch {
    $failMsg = [string]$_.Exception.Message
    Write-SmokeStatus -Path $statusPath -Phase (Resolve-SmokePhase -HostStage failed) -VmName $VmName -LastHostLine $failMsg -OutputIso $outIso -RunId $runId
    try {
        if (Get-Command Get-VM -ErrorAction SilentlyContinue) {
            $failVm = Get-VM -Name $VmName -ErrorAction SilentlyContinue
            if ($failVm) {
                Save-SmokeVmScreenshot -VmName $VmName -Path (Join-Path $Work 'smoke-evidence\console-failed.bmp') | Out-Null
                $failVmAction = Get-SmokeSuspendVmDecision -FailureMessage $failMsg
                if ($failVmAction -eq 'suspend') {
                    Suspend-VM -Name $VmName -ErrorAction SilentlyContinue
                    Write-SmokeHostLine -Name "Suspended $VmName for post-mortem (VMConnect still works)." -Outcome failed
                }
                elseif ($failVmAction -eq 'shutdown') {
                    Stop-SmokeVmGuest -Name $VmName
                    Write-SmokeHostLine -Name "Shut down $VmName after failure (ACPI). Start-VM is a clean boot." -Outcome failed
                }
            }
        }
    }
    catch { Write-Warning "Could not capture/suspend VM after failure: $($_.Exception.Message)" }
    Write-WinMintHostProgress -Activity Smoke -Completed
    try {
        Write-WinMintAcceptanceManifest -Path $manifestPath -AcceptanceKind Smoke -Outcome failed -Lane Test `
            -RepositoryRoot $repoRoot -SourceEvidenceSchemas @('winmint.smoke.acceptance/v1') -ArtifactPaths @('smoke-status.json')
    }
    catch { Write-Warning "Could not write failure acceptance manifest: $($_.Exception.Message)" }
    Clear-SmokeWorkVhd -WorkDirectory $workFull -VmName $VmName
    throw
}
finally {
    if ($runScratchHygiene) { Invoke-WinMintScratchHygiene -RepoRoot $repoRoot }
}
