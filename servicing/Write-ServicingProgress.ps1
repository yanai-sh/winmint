#requires -Version 7.6
# Servicing-local progress, heartbeat, and DISM progress-bar filter ($PSStyle + Write-Progress).
# Not an opcode kernel. Self-contained within servicing/.

Set-StrictMode -Version Latest

$script:WinMintHostProgressId = 7391
$script:WinMintHostProgressReady = $false

function Test-WinMintHostProgressInteractive {
    try {
        return -not [Console]::IsOutputRedirected -and $Host.UI.SupportsVirtualTerminal
    }
    catch {
        return $false
    }
}

function Initialize-WinMintHostProgress {
    if ($script:WinMintHostProgressReady) { return }
    $script:WinMintHostProgressReady = $true
    try {
        $PSStyle.Progress.View = 'Minimal'
        if (Test-WinMintHostProgressInteractive) {
            $PSStyle.Progress.UseOSCIndicator = $true
        }
    }
    catch {
        Write-Debug "PSStyle.Progress: $_"
    }
}

function Test-WinMintDismProgressBarLine {
    # Allow empty: kernel tee can emit blank lines; Mandatory+ValidateNotNullOrEmpty would throw.
    param([string] $Line = '')
    if ([string]::IsNullOrEmpty($Line)) { return $false }
    return [bool]($Line -match '^\s*\[.*\d+\.\d+%\s*\]')
}

function Write-WinMintHostHeartbeat {
    param(
        [Parameter(Mandatory)] [string] $Opcode,
        [Parameter(Mandatory)] [int] $ElapsedSeconds,
        [IO.TextWriter] $LogWriter = $null,
        [string] $Activity = 'Apply'
    )
    Initialize-WinMintHostProgress
    $text = "$Opcode running ${ElapsedSeconds}s"
    if ($null -ne $LogWriter) {
        $LogWriter.WriteLine($text)
    }
    Write-Host $text
    Write-WinMintHostProgress -Activity $Activity -Status $text
}

function Write-WinMintHostPhase {
    param(
        [Parameter(Mandatory)] [string] $Lane,
        [Parameter(Mandatory)] [string] $Name,
        [int] $Index = 0,
        [int] $Count = 0,
        [string] $Outcome = '',
        [int] $DurationMs = -1
    )
    Initialize-WinMintHostProgress
    $bold = $PSStyle.Bold
    $reset = $PSStyle.Reset
    $accent = $PSStyle.Foreground.Cyan
    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add("${bold}${accent}$Lane${reset}")
    if ($Count -gt 0 -and $Index -gt 0) {
        $parts.Add(('{0}/{1}' -f $Index, $Count))
    }
    $parts.Add($Name)
    if (-not [string]::IsNullOrWhiteSpace($Outcome)) {
        $color = if ($Outcome -eq 'ok') { $PSStyle.Foreground.Green } else { $PSStyle.Foreground.Red }
        $parts.Add("${color}$Outcome${reset}")
    }
    if ($DurationMs -ge 0) {
        $parts.Add(('{0:n1}s' -f ($DurationMs / 1000.0)))
    }
    Write-Host ($parts -join '  ')
}

function Write-WinMintHostProgress {
    param(
        [Parameter(Mandatory)] [string] $Activity,
        [string] $Status = '',
        [int] $PercentComplete = -1,
        [switch] $Completed
    )
    Initialize-WinMintHostProgress
    if ($Completed) {
        Write-Progress -Id $script:WinMintHostProgressId -Activity $Activity -Completed
        return
    }
    $progress = @{
        Id       = $script:WinMintHostProgressId
        Activity = $Activity
    }
    if (-not [string]::IsNullOrWhiteSpace($Status)) {
        $progress.Status = $Status
    }
    if ($PercentComplete -ge 0) {
        $pct = [Math]::Min(100, [Math]::Max(0, $PercentComplete))
        $progress.PercentComplete = $pct
    }
    Write-Progress @progress
}

function Format-WinMintServicingLockFailure {
    param([string] $Message)
    if ([string]::IsNullOrWhiteSpace($Message)) { return $null }
    if ($Message -notmatch '(?i)servicing already active') { return $null }
    return 'servicing already active — another Apply holds the ImageServicing lock; wait or just discard-stale-mount'
}

