#requires -Version 7.6
<#
.SYNOPSIS
  Publish an unsigned WinMint toolkit staging tree. Does not Authenticode-sign and does not zip.
#>
param(
    [Parameter(Mandatory)] [string] $Tag,
    [Parameter(Mandatory)] [string] $StageRoot,
    [ValidateSet('win-arm64')] [string] $Runtime = 'win-arm64',
    [string] $Configuration = 'Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $repoRoot
. (Join-Path $PSScriptRoot 'Get-WinMintReleaseVersion.ps1')

$safeTag = $Tag.Trim()
$commit = Assert-WinMintReleaseWorktree -RepoRoot $repoRoot -Tag $safeTag
$version = Convert-WinMintReleaseTag -Tag $safeTag -Commit $commit
$publishProps = Get-WinMintDotnetPublishProperties -Version $version

if (-not [System.IO.Path]::IsPathRooted($StageRoot)) {
    $StageRoot = Join-Path $repoRoot $StageRoot
}
if (Test-Path -LiteralPath $StageRoot) {
    Remove-Item -LiteralPath $StageRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $StageRoot | Out-Null

$cliOut = Join-Path $StageRoot 'bin\cli'
$wizOut = Join-Path $StageRoot 'bin\wizard'
$provOut = Join-Path $StageRoot 'artifacts\provisioning'
$winPeOut = Join-Path $StageRoot 'artifacts\winpe-apply'

Write-Host "Publishing Cli ($Runtime, self-contained)…"
dotnet publish (Join-Path $repoRoot 'src\WinMint.Cli\WinMint.Cli.csproj') `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=false `
    @publishProps `
    -o $cliOut
if ($LASTEXITCODE -ne 0) { throw "Cli publish failed: $LASTEXITCODE" }

Write-Host "Publishing Wizard ($Runtime, self-contained)…"
dotnet publish (Join-Path $repoRoot 'src\WinMint.Wizard\WinMint.Wizard.csproj') `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=false `
    @publishProps `
    -o $wizOut
if ($LASTEXITCODE -ne 0) { throw "Wizard publish failed: $LASTEXITCODE" }

$aotPublish = Join-Path $repoRoot 'tools\host\Invoke-WinMintAotPublish.ps1'

Write-Host 'Publishing Provisioning Supervisor (AOT)…'
& $aotPublish `
    -Project (Join-Path $repoRoot 'src\WinMint.Provisioning\WinMint.Provisioning.csproj') `
    -OutputDirectory $provOut `
    -Runtime $Runtime `
    -Configuration $Configuration `
    -AdditionalArgs $publishProps

Write-Host 'Publishing WinPE apply helper (AOT WinExe)…'
& $aotPublish `
    -Project (Join-Path $repoRoot 'src\WinMint.WinPeApply\WinMint.WinPeApply.csproj') `
    -OutputDirectory $winPeOut `
    -Runtime $Runtime `
    -Configuration $Configuration `
    -AdditionalArgs $publishProps

. (Join-Path $repoRoot 'tools\host\Write-WinMintSourceStamp.ps1')
Write-WinMintSourceStamp -Exe (Join-Path $provOut 'WinMint.Provisioning.exe') -SourceRoots @(
    (Join-Path $repoRoot 'src\WinMint.Provisioning'),
    (Join-Path $repoRoot 'src\WinMint.Contracts'))
Write-WinMintSourceStamp -Exe (Join-Path $winPeOut 'WinMintApply.exe') -SourceRoots @(
    (Join-Path $repoRoot 'src\WinMint.WinPeApply'))

Copy-Item -LiteralPath (Join-Path $repoRoot 'Justfile') -Destination $StageRoot
Copy-Item -LiteralPath (Join-Path $repoRoot 'config') -Destination (Join-Path $StageRoot 'config') -Recurse
Copy-Item -LiteralPath (Join-Path $repoRoot 'servicing') -Destination (Join-Path $StageRoot 'servicing') -Recurse
Copy-Item -LiteralPath (Join-Path $repoRoot 'payload') -Destination (Join-Path $StageRoot 'payload') -Recurse
Copy-Item -LiteralPath (Join-Path $repoRoot 'post-install') -Destination (Join-Path $StageRoot 'post-install') -Recurse
Copy-Item -LiteralPath (Join-Path $repoRoot 'samples') -Destination (Join-Path $StageRoot 'samples') -Recurse
New-Item -ItemType Directory -Force -Path (Join-Path $StageRoot 'tools\apply') | Out-Null
Copy-Item -Path (Join-Path $repoRoot 'tools\apply\*.ps1') -Destination (Join-Path $StageRoot 'tools\apply')
foreach ($toolRootScript in @(
        'Resolve-OutputIso.ps1',
        'AcceptanceManifest.ps1'
    )) {
    Copy-Item -LiteralPath (Join-Path $repoRoot (Join-Path 'tools' $toolRootScript)) `
        -Destination (Join-Path $StageRoot (Join-Path 'tools' $toolRootScript))
}
New-Item -ItemType Directory -Force -Path (Join-Path $StageRoot 'tools\host') | Out-Null
foreach ($hostScript in @(
        'Assert-DebloatDigestPins.ps1',
        'Assert-ImageEvidenceCore.ps1',
        'Get-WinMintDefaultWimIndex.ps1',
        'Invoke-ArtifactHygiene.ps1',
        'Invoke-PackagesCheck.ps1',
        'Invoke-WinMintCli.ps1',
        'Invoke-WinMintWizard.ps1',
        'Resolve-WinMintPublishedBinary.ps1',
        'WinMintHostConsole.ps1',
        'WinMintPaths.ps1',
        'Write-WinMintHostProgress.ps1',
        'Write-WinMintSourceStamp.ps1'
    )) {
    Copy-Item -LiteralPath (Join-Path $repoRoot (Join-Path 'tools\host' $hostScript)) `
        -Destination (Join-Path $StageRoot (Join-Path 'tools\host' $hostScript))
}

& (Join-Path $PSScriptRoot 'Test-WinMintVersionMetadata.ps1') -StageRoot $StageRoot -Version $version

Write-Host "Unsigned staging at $StageRoot (not Authenticode)"
