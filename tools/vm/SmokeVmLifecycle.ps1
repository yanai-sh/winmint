#requires -Version 7.6
Set-StrictMode -Version Latest

# Hyper-V Smoke VM lifecycle, preflight, boot-order, and polling metrics helpers.
# Dot-sourced by tools/vm/Invoke-Smoke.ps1 (depends on SmokeStatus.ps1 & Write-WinMintHostProgress.ps1).

function Write-SmokeHostLine {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [string] $Activity = 'Smoke',
        [string] $Outcome = ''
    )
    $phase = @{ Lane = 'Smoke'; Name = $Name }
    if (-not [string]::IsNullOrWhiteSpace($Outcome)) { $phase.Outcome = $Outcome }
    Write-WinMintHostPhase @phase
    if ($Activity -eq 'wait') {
        Write-WinMintHostProgress -Activity wait -Status $Name
    }
    else {
        Write-WinMintHostProgress -Activity $Activity -Status $Name
    }
}

function Assert-SmokePreflight {
    param(
        [Parameter(Mandatory)] [string] $Work,
        [Parameter(Mandatory)] [string] $WorkFull,
        [Parameter(Mandatory)] [string] $RepoRoot
    )
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Smoke needs an elevated pwsh (Apply + Hyper-V).'
    }
    if (-not (Get-Command Get-VM -ErrorAction SilentlyContinue)) {
        throw 'Hyper-V PowerShell module not available. Install Hyper-V or use -AssertOnly.'
    }
    if (-not (Get-VMSwitch -Name 'Default Switch' -ErrorAction SilentlyContinue)) {
        throw "Hyper-V 'Default Switch' not found — needed for guest network (winget prove-out)."
    }
    $natIp = Get-NetIPAddress -InterfaceAlias 'vEthernet (Default Switch)' -AddressFamily IPv4 -ErrorAction SilentlyContinue
    if (-not $natIp) {
        throw 'Default Switch has no IPv4 address (broken Hyper-V NAT parks OOBE at the network screen). Restart the Hyper-V host networking.'
    }
    $workDrive = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Work))
    $freeGB = [math]::Round((Get-PSDrive -Name $workDrive.Substring(0, 1)).Free / 1GB)
    if ($freeGB -lt 40) {
        throw "Only ${freeGB}GB free on $workDrive — Smoke needs headroom for the 64GB dynamic VHD + Output ISO (40GB floor)."
    }
    $scratchRoot = Join-Path $RepoRoot '.scratch'
    if (Test-Path -LiteralPath $scratchRoot -PathType Container) {
        foreach ($sib in @(Get-ChildItem -LiteralPath $scratchRoot -Directory -ErrorAction SilentlyContinue)) {
            # ponytail: same path as Work — OrdinalIgnoreCase after GetFullPath (no shared helper)
            $sibFull = [IO.Path]::GetFullPath($sib.FullName).TrimEnd('\')
            if ([string]::Equals($sibFull, $WorkFull, [StringComparison]::OrdinalIgnoreCase)) { continue }
            if (-not (Test-HeavyWorkDir -Dir $sib.FullName)) { continue }
            if (Test-ScratchWorkDirLiveHeavy -Dir $sib.FullName) {
                throw "Concurrent heavy Apply under .scratch\$($sib.Name) — finish or stop it before Smoke (one live heavy workdir)."
            }
        }
    }
}

function Clear-SmokeWorkVhd {
    # Drop dynamic VHD when the guest run is done and the VM is not held for post-mortem.
    param(
        [Parameter(Mandatory)] [string] $WorkDirectory,
        [Parameter(Mandatory)] [string] $VmName
    )
    $vm = Get-VM -Name $VmName -ErrorAction SilentlyContinue
    if ($vm -and $vm.State -ne 'Off') {
        Write-Warning "Smoke VHD retained (VM $VmName state=$($vm.State))"
        return
    }
    foreach ($disk in @(Get-ChildItem -LiteralPath $WorkDirectory -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -match '^\.(vhdx|avhdx)$' })) {
        try {
            Remove-Item -LiteralPath $disk.FullName -Force
            Write-SmokeHostLine -Name "Dropped $($disk.Name)" -Outcome ok
        }
        catch {
            Write-Warning "Smoke VHD still locked: $($disk.FullName) ($($_.Exception.Message))"
        }
    }
}

