#requires -Version 7.6
param(
    [Parameter(Mandatory)] [string] $MountDir,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [Parameter(Mandatory)] [string] $DefaultUserPath
)
# Offline Default User (NTUSER.DAT) stamps via OfflineRegistry.ps1 (includes reg.exe add fallback).
# Param-only — Plan owns which rows. Never create Policies.
. (Join-Path $PSScriptRoot 'OfflineRegistry.ps1')

$logDir = Join-Path $WorkDirectory 'logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

if (-not (Test-Path -LiteralPath $DefaultUserPath -PathType Leaf)) { throw "defaultUserPath missing: $DefaultUserPath" }
$rows = @(Get-Content -LiteralPath $DefaultUserPath -Raw | ConvertFrom-Json)
if ($rows.Count -eq 0) { throw 'default-user.json empty' }
foreach ($row in $rows) {
    $sub = [string]$row.SubKey
    if ($sub -match '(?i)(^|\\)Policies(\\+|$)') {
        throw "default-user row must not create Policies: $sub"
    }
}

$hivePath = Join-Path $MountDir 'Users\Default\NTUSER.DAT'
$hiveKey = 'HKLM\WinMintDU'
Invoke-WinMintOfflineHiveLoad -HiveKey $hiveKey -HivePath $hivePath -Label 'NTUSER'
try {
    foreach ($row in $rows) {
        $ctx = "hive=NTUSER sub=$($row.SubKey) name=$($row.Name)"
        Invoke-WinMintOfflineRegAdd -HiveKey $hiveKey -SubKey $row.SubKey -Name $row.Name -Type $row.RegType -Data $row.Data -Context $ctx
        Write-Output "default-user ok: $($row.Name)=$($row.Data)"
    }
}
finally {
    Invoke-WinMintOfflineHiveUnload -HiveKey $hiveKey -Label 'NTUSER'
}

Write-Output "StampOfflineDefaultUser ok ($($rows.Count) rows)"
exit 0
