#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')

function Assert-ProfileLocalAutoLogon {
    param([Parameter(Mandatory)][string]$ProfilePath)
    if (-not (Test-Path -LiteralPath $ProfilePath -PathType Leaf)) {
        throw "Profile missing: $ProfilePath"
    }
    $doc = Get-Content -LiteralPath $ProfilePath -Raw -Encoding utf8 | ConvertFrom-Json
    if ($doc.account.mode -ne 'localAutoLogon') {
        throw "Sample profile must be localAutoLogon: $ProfilePath (mode=$($doc.account.mode))"
    }
}

$sl7 = Join-Path $repo 'samples\sl7.profile.json'
Assert-ProfileLocalAutoLogon -ProfilePath $sl7
$sl7Raw = Get-Content -LiteralPath $sl7 -Raw -Encoding utf8
Assert-Matches -Text $sl7Raw -Pattern '"passwordPath"' `
    -Message 'sl7.profile.json must keep passwordPath (maintainer Smoke / Primary pin)'

foreach ($name in @('smoke.profile.json', 'acceptance.profile.json')) {
    Assert-ProfileLocalAutoLogon -ProfilePath (Join-Path $repo "samples\$name")
}

$justfile = Read-RepoText -RelativePath 'Justfile' -RepoRoot $repo
Assert-Matches -Text $justfile -Pattern 'samples/sl7\.profile\.json' `
    -Message 'Account-mode contract missing (Justfile smoke default sl7 profile)'

foreach ($smokeScript in @('tools\vm\Invoke-Smoke.ps1', 'tools\vm\Invoke-SmokeRecipe.ps1')) {
    $text = Read-RepoText -RelativePath $smokeScript -RepoRoot $repo
    Assert-Matches -Text $text -Pattern 'samples/sl7\.profile\.json' `
        -Message "Account-mode contract missing (Smoke default profile in $smokeScript)"
}

Write-Output 'Test-AccountModes ok'
exit 0