function Stop-SmokeVmGuest {
    # ACPI first; TurnOff only if the guest ignores the power button (WinPE).
    param(
        [Parameter(Mandatory)] [string] $Name,
        [int] $WaitSeconds = 90
    )
    $vm = Get-VM -Name $Name -ErrorAction SilentlyContinue
    if (-not $vm -or $vm.State -eq 'Off') { return }
    if ($vm.State -eq 'Saved' -or $vm.State -eq 'Paused') {
        Stop-VM -Name $Name -TurnOff -Force -ErrorAction SilentlyContinue
        return
    }
    $job = Stop-VM -Name $Name -Force -AsJob -ErrorAction SilentlyContinue
    if ($job) {
        $null = Wait-Job $job -Timeout $WaitSeconds
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }
    $vm = Get-VM -Name $Name -ErrorAction SilentlyContinue
    if ($vm -and $vm.State -ne 'Off') {
        Stop-VM -Name $Name -TurnOff -Force -ErrorAction SilentlyContinue
    }
}

function New-SmokeVm {
    param(
        [Parameter(Mandatory)] [string] $VmName,
        [Parameter(Mandatory)] [string] $Work,
        [Parameter(Mandatory)] [string] $OutputIso,
        [bool] $AttachNicAtCreate,
        [bool] $OnlineOobe,
        [bool] $PlanRequiresNetwork,
        [switch] $ReuseVm
    )
    Enable-VMEventing -Force -ErrorAction SilentlyContinue

    $vhdx = Join-Path $Work 'smoke.vhdx'
    $existing = Get-VM -Name $VmName -ErrorAction SilentlyContinue
    if ($ReuseVm) {
        if (-not $existing) { throw "ReuseVm: VM '$VmName' not found" }
        Write-SmokeHostLine -Name "Reusing existing VM $VmName (state=$($existing.State))…" -Activity vm
        # ponytail: IC time sync off — same ceiling/upgrade as fresh VM path below.
        Disable-VMIntegrationService -VMName $VmName -Name 'Time Synchronization' -ErrorAction SilentlyContinue
        try {
            $reuseNic = Get-VMNetworkAdapter -VMName $VmName -ErrorAction Stop | Select-Object -First 1
            $script:SmokeNicConnected = -not [string]::IsNullOrWhiteSpace([string]$reuseNic.SwitchName)
        }
        catch { $null = $_ }
        if ($AttachNicAtCreate -and -not $script:SmokeNicConnected) {
            Connect-VMNetworkAdapter -VMName $VmName -Name 'Network Adapter' -SwitchName 'Default Switch'
            $script:SmokeNicConnected = $true
            Write-SmokeHostLine -Name 'Attached Default Switch before Start-VM (OnlineOobe or plan requiresNetwork).' -Activity vm
        }
        elseif (-not $AttachNicAtCreate -and $script:SmokeNicConnected) {
            Disconnect-VMNetworkAdapter -VMName $VmName -Name 'Network Adapter' -ErrorAction SilentlyContinue
            $script:SmokeNicConnected = $false
            Write-SmokeHostLine -Name 'Offline OOBE: disconnected Default Switch before Start-VM (defer).' -Activity vm
        }
        if ($existing.State -eq 'Off') {
            Start-VM -Name $VmName
        }
        return [bool]$script:SmokeNicConnected
    }

    Write-SmokeHostLine -Name "Preparing VM $VmName…" -Activity vm
    # Soft-guard: do not Remove-VM / rewrite out.iso while another Smoke wait loop is live.
    if ($existing) {
        Stop-SmokeVmGuest -Name $VmName
        Get-VMSnapshot -VMName $VmName -ErrorAction SilentlyContinue | Remove-VMSnapshot -ErrorAction SilentlyContinue
        Remove-VM -Name $VmName -Force
    }
    # Dynamic VHD may be renamed by Hyper-V; clear any smoke*.vhdx under Work.
    Get-ChildItem -LiteralPath $Work -Filter 'smoke*.vhdx' -ErrorAction SilentlyContinue |
        Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem -LiteralPath $Work -Filter 'smoke_*.avhdx' -ErrorAction SilentlyContinue |
        Remove-Item -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $vhdx) { Remove-Item -LiteralPath $vhdx -Force }

    # ponytail: Secure Boot off + no vTPM — ceiling: Start-VM hangs with vTPM on this host.
    # Upgrade: re-enable Gen2 Secure Boot + vTPM when this host starts those VMs reliably.
    # WinPE apply stamps LabConfig on the applied-image SYSTEM hive.
    New-VHD -Path $vhdx -SizeBytes 64GB -Dynamic | Out-Null
    New-VM -Name $VmName -Generation 2 -VHDPath $vhdx | Out-Null
    # 8GB is apply/OOBE headroom; 4GB is only the Win11 floor. Not a #118 acceptance bar.
    Set-VMMemory -VMName $VmName -DynamicMemoryEnabled $false -StartupBytes (Get-SmokeVmStartupBytes)
    Set-VM -Name $VmName -AutomaticCheckpointsEnabled $false
    Set-VMFirmware -VMName $VmName -EnableSecureBoot Off
    Set-VMProcessor -VMName $VmName -Count 4
    # Guest NAT: Offline OOBE defers Connect unless plan requiresNetwork (FirstLogon outbound).
    $switch = Get-VMSwitch -Name 'Default Switch' -ErrorAction SilentlyContinue
    if (-not $switch) {
        throw "Hyper-V 'Default Switch' not found — needed for guest network (winget prove-out)."
    }
    if ($AttachNicAtCreate) {
        Connect-VMNetworkAdapter -VMName $VmName -Name 'Network Adapter' -SwitchName 'Default Switch'
        $script:SmokeNicConnected = $true
        $why = if ($OnlineOobe) { 'OnlineOobe' } elseif ($PlanRequiresNetwork) { 'plan requiresNetwork' } else { 'policy' }
        Write-SmokeHostLine -Name "Default Switch attached before Start-VM ($why). HideWireless still skips wifi OOBE." -Activity vm
    }
    else {
        Write-SmokeHostLine -Name 'Offline OOBE: Network Adapter left disconnected until Supervisor.' -Activity vm
        $script:SmokeNicConnected = $false
    }
    # DVD boot from applied ISO
    $dvd = Get-VMDvdDrive -VMName $VmName -ErrorAction SilentlyContinue
    if (-not $dvd) {
        Add-VMDvdDrive -VMName $VmName -Path $OutputIso
    }
    else {
        Set-VMDvdDrive -VMName $VmName -Path $OutputIso
    }
    # Boot from DVD first (empty VHD otherwise triggers "Press any key to boot from CD…").
    $hddDev = Get-VMHardDiskDrive -VMName $VmName | Select-Object -First 1
    $dvdDev = Get-VMDvdDrive -VMName $VmName
    Set-VMFirmware -VMName $VmName -BootOrder $dvdDev, $hddDev

    # Heartbeat stays on (guest-up / stall). Guest Services (Copy-VMFile) and COM/serial are not OOBE channels.
    # ponytail: IC time sync off — ceiling: host clock jumps blow wall-facing settle; upgrade: re-enable when maintainer clock is trusted.
    Disable-VMIntegrationService -VMName $VmName -Name 'Time Synchronization'

    # Hyper-V media ACL (SPLASH spike)
    $aclRule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        'NT VIRTUAL MACHINE\Virtual Machines', 'Read', 'Allow')
    foreach ($media in @($OutputIso, $vhdx)) {
        if (-not (Test-Path -LiteralPath $media)) { continue }
        $acl = Get-Acl -LiteralPath $media
        $acl.AddAccessRule($aclRule)
        Set-Acl -LiteralPath $media -AclObject $acl
    }

    Start-VM -Name $VmName
    return [bool]$script:SmokeNicConnected
}

