#requires -Version 7.6
param(
    [Parameter(Mandatory)] [string] $ShellTarget,
    [Parameter(Mandatory)] [string] $MountDir
)
# Offline Winlogon Shell → Supervisor path (must match Machine setup verify target).
. (Join-Path $PSScriptRoot 'OfflineRegistry.ps1')

$hiveSoftware = Join-Path $MountDir 'Windows\System32\config\SOFTWARE'
$hiveKey = 'HKLM\WinMintSoft'

Invoke-WinMintOfflineHiveLoad -HiveKey $hiveKey -HivePath $hiveSoftware -Label 'SOFTWARE' -PreUnload
try {
    Invoke-WinMintOfflineRegExeAdd `
        -HiveKey $hiveKey `
        -SubKey 'Microsoft\Windows NT\CurrentVersion\Winlogon' `
        -Name 'Shell' `
        -Type 'REG_SZ' `
        -Data $ShellTarget
    Write-Output "Shell=$ShellTarget"
}
finally {
    Invoke-WinMintOfflineHiveUnload -HiveKey $hiveKey -Label 'SOFTWARE'
}

Write-Output 'StampOfflineShell ok'
exit 0
