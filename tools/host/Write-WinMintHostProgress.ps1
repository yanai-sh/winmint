#requires -Version 7.6
# Host progress presentation ($PSStyle + Write-Progress). Not an opcode kernel.
# apply-status.txt / smoke-status.json stay the files.

Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot '..\..\servicing\Write-ServicingProgress.ps1')

function Get-WinMintWatchConsoleWidth {
    try {
        $w = [Console]::WindowWidth
        if ($w -ge 40) { return [int]$w }
    }
    catch {
        Write-Debug "console width: $_"
    }
    return 100
}

function Format-WinMintWatchClip {
    param(
        [AllowEmptyString()]
        [string] $Text = '',
        [int] $MaxWidth = 0
    )
    # Clip (don’t mid-word wrap): long PackageName lines destroyed Watch readability.
    if ($MaxWidth -le 0) { $MaxWidth = Get-WinMintWatchConsoleWidth }
    if ($MaxWidth -lt 8) { return $Text }
    $plain = $Text -replace '\x1b\[[0-9;]*m', ''
    if ($plain.Length -le $MaxWidth) { return $Text }
    return ($plain.Substring(0, $MaxWidth - 1) + '…')
}

function Get-WinMintApplyHostFailure {
    param([Parameter(Mandatory)] [string] $WorkDirectory)
    $applyStatusPath = Join-Path $WorkDirectory 'apply-status.txt'
    if (-not (Test-Path -LiteralPath $applyStatusPath -PathType Leaf)) {
        return $null
    }
    $applyStatus = Get-Content -LiteralPath $applyStatusPath -Raw -Encoding utf8
    if ($applyStatus -notmatch 'stage=failed:') {
        return $null
    }
    $failureJson = Join-Path $WorkDirectory 'failure.json'
    if (Test-Path -LiteralPath $failureJson -PathType Leaf) {
        try {
            $failDoc = Get-Content -LiteralPath $failureJson -Raw -Encoding utf8 | ConvertFrom-Json
            if (-not [string]::IsNullOrWhiteSpace([string]$failDoc.message)) {
                $msg = [string]$failDoc.message
                $lock = Format-WinMintServicingLockFailure -Message $msg
                return $(if ($lock) { $lock } else { $msg })
            }
        }
        catch {
            Write-Verbose "failure.json unreadable: $($_.Exception.Message)"
        }
    }
    return 'Apply failed (apply-status)'
}

function Format-WinMintHostWatch {
    param(
        [string] $Title = '',
        [string] $Verdict = '',
        [string] $Phase = '',
        [string] $Leaf = '',
        [string] $LastHostLine = ''
    )
    # ponytail: ANSI via $PSStyle only (WT); PlainText / NO_COLOR strips for contracts & agents.
    $bold = $PSStyle.Bold
    $dim = $PSStyle.Foreground.BrightBlack
    $reset = $PSStyle.Reset
    $lbl = { param([string] $Name) "${dim}$($Name.PadRight(10))$reset" }
    $verdictColor = switch -Regex ($Verdict) {
        '^(done|green)$' { $PSStyle.Foreground.Green; break }
        '^(failed|fail)$' { $PSStyle.Foreground.Red; break }
        '^continue$' { $PSStyle.Foreground.Cyan; break }
        default { $PSStyle.Foreground.White }
    }
    $phaseColor = switch -Regex ($Phase) {
        '^(done|green|passed)$' { $PSStyle.Foreground.Green; break }
        '^(failed|fail)$' { $PSStyle.Foreground.Red; break }
        default { $PSStyle.Foreground.White }
    }
    $lines = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($Title)) {
        $lines.Add("${bold}${Title}${reset}")
    }
    $lines.Add('')
    if (-not [string]::IsNullOrWhiteSpace($Verdict)) {
        $lines.Add(("$( & $lbl 'verdict' )${verdictColor}${Verdict}${reset}"))
    }
    if (-not [string]::IsNullOrWhiteSpace($Phase)) {
        $lines.Add(("$( & $lbl 'phase' )${phaseColor}${Phase}${reset}"))
    }
    if (-not [string]::IsNullOrWhiteSpace($Leaf) -or -not [string]::IsNullOrWhiteSpace($LastHostLine)) {
        $lines.Add('')
    }
    if (-not [string]::IsNullOrWhiteSpace($Leaf)) {
        $lines.Add(("$( & $lbl 'leaf' )${Leaf}"))
    }
    $width = Get-WinMintWatchConsoleWidth
    # Label block is 10 chars + gap.
    $valueWidth = [Math]::Max(24, $width - 12)
    if (-not [string]::IsNullOrWhiteSpace($LastHostLine)) {
        $hostClip = Format-WinMintWatchClip -Text $LastHostLine -MaxWidth $valueWidth
        $lines.Add(("$( & $lbl 'host' )${hostClip}"))
    }
    return ($lines -join [Environment]::NewLine)
}

. (Join-Path $PSScriptRoot 'WinMintHostConsole.ps1')