function Test-GuestWindowsHeartbeat {
    param([Parameter(Mandatory)] [string] $VmName)
    try {
        $hb = Get-VMIntegrationService -VMName $VmName |
            Where-Object { $_.Name -eq 'Heartbeat' } |
            Select-Object -First 1
        return [int]$hb.PrimaryOperationalStatus -eq 2
    }
    catch {
        return $false
    }
}

function Prefer-DiskBoot {
    param([Parameter(Mandatory)] [string] $VmName)
    # I/O only — Get-SmokeWaitTick decides prefer-hdd. Must not eject (0xc0000178 STATUS_NO_MEDIA).
    try {
        $hddDev = Get-VMHardDiskDrive -VMName $VmName | Select-Object -First 1
        $dvdDev = Get-VMDvdDrive -VMName $VmName
        if ($null -eq $hddDev) { return }
        if ($null -ne $dvdDev) {
            Set-VMFirmware -VMName $VmName -BootOrder $hddDev, $dvdDev
        }
        else {
            Set-VMFirmware -VMName $VmName -BootOrder $hddDev
        }
        $script:DiskBootPreferred = $true
        Write-SmokeHostLine -Name 'Preferred HDD boot (install DVD attached until Windows heartbeat).' -Activity wait
    }
    catch {
        Write-Warning "Could not prefer disk boot: $($_.Exception.Message)"
    }
}

