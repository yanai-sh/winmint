#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
function Read-RepoText([string] $RelativePath) {
    return Get-Content -LiteralPath (Join-Path $repo $RelativePath) -Raw -Encoding utf8
}

$launch = Read-RepoText 'payload/winpe/LaunchApply.cmd'
$resolveAt = $launch.IndexOf('--install-boot resolve', [StringComparison]::Ordinal)
$readAt = $launch.IndexOf('call :winmint_read_bootdec', [StringComparison]::Ordinal)
$restore = 'call :winmint_verify_boot\s+if errorlevel 1 exit /b 1\s+call :winmint_restore_esp'
$format = 'call :winmint_verify_boot\s+if errorlevel 1 exit /b 1\s+if defined RESUME goto :winmint_resume'
if ($resolveAt -lt 0 -or $readAt -le $resolveAt -or
    $launch -notmatch 'if not "%BOOTDISK%"=="%PAYLOADDISK%" exit /b 1' -or
    $launch -notmatch $restore -or $launch -notmatch $format -or
    $launch -match 'winmint_accept_install|mountvol /e') {
    throw 'LaunchApply must use the same-disk payload from the native resolver and revalidate before restore or format'
}

Write-Output 'Test-InstallVolume ok'
exit 0