function Invoke-WinMintLoggedKernel {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [hashtable] $Parameters,
        [Parameter(Mandatory)] [string] $LogFile,
        [Parameter(Mandatory)] [string] $Opcode,
        [int] $QuietSeconds = 20
    )
    # Parent writes the stage log so a silent kernel still gets a line every QuietSeconds.
    $bag = [hashtable]::Synchronized(@{ Exit = 0 })
    $ps = [powershell]::Create()
    $out = [System.Management.Automation.PSDataCollection[psobject]]::new()
    $writer = [IO.StreamWriter]::new($LogFile, $false, [Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true
    $null = $ps.AddScript({
            param($KernelPath, $Bound, $Bag)
            $ErrorActionPreference = 'Stop'
            & $KernelPath @Bound *>&1
            $Bag.Exit = $LASTEXITCODE
        }).AddArgument($Path).AddArgument($Parameters).AddArgument($bag)
    $phase = [Diagnostics.Stopwatch]::StartNew()
    $quiet = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $ps.BeginInvoke(
            ([System.Management.Automation.PSDataCollection[psobject]]::new()),
            $out)
        while (-not $handle.IsCompleted) {
            foreach ($item in @($out.ReadAll())) {
                $text = if ($null -eq $item) { '' } else { [string]$item }
                if (-not (Test-WinMintDismProgressBarLine -Line $text)) {
                    $writer.WriteLine($text)
                    Write-Host $text
                }
                $quiet.Restart()
            }
            if ($quiet.Elapsed.TotalSeconds -ge $QuietSeconds) {
                # Heartbeat → stage .log + console. Not apply-events.jsonl.
                Write-WinMintHostHeartbeat -Opcode $Opcode -ElapsedSeconds ([int]$phase.Elapsed.TotalSeconds) -LogWriter $writer
                $quiet.Restart()
            }
            $null = $handle.AsyncWaitHandle.WaitOne(1000)
        }
        foreach ($item in @($out.ReadAll())) {
            $text = if ($null -eq $item) { '' } else { [string]$item }
            if (-not (Test-WinMintDismProgressBarLine -Line $text)) {
                $writer.WriteLine($text)
                Write-Host $text
            }
        }
        $null = $ps.EndInvoke($handle)
    }
    finally {
        $writer.Dispose()
        $ps.Dispose()
        $out.Dispose()
    }
    $global:LASTEXITCODE = [int]$bag.Exit
}

function Get-WinMintHeartbeatSha256 {
    param([Parameter(Mandatory)] [string] $Path)
    $workDir = Get-Variable -Name WorkDirectory -ValueOnly -ErrorAction SilentlyContinue
    $sha256 = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $buffer = New-Object byte[] (8MB)
        $total = $stream.Length
        if ($total -le 0) { throw "quality hash empty: $Path" }
        $done = [int64]0
        $mark = [int64]256MB
        $sum0 = ("quality hash 0% 0/{0:n0} MB" -f ($total / 1MB))
        Write-Output $sum0
        if ((Get-Command Write-WinMintApplyEvent -ErrorAction SilentlyContinue) -and $workDir) {
            Write-WinMintApplyEvent -Path (Join-Path $workDir 'apply-events.jsonl') -Kind 'proof' `
                -Opcode 'AddQualityUpdates' -Label 'quality-hash' -Percent 0 -Summary $sum0
        }
        Write-WinMintHostProgress -Activity 'quality hash' -Status ("0/{0:n0} MB" -f ($total / 1MB)) -PercentComplete 0
        while (($n = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $null = $sha256.TransformBlock($buffer, 0, $n, $null, 0)
            $done += $n
            if ($done -ge $mark -or $done -eq $total) {
                $pct = [math]::Floor(100.0 * $done / $total)
                $sum = ("quality hash {0}% {1:n0}/{2:n0} MB" -f $pct, ($done / 1MB), ($total / 1MB))
                Write-Output $sum
                if ((Get-Command Write-WinMintApplyEvent -ErrorAction SilentlyContinue) -and $workDir) {
                    Write-WinMintApplyEvent -Path (Join-Path $workDir 'apply-events.jsonl') -Kind 'proof' `
                        -Opcode 'AddQualityUpdates' -Label 'quality-hash' -Percent $pct -Summary $sum
                }
                Write-WinMintHostProgress -Activity 'quality hash' -Status ("{0:n0}/{1:n0} MB" -f ($done / 1MB), ($total / 1MB)) -PercentComplete ([int]$pct)
                while ($mark -le $done) { $mark += 256MB }
            }
        }
        $empty = New-Object byte[] 0
        $null = $sha256.TransformFinalBlock($empty, 0, 0)
        Write-WinMintHostProgress -Activity 'quality hash' -Completed
        return ([BitConverter]::ToString($sha256.Hash)).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $stream.Dispose()
        $sha256.Dispose()
    }
}
