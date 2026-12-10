#requires -Version 7.6
Set-StrictMode -Version Latest

# PowerShell Direct guest evidence probe and smoke-run.id stamper.
# Dot-sourced by tools/vm/Invoke-Smoke.ps1 (depends on SmokeStatus.ps1 & SmokeVmLifecycle.ps1).

function Test-GuestEvidenceReady {
    param(
        [Parameter(Mandatory)] [string] $VmName,
        [PSCredential] $GuestCred,
        [Parameter(Mandatory)] [string] $GuestDir,
        [Parameter(Mandatory)] [string] $RunId,
        [bool] $ExpectNativePackageAudit = $false
    )
    # Reboot evidence is not terminal — keep waiting for resume → Complete (ticket 17).
    # Complete evidence alone is not terminal — require live explorer shell and no Supervisor process.
    try {
        # VMName parameter set has no SessionOption (ComputerName/Uri only) — including it
        # fails every PSD open with "Parameter set cannot be resolved".
        $sessionParams = @{
            VMName      = $VmName
            ErrorAction = 'Stop'
        }
        if ($null -ne $GuestCred) { $sessionParams['Credential'] = $GuestCred }
        $session = New-PSSession @sessionParams
        try {
            $remotePaths = @(Invoke-Command -Session $session -ScriptBlock {
                $dir = Join-Path $env:ProgramData 'WinMint\evidence'
                if (-not (Test-Path -LiteralPath $dir)) { return @() }
                Get-ChildItem -LiteralPath $dir -Filter 'evidence-*.json' -File |
                    ForEach-Object { $_.FullName }
            })
            foreach ($remote in $remotePaths) {
                if ([string]::IsNullOrWhiteSpace([string]$remote)) { continue }
                $leaf = Split-Path $remote -Leaf
                Copy-Item -FromSession $session -Path $remote -Destination (Join-Path $GuestDir $leaf) -Force
            }
            $selected = Select-WinMintGuestEvidencePath -Directory $GuestDir -RequiredSmokeRunId $RunId
            if (-not $selected) { return $false }

            $pulled = Get-Content -LiteralPath $selected -Raw -Encoding utf8 | ConvertFrom-Json
            $outcome = [string]$pulled.outcome

            $evRows = @(Get-WinMintGuestEvidenceRows -Directory $GuestDir -RequiredSmokeRunId $RunId)
            $newest = @($evRows | Sort-Object SortKey -Descending | Select-Object -First 1)
            if ($newest.Count -ge 1) {
                $script:GuestEvidenceFingerprint = "$($newest[0].SortKey):$($newest[0].Outcome)"
            }

            # Reboot needs no live shell probe — readiness alone is wait-reboot.
            if ($outcome -eq 'Reboot') {
                $script:LastProbeError = ''
                $script:LastHandoffIncomplete = $false
                $script:LastSupervisorRunning = $false
                if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $pulled `
                        -LiveShell '' -SupervisorRunning:$false -RequiredSmokeRunId $RunId) -ceq 'wait-reboot') {
                    Write-SmokeHostLine -Name 'Guest evidence outcome=Reboot — waiting for checkpoint resume…' -Activity wait
                }
                return $false
            }

            $live = Invoke-Command -Session $session -ScriptBlock {
                $shell = $null
                try {
                    $shell = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell -ErrorAction Stop).Shell
                }
                catch { $null = $_ }
                $supervisor = $false
                try {
                    $supervisor = @(Get-Process -Name 'Supervisor' -ErrorAction SilentlyContinue).Count -gt 0
                }
                catch { $null = $_ }
                $explorer = $false
                try {
                    $explorer = @(Get-Process -Name 'explorer' -ErrorAction SilentlyContinue).Count -gt 0
                }
                catch { $null = $_ }
                [pscustomobject]@{
                    Shell             = [string]$shell
                    SupervisorRunning = [bool]$supervisor
                    ExplorerRunning   = [bool]$explorer
                }
            }
            $script:LastProbeError = ''
            $script:LastSupervisorRunning = [bool]$live.SupervisorRunning

            if ($ExpectNativePackageAudit) {
                $nativeRemote = Invoke-Command -Session $session -ScriptBlock {
                    $p = Join-Path $env:ProgramData 'WinMint\evidence\native-packages.json'
                    if (Test-Path -LiteralPath $p) { $p } else { $null }
                }
                if ($nativeRemote) {
                    Copy-Item -FromSession $session -Path $nativeRemote -Destination (Join-Path $GuestDir 'native-packages.json') -Force
                }
            }

            $chromeRemote = Invoke-Command -Session $session -ScriptBlock {
                $p = Join-Path $env:ProgramData 'WinMint\shell-chrome.json'
                if (Test-Path -LiteralPath $p) { $p } else { $null }
            }
            if ($chromeRemote) {
                Copy-Item -FromSession $session -Path $chromeRemote -Destination (Join-Path $GuestDir 'shell-chrome.json') -Force
            }

            # Live quiet keys can lag RunOnce chrome re-stamp after Autologon re-entry.
            $snapLivePosture = {
                Invoke-Command -Session $session -ScriptBlock {
                    $adv = Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -ErrorAction SilentlyContinue
                    $search = Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Search' -ErrorAction SilentlyContinue
                    $spot = Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings' -ErrorAction SilentlyContinue
                    $geo = $null
                    try { $geo = (Get-WinHomeLocation).GeoId } catch { $null = $_ }
                    [pscustomobject]@{
                        Wallpaper             = [string](Get-ItemProperty 'HKCU:\Control Panel\Desktop' -ErrorAction SilentlyContinue).Wallpaper
                        SearchboxTaskbarMode  = [int]$(if ($null -ne $search.SearchboxTaskbarMode) { $search.SearchboxTaskbarMode } else { -1 })
                        SpotlightEnabledState = [int]$(if ($null -ne $spot.EnabledState) { $spot.EnabledState } else { -1 })
                        TaskbarDa             = [int]$(if ($null -ne $adv.TaskbarDa) { $adv.TaskbarDa } else { -1 })
                        TaskbarMn             = [int]$(if ($null -ne $adv.TaskbarMn) { $adv.TaskbarMn } else { -1 })
                        ShowTaskViewButton    = [int]$(if ($null -ne $adv.ShowTaskViewButton) { $adv.ShowTaskViewButton } else { -1 })
                        ShowCopilotButton     = [int]$(if ($null -ne $adv.ShowCopilotButton) { $adv.ShowCopilotButton } else { -1 })
                        GeoId                 = [int]$(if ($null -ne $geo) { $geo } else { -1 })
                        DevMode               = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -ErrorAction SilentlyContinue).AllowDevelopmentWithoutDevLicense
                        Sudo                  = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Sudo' -ErrorAction SilentlyContinue).Enabled
                        LongPaths             = [int](Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -ErrorAction SilentlyContinue).LongPathsEnabled
                    }
                }
            }
            $livePosture = & $snapLivePosture
            # Autologon RunOnce can lag explorer first-run (img19 / SearchboxTaskbarMode=2).
            $bloomLeaf = 'WinMint-Bloom.jpg'
            $liveChromeLagging = {
                param($p)
                $wall = [string]$p.Wallpaper
                $search = [int]$p.SearchboxTaskbarMode
                $quietMissing = @(
                    @('TaskbarMn', 'ShowTaskViewButton', 'ShowCopilotButton') |
                        Where-Object { [int]$p.$_ -lt 0 }
                )
                return ($wall -notlike "*$bloomLeaf") -or ($search -ne 0) -or ($quietMissing.Count -gt 0)
            }
            if (& $liveChromeLagging $livePosture) {
                Start-Sleep -Seconds 8
                $livePosture = & $snapLivePosture
            }
            if (& $liveChromeLagging $livePosture) {
                Start-Sleep -Seconds 12
                $livePosture = & $snapLivePosture
            }
            ($livePosture | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath (Join-Path $GuestDir 'live-posture.json') -Encoding utf8

            $packageEvidenceRemote = Invoke-Command -Session $session -ScriptBlock {
                $p = Join-Path $env:ProgramData 'WinMint\evidence\packages.evidence.json'
                if (Test-Path -LiteralPath $p) { $p } else { $null }
            }
            if ($packageEvidenceRemote) {
                Copy-Item -FromSession $session -Path $packageEvidenceRemote -Destination (Join-Path $GuestDir 'packages.evidence.json') -Force
            }

            # Snap → readiness; PS Direct only materializes the snap above.
            $readiness = Get-WinMintGuestHandoffReadiness -EvidenceDoc $pulled `
                -LiveShell ([string]$live.Shell) -SupervisorRunning:$live.SupervisorRunning `
                -RequiredSmokeRunId $RunId -ExplorerRunning $live.ExplorerRunning
            if ($readiness -eq 'wait-handoff') {
                $script:LastHandoffIncomplete = ($outcome -eq 'Complete')
                if ($outcome -eq 'Complete') {
                    Write-SmokeHostLine -Name ("Guest evidence Complete but handoff not verified " +
                        "(shell='$($live.Shell)' supervisor=$($live.SupervisorRunning) explorer=$($live.ExplorerRunning)) — waiting…") -Activity wait
                }
                return $false
            }
            $script:LastHandoffIncomplete = $false
            if ($readiness -notin @('ready', 'failed')) {
                return $false
            }

            if ($live.Shell) {
                Set-Content -LiteralPath (Join-Path $GuestDir 'winlogon-shell.txt') -Value ([string]$live.Shell).Trim() -Encoding utf8
            }
            return $true
        }
        finally {
            Remove-PSSession $session -ErrorAction SilentlyContinue
        }
    }
    catch {
        # PS Direct unavailable until guest is up / integration services ready
        $script:LastProbeError = [string]$_.Exception.Message
        $script:LastSupervisorRunning = $false
    }
    return $false
}

function Try-StampSmokeRunId {
    param(
        [Parameter(Mandatory)] [string] $VmName,
        [PSCredential] $GuestCred,
        [Parameter(Mandatory)] [string] $RunId
    )
    if ($script:SmokeRunIdStamped) { return }
    try {
        # VMName set: Credential + VMName only — no SessionOption (see evidence-pull PSD above).
        $sessionParams = @{
            VMName      = $VmName
            ErrorAction = 'Stop'
        }
        if ($null -ne $GuestCred) { $sessionParams['Credential'] = $GuestCred }
        $stampSession = New-PSSession @sessionParams
        try {
            # Ship the host helper into the guest session (5.1-safe WriteAllText).
            $stampFn = ${function:Write-SmokeRunIdFile}.ToString()
            Invoke-Command -Session $stampSession -ScriptBlock {
                ${function:Write-SmokeRunIdFile} = $Using:stampFn
                Write-SmokeRunIdFile -Path (Join-Path (Join-Path $env:ProgramData 'WinMint') 'smoke-run.id') -RunId $Using:RunId
            }
            $script:SmokeRunIdStamped = $true
            Write-SmokeHostLine -Name "Stamped guest smoke-run.id=$RunId" -Activity wait
        }
        finally {
            Remove-PSSession $stampSession -ErrorAction SilentlyContinue
        }
    }
    catch {
        Write-Warning "Could not stamp guest smoke-run.id yet: $($_.Exception.Message)"
    }
}
