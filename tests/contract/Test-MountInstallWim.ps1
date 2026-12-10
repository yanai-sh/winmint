#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
$kernel = Join-Path $repo 'servicing\Mount-InstallWim.ps1'
$cmd = Get-Command $kernel
foreach ($need in @(
        'SourceIso', 'MountDir', 'MediaDir', 'WimIndex', 'WorkDirectory',
        'SourceIsoSha256', 'SourceIsoLength', 'CacheSchema', 'CacheRoot')) {
    if (-not $cmd.Parameters.ContainsKey($need)) {
        throw "Mount-InstallWim missing -$need"
    }
}
if ($cmd.Parameters.ContainsKey('Parameters')) {
    throw 'Mount-InstallWim must take named params, not -Parameters'
}

. (Join-Path $repo 'servicing\Initialize-SourceMediaCache.ps1')
$cache = Join-Path $env:ProgramData 'WinMint\Servicing\media-cache'
Assert-Throws -Action {
    Assert-WinMintMountImagePath -ImageFile (Join-Path $cache 'v1\abc\index-3\media\sources\install.wim') -CacheRoot $cache
} -ExpectedPattern 'Refusing to mount a WIM under prepared-media root' -Case 'Mount-InstallWim must refuse mounting a Prepared-media WIM'

Write-Output 'Test-MountInstallWim ok'
exit 0
