#requires -Version 7.6
Set-StrictMode -Version Latest

# Shared resilient BITS download helper for servicing kernels (Catalog LCUs, Surface MSIs).
# Zero dependencies on tools/host/**. Never writes to the success stream unless -OnLog does.

function Write-WinMintBitsLog {
    param(
        [Parameter(Mandatory)] [string] $Message,
        [scriptblock] $OnLog
    )
    if ($OnLog) {
        & $OnLog $Message
    }
    else {
        Write-Host $Message
    }
}

function Invoke-WinMintBitsDownload {
    <#
    .SYNOPSIS
      Download a file via bitsadmin.exe with foreground priority, state polling,
      SUSPENDED resume, optional timeout, and retry with cleanup on failure.
    #>
    param(
        [Parameter(Mandatory)] [string] $Uri,
        [Parameter(Mandatory)] [string] $Destination,
        [string] $JobPrefix = 'WinMintDownload-',
        [string] $Label = 'BITS',
        [int] $Attempts = 1,
        [int] $TimeoutMinutes = 0,
        [int] $PollSeconds = 15,
        [int] $TrailIntervalSeconds = 60,
        [int] $RetryDelaySeconds = 10,
        [scriptblock] $OnProgress,
        [scriptblock] $OnLog,
        [string] $BitsAdminPath = (Join-Path $env:SystemRoot 'System32\bitsadmin.exe')
    )
    if ($Attempts -lt 1) {
        throw "Attempts must be >= 1 (got $Attempts)"
    }
    if (-not (Test-Path -LiteralPath $BitsAdminPath -PathType Leaf)) {
        throw "bitsadmin.exe missing; cannot BITS-fetch ($Label): $BitsAdminPath"
    }
    $dir = Split-Path -Parent $Destination
    if (-not [string]::IsNullOrWhiteSpace($dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    $leaf = Split-Path -Leaf $Destination

    $lastErr = $null
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        if (Test-Path -LiteralPath $Destination) {
            Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
        }
        $job = $JobPrefix + [guid]::NewGuid().ToString('N').Substring(0, 8)
        $attemptSuffix = if ($Attempts -gt 1) { " (attempt $attempt/$Attempts)" } else { '' }
        Write-WinMintBitsLog -Message "$Label start $leaf$attemptSuffix" -OnLog $OnLog
        try {
            & $BitsAdminPath /create /download $job | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "BITS /create failed ($LASTEXITCODE)" }
            & $BitsAdminPath /addfile $job $Uri $Destination | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "BITS /addfile failed ($LASTEXITCODE): $Uri" }
            & $BitsAdminPath /setpriority $job FOREGROUND | Out-Null
            & $BitsAdminPath /resume $job | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "BITS /resume failed ($LASTEXITCODE): $Uri" }

            $wait = [Diagnostics.Stopwatch]::StartNew()
            $lastTrail = $null
            $trailBeat = [Diagnostics.Stopwatch]::StartNew()
            while ($true) {
                $lines = @(
                    & $BitsAdminPath /rawreturn /getstate $job 2>&1 |
                        ForEach-Object { "$_".Trim() } |
                        Where-Object { $_ }
                )
                if ($LASTEXITCODE -ne 0) {
                    throw "BITS /getstate failed ($LASTEXITCODE): $($lines -join ' ')"
                }
                $state = if ($lines.Count) { [string]$lines[-1] } else { 'UNKNOWN' }
                $mb = 0
                if (Test-Path -LiteralPath $Destination) {
                    $mb = [math]::Round((Get-Item -LiteralPath $Destination).Length / 1MB)
                }
                $status = "$Label $state ${mb}MB $leaf ($([int]$wait.Elapsed.TotalSeconds)s)"
                if ($OnProgress) {
                    & $OnProgress $status
                }
                if ($state -ne $lastTrail -or $trailBeat.Elapsed.TotalSeconds -ge $TrailIntervalSeconds) {
                    Write-WinMintBitsLog -Message $status -OnLog $OnLog
                    $lastTrail = $state
                    $trailBeat.Restart()
                }
                if ($state -eq 'TRANSFERRED') { break }
                if ($state -in @('ERROR', 'CANCELLED', 'ACKNOWLEDGED')) {
                    throw "BITS $state : $Uri"
                }
                if ($state -eq 'SUSPENDED') {
                    & $BitsAdminPath /resume $job | Out-Null
                }
                if ($TimeoutMinutes -gt 0 -and $wait.Elapsed.TotalMinutes -ge $TimeoutMinutes) {
                    throw "BITS timed out after $TimeoutMinutes minutes: $Uri"
                }
                Start-Sleep -Seconds $PollSeconds
            }

            & $BitsAdminPath /complete $job | Out-Null
            if (-not (Test-Path -LiteralPath $Destination -PathType Leaf)) {
                throw "BITS completed but file missing: $Destination"
            }
            Write-WinMintBitsLog -Message "$Label ok $leaf" -OnLog $OnLog
            return
        }
        catch {
            $lastErr = $_
            & $BitsAdminPath /cancel $job 2>$null | Out-Null
            if ($Attempts -eq 1) {
                throw
            }
            Write-WinMintBitsLog -Message "$Label fail attempt $attempt/$Attempts : $($_.Exception.Message)" -OnLog $OnLog
            if ($attempt -lt $Attempts) {
                Start-Sleep -Seconds $RetryDelaySeconds
            }
        }
    }
    throw "$Label download failed after $Attempts attempts: $lastErr"
}