function Dismount-InstallDvdWhenWindowsBoots {
    param([Parameter(Mandatory)] [string] $VmName)
    try {
        $dvdDev = Get-VMDvdDrive -VMName $VmName
        if ($null -ne $dvdDev -and -not [string]::IsNullOrWhiteSpace([string]$dvdDev.Path)) {
            Set-VMDvdDrive -VMName $VmName -Path $null
            Write-SmokeHostLine -Name 'Ejected install DVD after Windows heartbeat.' -Activity wait
        }
        $script:DvdEjected = $true
    }
    catch {
        Write-Warning "Could not eject install DVD: $($_.Exception.Message)"
    }
}

function Send-VmBootNudge {
    param([Parameter(Mandatory)] [string] $VmName)
    # Gen2 + empty VHD often sits on "Press any key to boot from CD or DVD…"
    try {
        $vmCs = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$VmName'" -ErrorAction Stop
        $kb = Get-CimAssociatedInstance -InputObject $vmCs -ResultClassName Msvm_Keyboard -ErrorAction Stop | Select-Object -First 1
        if ($null -eq $kb) { return }
        foreach ($code in @(0x20, 0x0D)) {
            # 0x20 = VK_SPACE, 0x0D = VK_RETURN
            Invoke-CimMethod -InputObject $kb -MethodName PressKey -Arguments @{ keyCode = $code } | Out-Null
            Start-Sleep -Milliseconds 100
            Invoke-CimMethod -InputObject $kb -MethodName ReleaseKey -Arguments @{ keyCode = $code } | Out-Null
            Start-Sleep -Milliseconds 100
        }
        Write-SmokeHostLine -Name 'Sent Space/Enter to VM (DVD boot keypress).' -Activity wait
    }
    catch {
        Write-Warning "Could not send boot keypress to VM: $($_.Exception.Message)"
    }
}

function Get-SmokeVmLiveMetrics {
    param([Parameter(Mandatory)] [string] $VmName)
    $vm = Get-VM -Name $VmName
    $vmStateNow = [string]$vm.State
    $cpu = 0
    try { $cpu = [int]$vm.CPUUsage } catch { $cpu = 0 }
    $vhdBytes = 0
    try {
        $drive = Get-VMHardDiskDrive -VMName $VmName | Select-Object -First 1
        if ($drive) { $vhdBytes = [long](Get-VHD -Path $drive.Path).FileSize }
    }
    catch { $vhdBytes = 0 }
    $vhdHasImage = $vhdBytes -ge 1GB

    if ($vmStateNow -eq 'Running' -and $vhdBytes -lt 1GB) {
        if ($null -eq $script:emptyVhdSw) {
            $script:emptyVhdSw = [Diagnostics.Stopwatch]::StartNew()
        }
        elseif (-not $script:emptyVhdSw.IsRunning) {
            $script:emptyVhdSw.Start()
        }
    }
    else {
        if ($null -ne $script:emptyVhdSw -and $script:emptyVhdSw.IsRunning) {
            $script:emptyVhdSw.Stop()
        }
        if ($vhdBytes -ge 1GB) {
            $script:emptyVhdSw = $null
        }
    }
    $emptySecs = if ($null -ne $script:emptyVhdSw) { [int]$script:emptyVhdSw.Elapsed.TotalSeconds } else { 0 }
    $hb = Test-GuestWindowsHeartbeat -VmName $VmName
    # Trust Hyper-V over script sticky — operator may Disconnect mid-wait.
    $liveNic = Get-VMNetworkAdapter -VMName $VmName -Name 'Network Adapter' -ErrorAction SilentlyContinue
    $script:SmokeNicConnected = [bool]($liveNic -and -not [string]::IsNullOrWhiteSpace([string]$liveNic.SwitchName))
    return [pscustomobject]@{
        VmState      = $vmStateNow
        Cpu          = $cpu
        VhdBytes     = $vhdBytes
        VhdHasImage  = $vhdHasImage
        EmptySecs    = $emptySecs
        HeartbeatOk  = $hb
        NicConnected = [bool]$script:SmokeNicConnected
    }
}

