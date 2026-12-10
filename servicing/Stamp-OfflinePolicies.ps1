#requires -Version 7.6
param(
    [Parameter(Mandatory)] [string] $MountDir,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [Parameter(Mandatory)] [string] $PoliciesPath
)
# Offline HKLM policy stamps (SOFTWARE + SYSTEM). Param-only — Plan owns which rows.
. (Join-Path $PSScriptRoot 'Save-WinMintDigestMap.ps1')
. (Join-Path $PSScriptRoot 'OfflineRegistry.ps1')

$logDir = Join-Path $WorkDirectory 'logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

# ProductPosture owns the digest key; family is declared on the row. JSON so Data may contain ; | ~~~~.
if (-not (Test-Path -LiteralPath $PoliciesPath -PathType Leaf)) { throw "policiesPath missing: $PoliciesPath" }
$rows = @(Get-Content -LiteralPath $PoliciesPath -Raw | ConvertFrom-Json)
if ($rows.Count -eq 0) { throw 'policies.json empty' }

$digests = @{}
$byHive = $rows | Group-Object -Property Hive
foreach ($group in $byHive) {
    $hiveName = ([string]$group.Name).Trim().ToUpperInvariant()
    $fileName = switch ($hiveName) {
        'SOFTWARE' { 'SOFTWARE' }
        'SYSTEM' { 'SYSTEM' }
        default { throw "unsupported hive '$hiveName'" }
    }
    $hivePath = Join-Path $MountDir "Windows\System32\config\$fileName"

    # Not WinMintPol_SOFTWARE: a load key that ends with SOFTWARE makes SetValue
    # unauthorized (live HKLM\SOFTWARE ACL). Same pattern as WinMintSoft / WinMintDU.
    $hiveKey = "HKLM\WinMintPol_${hiveName}_Off"
    Invoke-WinMintOfflineHiveLoad -HiveKey $hiveKey -HivePath $hivePath -Label $hiveName
    try {
        foreach ($row in $group.Group) {
            $ctx = "hive=$hiveName sub=$($row.SubKey) name=$($row.Name)"
            Invoke-WinMintOfflineRegAdd -HiveKey $hiveKey -SubKey $row.SubKey -Name $row.Name -Type $row.RegType -Data $row.Data -Context $ctx
            $digests[$row.Digest] = [string]$row.Data
            Write-Output "policy ok: $($row.Digest)=$($row.Data)"
        }
    }
    finally {
        Invoke-WinMintOfflineHiveUnload -HiveKey $hiveKey -Label $hiveName
    }
}

Save-WinMintDigestMap -WorkDirectory $WorkDirectory -Digests $digests
Write-Output "StampOfflinePolicies ok ($($rows.Count) rows)"
exit 0
