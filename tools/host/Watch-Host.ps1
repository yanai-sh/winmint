#requires -Version 7.6
<#
.SYNOPSIS
  Own-console host watch for Smoke, Check, or Apply. Close it to stop watching, not the run.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('smoke', 'check', 'apply')]
    [string] $Kind,

    [string] $Work = '',
    [string] $Path = '',
    # Invoke-Smoke binds leftover or empty after it already stamped this run.
    # Unbound = standalone watch: leftover file id is prior.
    [string] $PriorRunId,
    [string] $MarkerPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Continue'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')

function Resolve-WinMintWatchDll {
    param([Parameter(Mandatory)] [string] $RepoRoot)
    # Prefer Smoke/host published leaf (just publish-watch → artifacts/watch).
    $published = Join-Path $RepoRoot 'artifacts/watch/WinMint.Watch.dll'
    if (Test-Path -LiteralPath $published -PathType Leaf) {
        return (Resolve-Path -LiteralPath $published).Path
    }
    foreach ($cfg in @('Release', 'Debug')) {
        $candidate = Join-Path $RepoRoot "src/WinMint.Watch/bin/$cfg/net11.0/WinMint.Watch.dll"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    $proj = Join-Path $RepoRoot 'src/WinMint.Watch/WinMint.Watch.csproj'
    if (-not (Test-Path -LiteralPath $proj -PathType Leaf)) { return '' }
    & dotnet publish $proj -c Release -o (Join-Path $RepoRoot 'artifacts/watch') -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { return '' }
    if (Test-Path -LiteralPath $published -PathType Leaf) {
        return (Resolve-Path -LiteralPath $published).Path
    }
    return ''
}

$watchPriorRunId = ''
switch ($Kind) {
    'smoke' {
        if ([string]::IsNullOrWhiteSpace($Work)) { $Work = Join-Path $repoRoot '.scratch\smoke' }
        $status = Join-Path $Work 'smoke-status.json'
        if (-not $PSBoundParameters.ContainsKey('PriorRunId')) {
            $watchPriorRunId = ''
            if (Test-Path -LiteralPath $status -PathType Leaf) {
                try {
                    $watchPriorRunId = [string]((Get-Content -LiteralPath $status -Raw -Encoding utf8 | ConvertFrom-Json).runId)
                }
                catch { $watchPriorRunId = '' }
            }
        }
        else {
            $watchPriorRunId = $PriorRunId
        }
    }
    'check' {
        if ([string]::IsNullOrWhiteSpace($Path)) {
            $Path = Join-Path $repoRoot '.scratch\check-status.json'
        }
    }
    'apply' {
        . (Join-Path $repoRoot 'tools/host/WinMintPaths.ps1')
        if ([string]::IsNullOrWhiteSpace($Work)) {
            $Work = Get-WinMintGateBWorkDirectory
        }
    }
}

$dll = Resolve-WinMintWatchDll -RepoRoot $repoRoot
if (-not $dll) {
    Write-Error 'WinMint.Watch.dll not found; dotnet build src/WinMint.Watch/WinMint.Watch.csproj'
    exit 1
}
$execArgs = @(
    'exec', $dll,
    '--kind', $Kind
)
if ($Kind -eq 'check') {
    $execArgs += @('--path', $Path)
}
else {
    $execArgs += @('--work', $Work)
    if ($Kind -eq 'smoke') {
        $execArgs += @('--prior-run-id', $watchPriorRunId)
    }
}
if (-not [string]::IsNullOrWhiteSpace($MarkerPath)) {
    $execArgs += @('--marker-path', $MarkerPath)
}
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
& $dotnet @execArgs
exit $LASTEXITCODE