function Initialize-SmokeWaitState {
    $script:emptyVhdSw = $null
    $script:DiskBootPreferred = $false
    $script:DvdEjected = $false
    $script:SmokeRunIdStamped = $false
    $script:GuestUpSticky = $false
    $script:GuestUpStickySw = $null
    $script:ConsecutiveHeartbeatOk = 0
    $script:LastProbeError = ''
    $script:LastHandoffIncomplete = $false
    $script:LastSupervisorRunning = $false
    $script:GuestEvidenceFingerprint = ''
    $script:LastGuestEvidenceFingerprint = ''
    $script:LastVmState = ''
    $script:SetupRebootCount = 0
    $script:HalfStallShot = $false
}

function Invoke-SmokeWaitTickAction {
    param(
        [Parameter(Mandatory)] $Tick,
        [Parameter(Mandatory)] $Metrics,
        [Parameter(Mandatory)] [string] $VmName,
        [PSCredential] $GuestCred,
        [Parameter(Mandatory)] [string] $RunId,
        [Parameter(Mandatory)] [int] $GuestUpSecs,
        [Parameter(Mandatory)] [Diagnostics.Stopwatch] $StallSw,
        [Parameter(Mandatory)] [Diagnostics.Stopwatch] $NudgeSw
    )
    if ($Tick.PreferDisk -eq 'keep-dvd') {
        Write-SmokeHostLine -Name 'Setup reboot before disk has an image — keeping install DVD attached.' -Activity wait
    }
    elseif ($Tick.PreferDisk -eq 'prefer-hdd') {
        Prefer-DiskBoot -VmName $VmName
    }
    if ($Tick.EjectDvd -eq 'eject' -and $script:DiskBootPreferred) {
        Dismount-InstallDvdWhenWindowsBoots -VmName $VmName
    }
    if ($Tick.StartVm) {
        Write-SmokeHostLine -Name $Tick.HostLine -Activity wait
        Start-VM -Name $VmName -ErrorAction SilentlyContinue
    }
    elseif ($Metrics.VmState -in @('Starting', 'Stopping')) {
        Write-SmokeHostLine -Name $Tick.HostLine -Activity wait
    }
    if ($Tick.RearmNudge) {
        $NudgeSw.Restart()
        Write-SmokeHostLine -Name 'Re-armed DVD boot nudge after Off→Running (DVD still first).' -Activity wait
    }
    if ($Tick.ExtendStall) { $StallSw.Restart() }
    if ($Tick.TryStamp) { Try-StampSmokeRunId -VmName $VmName -GuestCred $GuestCred -RunId $RunId }
    $script:LastVmState = $Metrics.VmState
    $script:SetupRebootCount = [int]$Tick.SetupRebootCount
    $script:LastGuestEvidenceFingerprint = [string]$Tick.LastFingerprint
    $wasGuestUpSticky = [bool]$script:GuestUpSticky
    $script:GuestUpSticky = [bool]$Tick.GuestUpSticky
    if (-not $wasGuestUpSticky -and $script:GuestUpSticky) {
        $script:GuestUpStickySw = [Diagnostics.Stopwatch]::StartNew()
        Write-SmokeHostLine -Name 'guest-up: stall only on Supervisor/evidence; CXH spinner ignored; NIC deferred past CXH' -Activity wait
    }
    $script:ConsecutiveHeartbeatOk = [int]$Tick.ConsecutiveHeartbeatOk
    if ($Tick.NicReconnect -eq 'connect') {
        try {
            Connect-VMNetworkAdapter -VMName $VmName -Name 'Network Adapter' -SwitchName 'Default Switch'
            $script:SmokeNicConnected = $true
            $why = if ($script:LastSupervisorRunning) { 'Supervisor sighted' } else { "guest-up+${GuestUpSecs}s" }
            Write-SmokeHostLine -Name "Offline OOBE: attached Default Switch ($why)." -Activity wait
        }
        catch {
            Write-Warning "Could not attach Default Switch yet: $($_.Exception.Message)"
        }
    }
}

