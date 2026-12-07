#requires -Version 7.6
<#
.SYNOPSIS
  Walks the maintainer through Gate B compilation and host assertions.
.NOTES
  Stores answers in .scratch/primary-gate.env. Run elevated to execute the
  Gate B recipes and read their exit codes. The walkthrough stops at the Output ISO.
#>
[CmdletBinding()]
param(
    [string] $EnvFile
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $repoRoot

if (-not $EnvFile) { $EnvFile = Join-Path $repoRoot '.scratch\primary-gate.env' }

$TotalStages = 5
$script:StageIndex = 0
$script:Answers = [ordered]@{}

function Test-Elevated {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]::new($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Import-Answer {
    if (-not (Test-Path -LiteralPath $EnvFile)) { return }
    foreach ($line in Get-Content -LiteralPath $EnvFile) {
        if ($line -match '^\s*([A-Z_][A-Z0-9_]*)=(.*)$') {
            $script:Answers[$Matches[1]] = $Matches[2]
        }
    }
}

function Save-Answer {
    param([Parameter(Mandatory)][string] $Key, [string] $Value)
    $script:Answers[$Key] = $Value
    $dir = Split-Path -Parent $EnvFile
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $lines = foreach ($k in $script:Answers.Keys) { "$k=$($script:Answers[$k])" }
    Set-Content -LiteralPath $EnvFile -Value $lines -Encoding utf8NoBOM
    Write-Host "  + saved $Key -> $EnvFile" -ForegroundColor Green
}

function Show-Stage {
    param([Parameter(Mandatory)][string] $Name)
    if (-not [Console]::IsOutputRedirected) { Clear-Host }
    $script:StageIndex++
    Write-Host ''
    Write-Host "> Stage $script:StageIndex/$TotalStages - $Name" -ForegroundColor Blue
    Write-Host ''
}

function Write-Say { param([string] $Text) Write-Host "  $Text" }
function Write-Step { param([string] $Text) Write-Host "  * $Text" -ForegroundColor Cyan }
function Write-Note { param([string] $Text) Write-Host "  $Text" -ForegroundColor DarkGray }
function Write-Warn { param([string] $Text) Write-Host "  ! $Text" -ForegroundColor Yellow }
function Write-Good { param([string] $Text) Write-Host "  + $Text" -ForegroundColor Green }

function Wait-Human {
    param([string] $Message = 'Press Enter to continue')
    Write-Host "  $Message " -ForegroundColor DarkGray -NoNewline
    [void](Read-Host)
}

function Confirm-Yes {
    param([Parameter(Mandatory)][string] $Question)
    Write-Host "  ? $Question [y/N] " -ForegroundColor Yellow -NoNewline
    return ((Read-Host) -match '^\s*[Yy]')
}

function Read-Answer {
    param([Parameter(Mandatory)][string] $Key, [Parameter(Mandatory)][string] $Prompt)
    $current = if ($script:Answers.Contains($Key)) { $script:Answers[$Key] } else { '' }
    if ($current) {
        Write-Host "  $Prompt " -NoNewline
        Write-Host "[Enter keeps $current] " -ForegroundColor DarkGray -NoNewline
    }
    else {
        Write-Host "  $Prompt " -NoNewline
    }
    $answer = Read-Host
    if (-not $answer -and $current) { $answer = $current }
    return $answer
}

function Get-JsonValue {
    param($Object, [Parameter(Mandatory)][string] $Name)
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($property) { return $property.Value }
    return $null
}

# Invoke-Gate — run a just recipe when elevated (exit code is the verdict), or
# print it and fall back to the operator's word when not.
function Invoke-Gate {
    param(
        [Parameter(Mandatory)][string[]] $JustArgs,
        [Parameter(Mandatory)][string] $ConfirmQuestion
    )
    $rendered = 'just ' + (($JustArgs | ForEach-Object { if ($_ -match '\s') { """$_""" } else { $_ } }) -join ' ')
    Write-Step $rendered
    if (-not (Test-Elevated)) {
        Write-Warn 'This shell is not elevated - run that in an elevated pwsh.'
        return (Confirm-Yes $ConfirmQuestion)
    }
    if (-not (Get-Command just -ErrorAction SilentlyContinue)) {
        Write-Warn 'just is not on PATH (winget install Casey.Just) - run it yourself.'
        return (Confirm-Yes $ConfirmQuestion)
    }
    & just @JustArgs
    $code = $LASTEXITCODE
    if ($code -eq 0) { return $true }
    Write-Warn "exit code $code"
    return $false
}

Import-Answer

# ── Banner ──────────────────────────────────────────────────────────────────
if (-not [Console]::IsOutputRedirected) { Clear-Host }
Write-Host ''
Write-Host '  WinMint Gate B compile' -ForegroundColor Blue
Write-Host "  $TotalStages stages" -ForegroundColor DarkGray
Write-Host ''
Write-Warn 'The Output ISO is unstable. This walkthrough stops before any USB write.'
Write-Note 'Live posture on an already-installed PC is post-install/Apply-LivePosture.ps1.'
Write-Note "Stop any time with Ctrl-C - answers so far are kept in $EnvFile."
if (Test-Elevated) {
    Write-Good 'Elevated - the wizard will run the gate and read its exit code.'
}
else {
    Write-Warn 'Not elevated - you will run the gate yourself and report the result.'
}
Wait-Human 'Ready to start?'

# ── Stage 1: Unstable ISO ───────────────────────────────────────────────────
Show-Stage 'Unstable ISO'
Write-Warn 'The Output ISO is unstable. Do not write it to USB. Do not boot it. Do not install from it.'
Write-Say 'This walkthrough can still compile Gate B evidence. It stops before any USB write.'
if (-not (Confirm-Yes 'Continue the Gate B compile anyway?')) {
    Write-Warn 'Stopped.'
    exit 1
}

# ── Stage 2: Password file ──────────────────────────────────────────────────
Show-Stage 'Password file'
$passwordPath = Join-Path $repoRoot '.scratch\sl7.password'
Write-Say 'samples/sl7.profile.json expects account.passwordPath to resolve to'
Write-Say '  .scratch/sl7.password'
Write-Say "(WinMint never prints or logs this file's contents.)"
if (-not (Test-Path -LiteralPath $passwordPath -PathType Leaf)) {
    Write-Warn '.scratch/sl7.password not found.'
    Write-Step "Create it: Set-Content -LiteralPath '$passwordPath' -Value 'yourpassword' -NoNewline"
    Wait-Human 'Press Enter once the file exists'
}
if (Test-Path -LiteralPath $passwordPath -PathType Leaf) {
    Write-Good '.scratch/sl7.password exists'
}
else {
    Write-Warn 'still missing - the build will fail without it. Continuing anyway.'
}

# ── Stage 3: Source ISO ─────────────────────────────────────────────────────
Show-Stage 'Source ISO'
Write-Say 'Point at the official Microsoft Source ISO for this build (ADR-001 - WinMint'
Write-Say 'never downloads or redistributes Windows media).'
$sourceIso = Read-Answer 'SOURCE_ISO' 'Path to Source ISO:'
Save-Answer 'SOURCE_ISO' $sourceIso
if ($sourceIso -and (Test-Path -LiteralPath $sourceIso -PathType Leaf)) {
    Write-Good "found: $sourceIso"
}
else {
    Write-Warn 'That path does not resolve - fix it before Gate B.'
}

# ── Stage 4: Gate B build (one Release + package-strict Apply) ─────────
Show-Stage 'Gate B build'
Write-Say 'Build the Release image with strict package settings.'
$gateWork = Read-Answer 'GATE_WORK' 'Gate B workdir (Enter for the default):'
if (-not $gateWork) { $gateWork = Join-Path $env:LOCALAPPDATA 'WinMint\work\sl7-primary' }
Save-Answer 'GATE_WORK' $gateWork
Write-Note "Arguments are positional - 'just primary-gate ISO=... WORK=...' passes the"
Write-Note 'NAME= prefix through as part of the value and the run dies on a bad path.'
if (-not (Invoke-Gate -JustArgs @('primary-gate', $sourceIso, $gateWork) `
            -ConfirmQuestion 'Did that build finish without error?')) {
    Write-Warn 'The build failed. Fix the failure before retrying.'
    exit 1
}

Write-Say 'Run the Gate B assertion on the build evidence.'
if (-not (Invoke-Gate -JustArgs @('primary-gate-assert', $gateWork) `
            -ConfirmQuestion "Did it print 'Host Apply acceptance OK' and exit 0?")) {
    Write-Warn 'The Gate B assertion failed.'
    exit 1
}
Write-Good 'Gate B assert passed'

$outputIso = $null
$evidencePath = Join-Path $gateWork 'evidence.json'
if (Test-Path -LiteralPath $evidencePath -PathType Leaf) {
    $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
    $outputIso = Get-JsonValue $evidence 'outputIsoPath'
}
if (-not $outputIso -or -not (Test-Path -LiteralPath $outputIso -PathType Leaf)) {
    $newest = Get-ChildItem -LiteralPath $gateWork -Filter 'winmint_*.iso' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($newest) { $outputIso = $newest.FullName }
}
if (-not $outputIso -or -not (Test-Path -LiteralPath $outputIso -PathType Leaf)) {
    Write-Warn "No Output ISO under $gateWork."
    exit 1
}
Write-Good "Output ISO: $outputIso"

# ── Stage 5: stop ───────────────────────────────────────────────────────────
Show-Stage 'Output ISO'
Write-Warn 'Use the Output ISO only for Hyper-V/DVD validation. Do not write it to USB or install from it.'
Write-Say 'Live posture on this PC is post-install/Apply-LivePosture.ps1.'
Write-Step $outputIso
exit 1
