#requires -Version 7.6
<#
.SYNOPSIS
  S5 Host Apply: real Apply on the build host → assert apply evidence. No Hyper-V, no bare-metal install.

.DESCRIPTION
  Runs elevated ImageServicing against a Source ISO offline WIM on this machine.
  Safe on the install-target laptop: does not wipe or boot from the output ISO.

  Modes:
    Full run (default): publish Supervisor, Apply, assert workdir evidence.
    -SkipApply: reuse existing workdir from a prior Apply.
    -AssertOnly: validate workdir only (no Apply).

.NOTES
  Requires: admin for Apply, network when Profile selects Surface Catalog drivers, user Source ISO.
#>
param(
    [Parameter(ParameterSetName = 'Run')]
    [string] $Iso,

    [Parameter(ParameterSetName = 'Run')]
    [string] $Work = (Join-Path (Get-Location) '.scratch\sl7-build'),

    [Parameter(ParameterSetName = 'Run')]
    [string] $Profile = 'samples/sl7.profile.json',

    [Parameter(ParameterSetName = 'Run')]
    [ValidateSet('Test', 'Release')]
    [string] $ImageQuality = 'Test',

    [Parameter(ParameterSetName = 'Run')]
    [switch] $PackageStrict,

    [Parameter(ParameterSetName = 'Run')]
    [switch] $SkipApply,

    [Parameter(Mandatory, ParameterSetName = 'AssertOnly')]
    [switch] $AssertOnly,

    [Parameter(ParameterSetName = 'AssertOnly')]
    [string] $WorkDirectory = '',

    [ValidateSet('Test', 'Release')]
    [string] $RequireLane = '',

    [ValidateSet('HostApply', 'GateB')]
    [string] $AcceptanceKind = 'HostApply',

    # 0 = omit --wim-index (Cli defaults to Pro / index 3). >0 appends --wim-index.
    [Parameter(ParameterSetName = 'Run')]
    [ValidateRange(0, 32)]
    [int] $WimIndex = 0,

    [switch] $ExpectDrivers,

    [switch] $ExpectNativePackageAuditJobs,

    [switch] $ExpectWingetImport
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '..\Resolve-OutputIso.ps1')

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $repoRoot
. (Join-Path $repoRoot 'tools/host/Write-WinMintHostProgress.ps1')
. (Join-Path $repoRoot 'tools\AcceptanceManifest.ps1')
. (Join-Path $repoRoot 'tools\host\Assert-ImageEvidenceCore.ps1')
. (Join-Path $repoRoot 'tools\host\Invoke-ArtifactHygiene.ps1') -NoRun
. (Join-Path $repoRoot 'servicing\Enable-WinMintStayAwake.ps1')
. (Join-Path $repoRoot 'tools\host\Write-WinMintSourceStamp.ps1')
. (Join-Path $repoRoot 'tools\host\Resolve-WinMintPublishedBinary.ps1')

$assertScript = Join-Path $PSScriptRoot 'Assert-ApplyEvidence.ps1'
$runScratchHygiene = $false

function Invoke-ApplyAssert {
    param(
        [string] $Dir,
        [string] $Lane = '',
        [switch] $Drivers,
        [switch] $NativeAuditJobs,
        [switch] $WingetImport
    )
    $assertParams = @{
        WorkDirectory    = $Dir
        RequireOutputIso = $true
    }
    if (-not [string]::IsNullOrWhiteSpace($Lane)) { $assertParams['RequireLane'] = $Lane }
    if ($Drivers) { $assertParams['ExpectDrivers'] = $true }
    if ($NativeAuditJobs) { $assertParams['ExpectNativePackageAuditJobs'] = $true }
    if ($WingetImport) { $assertParams['ExpectWingetImport'] = $true }
    & $assertScript @assertParams
    if ($LASTEXITCODE -ne 0) { throw "Apply assert failed: $LASTEXITCODE" }
}

