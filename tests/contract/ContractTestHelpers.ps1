#requires -Version 7.6
Set-StrictMode -Version Latest

function Assert-Throws {
    param(
        [Parameter(Mandatory)] [scriptblock] $Action,
        [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string] $ExpectedPattern,
        [Parameter(Mandatory)] [string] $Case
    )
    $threw = $false
    $message = ''
    try {
        & $Action | Out-Null
    }
    catch {
        $threw = $true
        $message = [string]$_.Exception.Message
    }
    if (-not $threw) {
        throw "${Case}: expected exception matching '$ExpectedPattern', but no exception was thrown"
    }
    if ($message -notmatch $ExpectedPattern) {
        throw "${Case}: expected error matching '$ExpectedPattern', got '$message'"
    }
}

function Assert-True {
    param(
        [bool] $Condition,
        [Parameter(Mandatory)] [string] $Message
    )
    if (-not $Condition) {
        throw $Message
    }
}

function Assert-False {
    param(
        [bool] $Condition,
        [Parameter(Mandatory)] [string] $Message
    )
    if ($Condition) {
        throw $Message
    }
}

function Assert-Contains {
    param(
        [AllowEmptyString()] [string] $Text,
        [Parameter(Mandatory)] [string] $Needle,
        [Parameter(Mandatory)] [string] $Message
    )
    if ($null -eq $Text -or $Text.IndexOf($Needle, [StringComparison]::Ordinal) -lt 0) {
        throw "$Message (missing '$Needle')"
    }
}

function Assert-Matches {
    param(
        [AllowEmptyString()] [string] $Text,
        [Parameter(Mandatory)] [string] $Pattern,
        [Parameter(Mandatory)] [string] $Message
    )
    if ($null -eq $Text -or $Text -notmatch $Pattern) {
        throw "$Message (did not match '$Pattern')"
    }
}

function Copy-Tree {
    param(
        [Parameter(Mandatory)] [string] $Source,
        [Parameter(Mandatory)] [string] $Destination
    )
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Copy-Item -Path (Join-Path $Source '*') -Destination $Destination -Recurse -Force
}

function Read-RepoText {
    param(
        [Parameter(Mandatory)] [string] $RelativePath,
        [string] $RepoRoot = ''
    )
    $root = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    }
    else {
        $RepoRoot
    }
    $fullPath = Join-Path $root $RelativePath
    return (Get-Content -LiteralPath $fullPath -Raw -Encoding utf8)
}

function New-ContractTempDir {
    param(
        [string] $Prefix = 'winmint-contract'
    )
    $dir = Join-Path ([IO.Path]::GetTempPath()) ("$Prefix-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    return $dir
}
