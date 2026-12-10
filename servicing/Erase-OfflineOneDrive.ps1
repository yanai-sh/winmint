#requires -Version 7.6
param(
    [Parameter(Mandatory)] [string] $MountDir
)
# Offline OneDrive erase: delete Setup stubs + clear Run/RunOnce hooks so Setup never ships in the ISO.
# Known Folder paths stay under %USERPROFILE% via StampOfflineDefaultUser (ProductPosture), not here.
. (Join-Path $PSScriptRoot 'OfflineRegistry.ps1')

function Remove-TrustedInstallerFile {
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        Write-Output "onedrive erase skip missing: $Path"
        return
    }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Remove TrustedInstaller-owned file')) {
        return
    }
    & takeown.exe /F $Path /A | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "takeown failed: $Path exit $LASTEXITCODE" }
    # Administrators (BA) — S-1-5-32-544
    & icacls.exe $Path /grant '*S-1-5-32-544:F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls grant failed: $Path exit $LASTEXITCODE" }
    Remove-Item -LiteralPath $Path -Force
    Write-Output "onedrive erase deleted: $Path"
}

function Clear-WinMintOfflineOneDriveRun {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $HiveKey,
        [Parameter(Mandatory)] [string] $SubKey
    )
    # ponytail: reg.exe only — .NET OpenSubKey on loaded offline hives sticks handles and poisons later loads.
    $keyPath = "$HiveKey\$SubKey"
    $query = & reg.exe query $keyPath 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Output "onedrive erase Run skip missing: $keyPath"
        return
    }
    foreach ($line in @($query)) {
        if ($line -notmatch '^\s+(\S+)\s+REG_\w+\s+') { continue }
        $name = $Matches[1]
        if ($name -notmatch '(?i)OneDrive') { continue }
        $target = "$keyPath\$name"
        if (-not $PSCmdlet.ShouldProcess($target, 'Clear OneDrive Run value')) {
            continue
        }
        & reg.exe delete $keyPath /v $name /f | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "reg delete failed: $target exit $LASTEXITCODE" }
        Write-Output "onedrive erase Run cleared: $target"
    }
}

foreach ($rel in @(
        'Windows\System32\OneDriveSetup.exe',
        'Windows\SysWOW64\OneDriveSetup.exe'
    )) {
    Remove-TrustedInstallerFile -Path (Join-Path $MountDir $rel)
}

foreach ($rel in @(
        'Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk',
        'Users\Default\Desktop\OneDrive.lnk'
    )) {
    $lnk = Join-Path $MountDir $rel
    if (Test-Path -LiteralPath $lnk -PathType Leaf) {
        Remove-Item -LiteralPath $lnk -Force
        Write-Output "onedrive erase deleted: $lnk"
    }
}

$softKey = 'HKLM\WinMintOdSoft'
Invoke-WinMintOfflineHiveLoad -HiveKey $softKey -HivePath (Join-Path $MountDir 'Windows\System32\config\SOFTWARE')
try {
    foreach ($sub in @(
            'Microsoft\Windows\CurrentVersion\Run',
            'Microsoft\Windows\CurrentVersion\RunOnce',
            'WOW6432Node\Microsoft\Windows\CurrentVersion\Run',
            'WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce'
        )) {
        Clear-WinMintOfflineOneDriveRun -HiveKey $softKey -SubKey $sub
    }
}
finally {
    Invoke-WinMintOfflineHiveUnload -HiveKey $softKey
}

$duKey = 'HKLM\WinMintOdDU'
Invoke-WinMintOfflineHiveLoad -HiveKey $duKey -HivePath (Join-Path $MountDir 'Users\Default\NTUSER.DAT')
try {
    foreach ($sub in @(
            'SOFTWARE\Microsoft\Windows\CurrentVersion\Run',
            'SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce'
        )) {
        Clear-WinMintOfflineOneDriveRun -HiveKey $duKey -SubKey $sub
    }
}
finally {
    Invoke-WinMintOfflineHiveUnload -HiveKey $duKey
}

Write-Output 'EraseOfflineOneDrive ok'
exit 0