trap {
    $originalFailure = $_
    if (-not $AssertOnly -and -not $SkipApply -and -not [string]::IsNullOrWhiteSpace($Work)) {
        try {
            $failureLane = if (-not [string]::IsNullOrWhiteSpace($RequireLane)) { $RequireLane } else { $ImageQuality }
            $failureArtifacts = @(
                @('apply-status.txt', 'apply-events.jsonl', 'failure.json', 'evidence.json') |
                    Where-Object { Test-Path -LiteralPath (Join-Path $Work $_) -PathType Leaf }
            )
            if ($failureArtifacts.Count -eq 0) { $failureArtifacts = @('acceptance.manifest.json') }
            Write-WinMintAcceptanceManifest -Path (Join-Path $Work 'acceptance.manifest.json') `
                -AcceptanceKind $AcceptanceKind -Outcome failed -Lane $failureLane -RepositoryRoot $repoRoot `
                -SourceEvidenceSchemas @('winmint.image.evidence/v1') -ArtifactPaths $failureArtifacts `
                -PackageStrict ([Nullable[bool]]$PackageStrict) | Out-Null
        }
        catch {
            Write-Warning "Could not write failure acceptance manifest: $($_.Exception.Message)"
        }
    }
    if (-not $AssertOnly -and $runScratchHygiene) { Invoke-WinMintScratchHygiene -RepoRoot $repoRoot }
    throw $originalFailure
}

if ($AssertOnly) {
    $dir = if ([string]::IsNullOrWhiteSpace($WorkDirectory)) { $Work } else { $WorkDirectory }
    Invoke-ApplyAssert -Dir $dir -Lane $RequireLane -Drivers:$ExpectDrivers -NativeAuditJobs:$ExpectNativePackageAuditJobs -WingetImport:$ExpectWingetImport
    exit 0
}

# Soft Release rejection uses Apply evidence gate (lane ∧ packageStrict) — not full wipe-ready IsGateB.
if ($ImageQuality -eq 'Release' -and
    -not (Test-WinMintIsGateB -Lane $ImageQuality -PackageStrict:([bool]$PackageStrict))) {
    throw 'Release Host Apply without -PackageStrict is not Gate B. Use: just primary-gate ISO=...'
}

if ([string]::IsNullOrWhiteSpace($Iso)) {
    throw 'Iso is required for a full Host Apply run (user-supplied Source ISO).'
}
if (-not (Test-Path -LiteralPath $Iso)) {
    throw "Source ISO not found: $Iso"
}
if (-not (Test-Path -LiteralPath $Profile)) {
    throw "Profile not found: $Profile"
}

$expectDrivers = $ExpectDrivers
$expectNativeAuditJobs = $ExpectNativePackageAuditJobs
$expectWingetImport = $ExpectWingetImport
if (-not $expectDrivers) {
    try {
        $doc = Get-Content -LiteralPath $Profile -Raw -Encoding utf8 | ConvertFrom-Json
        $expectDrivers = $null -ne $doc.drivers -and -not [string]::IsNullOrWhiteSpace([string]$doc.drivers.deviceId)
    }
    catch {
        Write-Warning "Could not read Profile drivers block: $($_.Exception.Message)"
    }
}
try {
    if (-not (Get-Variable -Name doc -ErrorAction SilentlyContinue)) {
        $doc = Get-Content -LiteralPath $Profile -Raw -Encoding utf8 | ConvertFrom-Json
    }
    if ($null -ne $doc.packages -and $null -ne $doc.packages.winget) {
        $wingetIds = @($doc.packages.winget | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        if ($wingetIds.Count -gt 0 -and -not $expectNativeAuditJobs) {
            $expectWingetImport = $true
        }
    }
}
catch {
    Write-Warning "Could not read Profile packages.winget: $($_.Exception.Message)"
}

function Resolve-WinMintCliExe {
    $published = Join-Path $repoRoot 'bin\cli\WinMint.Cli.exe'
    $cliSourceRoots = @(
        (Join-Path $repoRoot 'src\WinMint.Cli'),
        (Join-Path $repoRoot 'src\WinMint.Orchestrator'),
        (Join-Path $repoRoot 'src\WinMint.Contracts')
    )
    if ((Test-Path -LiteralPath $published -PathType Leaf) -and
        (Test-WinMintPublishedBinaryCurrent -PublishedExe $published -SourceRoots $cliSourceRoots)) {
        return $published
    }
    return $null
}

try {
if (-not $SkipApply) {
    Enable-WinMintStayAwake
    $supervisor = Join-Path $repoRoot 'artifacts\provisioning\WinMint.Provisioning.exe'
    $winPeApply = Join-Path $repoRoot 'artifacts\winpe-apply\WinMintApply.exe'
    $supervisorCurrent = Test-WinMintPublishedStampCurrent -Exe $supervisor -SourceRoots @(
        (Join-Path $repoRoot 'src\WinMint.Provisioning'),
        (Join-Path $repoRoot 'src\WinMint.Contracts'))
    $winPeCurrent = Test-WinMintPublishedStampCurrent -Exe $winPeApply -SourceRoots @(
        (Join-Path $repoRoot 'src\WinMint.WinPeApply'))
    if (-not $supervisorCurrent -or -not $winPeCurrent) {
        Write-WinMintHostPhase -Lane Apply -Name 'Publishing Supervisor (Release AOT)…'
        & just publish-provisioning
        if ($LASTEXITCODE -ne 0) { throw "just publish-provisioning failed: $LASTEXITCODE" }
    }
    else {
        Write-WinMintHostPhase -Lane Apply -Name "Using packaged Supervisor: $supervisor"
    }

    $strictArgs = @()
    if ($PackageStrict) { $strictArgs = @('--package-strict') }

    Write-WinMintHostPhase -Lane Apply -Name "Profile=$Profile Iso=$Iso Work=$Work Lane=$ImageQuality"
    Write-WinMintHostPhase -Lane Apply -Name 'Pre-wipe only: mutates offline WIM from Source ISO — does not install to this device.'
    $dropped = Clear-WinMintPriorOutputIsos -WorkDirectory $Work
    if ($dropped -gt 0) {
        Write-WinMintHostPhase -Lane Apply -Name "Dropped $dropped prior Output ISO(s) under $Work"
    }
    $runScratchHygiene = $true
    $cliExe = Resolve-WinMintCliExe
    # CLI defaults USB publish off. This maintainer Apply is the receipt the USB ladder reads.
    $buildArgs = @('build', $Profile, '--iso', $Iso, '--work', $Work, '--image-quality', $ImageQuality, '--package-audit-strict', '--include-usb-media') + $strictArgs
    if ($WimIndex -gt 0) {
        $buildArgs += @('--wim-index', "$WimIndex")
        Write-WinMintHostPhase -Lane Apply -Name "WimIndex=$WimIndex"
    }
    if ($cliExe) {
        & $cliExe @buildArgs
    }
    else {
        & dotnet run --project src/WinMint.Cli -- @buildArgs
    }
    if ($LASTEXITCODE -ne 0) { throw "Host Apply failed: $LASTEXITCODE" }
}

$assertLane = if (-not [string]::IsNullOrWhiteSpace($RequireLane)) { $RequireLane } else { $ImageQuality }
Invoke-ApplyAssert -Dir $Work -Lane $assertLane -Drivers:$expectDrivers -NativeAuditJobs:$expectNativeAuditJobs -WingetImport:$expectWingetImport

$sha = $null
$sourceSha = $null
$sourceLength = 0
$evidencePath = Join-Path $Work 'evidence.json'
$ev = $null
if (Test-Path -LiteralPath $evidencePath) {
    $ev = Get-Content -LiteralPath $evidencePath -Raw -Encoding utf8 | ConvertFrom-Json
    if ($ev.PSObject.Properties.Name -contains 'digests' -and $null -ne $ev.digests) {
        foreach ($p in $ev.digests.PSObject.Properties) {
            if ([string]$p.Name -eq 'outputIso.sha256') { $sha = [string]$p.Value }
            if ([string]$p.Name -eq 'source.isoSha256') { $sourceSha = [string]$p.Value }
            if ([string]$p.Name -eq 'source.isoLength') { $sourceLength = [long]$p.Value }
        }
    }
}
$outIso = Resolve-WinMintOutputIso -WorkDirectory $Work -Evidence $ev
if (-not $SkipApply) {
    $artifactRoot = (Resolve-Path $Work).Path
    $outputRelative = [IO.Path]::GetRelativePath($artifactRoot, (Resolve-Path $outIso).Path).Replace('\', '/')
    Write-WinMintAcceptanceManifest -Path (Join-Path $Work 'acceptance.manifest.json') `
        -AcceptanceKind $AcceptanceKind -Outcome green -Lane $assertLane -RepositoryRoot $repoRoot `
        -ProfilePath $Profile -SourceIsoPath $Iso -OutputIsoPath $outIso `
        -SourceIsoSha256 $sourceSha -SourceIsoLength $sourceLength -OutputIsoSha256 $sha `
        -SourceEvidenceSchemas @('winmint.image.evidence/v1', 'winmint.apply.acceptance/v1') `
        -ArtifactPaths @($outputRelative, 'evidence.json', 'apply-acceptance.json') `
        -PackageStrict ([Nullable[bool]]$PackageStrict)
}
Write-Host "Host Apply gate OK. Work=$Work lane=$assertLane"
if ($sha) { Write-Host "outputIso.sha256=$sha" }
if ($outIso) { Write-Host "Output ISO: $outIso" }
# Flash guidance = wipe-ready HostReview.IsGateB (incl. frozen expected-evidence.packageWireHonest).
$wireHonest = $false
$expectedEvidencePath = Join-Path $Work 'expected-evidence.json'
if (Test-Path -LiteralPath $expectedEvidencePath -PathType Leaf) {
    $expectedFlash = Get-Content -LiteralPath $expectedEvidencePath -Raw -Encoding utf8 | ConvertFrom-Json
    $wireHonest = Get-WinMintExpectedPackageWireHonest -Expected $expectedFlash
}
if (Test-WinMintIsWipeReadyGateB -Lane $assertLane -PackageStrict:([bool]$PackageStrict) -PackageWireHonest:$wireHonest) {
    Write-Host "Gate B evidence is green for $outIso."
} else {
    Write-Host 'Gate B evidence is not green.'
}
Write-Host 'The Output ISO is unstable. Do not write it to USB. Do not boot it. Do not install from it.'
Write-Host 'Live posture on an already-installed PC: post-install/Apply-LivePosture.ps1'
if ($runScratchHygiene) { Invoke-WinMintScratchHygiene -RepoRoot $repoRoot }
exit 0
}
finally {
    Disable-WinMintStayAwake
}