function Initialize-SmokeEvidenceDirs {
    param([Parameter(Mandatory)] [string] $Work)
    $evidenceOut = Join-Path $Work 'smoke-evidence'
    $applyDir = Join-Path $evidenceOut 'apply'
    $guestDir = Join-Path $evidenceOut 'guest'
    if (Test-Path -LiteralPath $guestDir) {
        Remove-Item -LiteralPath $guestDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    New-Item -ItemType Directory -Force -Path $applyDir, $guestDir | Out-Null
    return [pscustomobject]@{ EvidenceOut = $evidenceOut; ApplyDir = $applyDir; GuestDir = $guestDir }
}

function Copy-SmokeApplyEvidenceInputs {
    param(
        [Parameter(Mandatory)] [string] $Work,
        [Parameter(Mandatory)] [string] $ApplyEvidencePath,
        [Parameter(Mandatory)] [string] $ApplyDir,
        [Parameter(Mandatory)] [string] $GuestDir
    )
    New-Item -ItemType Directory -Force -Path $ApplyDir, $GuestDir | Out-Null
    Copy-Item -LiteralPath $ApplyEvidencePath -Destination (Join-Path $ApplyDir 'evidence.json') -Force
    $applyExpected = Join-Path $Work 'expected-evidence.json'
    if (Test-Path -LiteralPath $applyExpected -PathType Leaf) {
        Copy-Item -LiteralPath $applyExpected -Destination (Join-Path $ApplyDir 'expected-evidence.json') -Force
    }
}

function Get-SmokeProfileExpectedGeoId {
    param($ProfileDoc)
    if ($null -ne $ProfileDoc -and $ProfileDoc.PSObject.Properties.Name -contains 'dma' `
            -and $null -ne $ProfileDoc.dma.settle -and $ProfileDoc.dma.settle.PSObject.Properties.Name -contains 'geoId') {
        return [int]$ProfileDoc.dma.settle.geoId
    }
    return 0
}

function Get-SmokeApplyManifestDigests {
    param(
        [Parameter(Mandatory)] [string] $ApplyEvidencePath,
        [Parameter(Mandatory)] [string] $Work,
        [Parameter(Mandatory)] [string] $OutputIso
    )
    $applyDoc = Get-Content -LiteralPath $ApplyEvidencePath -Raw -Encoding utf8 | ConvertFrom-Json
    $digestMap = @{}
    foreach ($p in @($applyDoc.digests.PSObject.Properties)) { $digestMap[[string]$p.Name] = [string]$p.Value }
    $packageStrict = $null
    if ($applyDoc.PSObject.Properties.Name -contains 'packageStrict') { $packageStrict = [bool]$applyDoc.packageStrict }
    $artifactRoot = (Resolve-Path $Work).Path
    $outputRelative = [IO.Path]::GetRelativePath($artifactRoot, (Resolve-Path $OutputIso).Path).Replace('\', '/')
    return [pscustomobject]@{
        Lane           = [string]$applyDoc.lane
        SourceSha      = if ($digestMap.ContainsKey('source.isoSha256')) { $digestMap['source.isoSha256'] } else { $null }
        SourceLength   = if ($digestMap.ContainsKey('source.isoLength')) { [long]$digestMap['source.isoLength'] } else { 0 }
        OutputSha      = if ($digestMap.ContainsKey('outputIso.sha256')) { $digestMap['outputIso.sha256'] } else { $null }
        PackageStrict  = $packageStrict
        OutputRelative = $outputRelative
    }
}
