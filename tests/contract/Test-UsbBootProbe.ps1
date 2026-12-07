#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
function Read-RepoText([string] $RelativePath) {
    return Get-Content -LiteralPath (Join-Path $repo $RelativePath) -Raw -Encoding utf8
}

$launch = Read-RepoText 'payload/winpe/LaunchApply.cmd'
$initAt = $launch.IndexOf('call :winmint_init_pe', [StringComparison]::Ordinal)
$resolveAt = $launch.IndexOf('--install-boot resolve', [StringComparison]::Ordinal)
$probeLabel = $launch.IndexOf('goto :winmint_boot_probe', [StringComparison]::Ordinal)
$diskpartAt = $launch.IndexOf('diskpart /s', [StringComparison]::Ordinal)
$unarmedAt = $launch.IndexOf('install file is not present', [StringComparison]::Ordinal)
if ($initAt -lt 0 -or $resolveAt -le $initAt -or $unarmedAt -le $resolveAt -or
    $probeLabel -le $resolveAt -or $diskpartAt -le $probeLabel -or $diskpartAt -le $unarmedAt) {
    throw 'WinPE boot probe and unarmed shutdown must follow source binding and precede target discovery'
}
$reinstallDel = $launch.IndexOf('del /f /q "%INSTALL%:\winmint-reinstall.txt"', [StringComparison]::Ordinal)
$bootexAt = $launch.IndexOf('/offline /bootex', [StringComparison]::Ordinal)
if ($reinstallDel -lt 0 -or $bootexAt -lt 0 -or $bootexAt -ge $reinstallDel) {
    throw 'WinPE must confirm the payload letter and write boot files before it consumes winmint-reinstall.txt'
}
if ($launch.Substring($probeLabel) -notmatch 'WINMINT USB BOOT PROBE PASSED' `
    -or $launch.Substring($probeLabel) -notmatch 'winmint\.usb-boot-probe/v1' `
    -or $launch.Substring($probeLabel) -notmatch 'UEFISecureBootEnabled') {
    throw 'WinPE boot probe must emit machine and screen evidence'
}
if ($launch -match 'call :winmint_see_payload') {
    throw 'LaunchApply must decide payload markers through InstallBoot, not winmint_see_payload'
}
$probe = [regex]::Match($launch, '(?ms)^:winmint_boot_probe\r?\n(.*?)^:winmint_finished\b').Groups[1].Value
if ($probe -notmatch '--read-probe-challenge' -or $probe -match '\bfindstr(?:\.exe)?\b') {
    throw 'WinPE probe must validate its challenge without findstr, which is absent from the Source ISO WinPE'
}
if ($probe -notmatch '(?m)^> "%TEMP%\\winmint-status\.txt" echo %WINMINT_PROBE_STATUS%') {
    throw 'The hidden launcher must publish the probe banner to the WinPE splash for read-only PiKVM media'
}

$image = Read-RepoText 'tools/usb/New-UsbMediaTestImage.ps1'
$layout = Read-RepoText 'servicing/UsbMediaLayout.ps1'
$writer = Read-RepoText 'servicing/Write-UsbMedia.ps1'
foreach ($required in @(
        "winmint-boot-probe.txt",
        "bootProbeChallenge",
        "Write-WinMintUsbPartitionContent",
        "`$QemuImgPath convert -f vhdx -O raw")) {
    if ($image -notmatch [regex]::Escape($required)) {
        throw "USB test-image builder is missing: $required"
    }
}
foreach ($forbidden in @('New-Partition', 'Format-Volume', 'Initialize-Disk', 'Set-Partition')) {
    if ($image -match [regex]::Escape($forbidden)) {
        throw "USB test-image builder must use Write-WinMintUsbPartitionContent, not its own $forbidden"
    }
}
$beforeVerify = $layout.IndexOf('& $BeforeVerify $payloadRoot', [StringComparison]::Ordinal)
$verifyInRecipe = $layout.IndexOf('Test-WinMintUsbReceiptContent', $beforeVerify, [StringComparison]::Ordinal)
if ($beforeVerify -lt 0 -or $verifyInRecipe -le $beforeVerify) {
    throw 'partition recipe must write the probe file before it verifies the receipt'
}
$partitionAt = $layout.IndexOf('function Write-WinMintUsbPartitionContent', [StringComparison]::Ordinal)
foreach ($owned in @('New-Partition', 'Format-Volume')) {
    $ownedAt = $layout.IndexOf($owned, [StringComparison]::Ordinal)
    if ($partitionAt -lt 0 -or $ownedAt -lt $partitionAt) {
        throw "USB layout must call $owned only from Write-WinMintUsbPartitionContent"
    }
    if ($writer.IndexOf($owned, [StringComparison]::Ordinal) -ge 0) {
        throw "physical USB entry must partition through Write-WinMintUsbPartitionContent, not its own $owned"
    }
}

$qemu = Read-RepoText 'tools/usb/Invoke-QemuUsbBootProbe.ps1'
foreach ($required in @('qemu-system-aarch64', 'qemu-xhci', 'usb-storage', 'if=pflash', 'SecureBootVarsTemplatePath', 'virt,gic-version=3')) {
    if ($qemu -notmatch [regex]::Escape($required)) { throw "QEMU USB probe is missing: $required" }
}
if ($qemu -match "'-machine', 'virt'") {
    throw 'QEMU USB probe must select GICv3; virt defaults to GICv2 and Windows ARM64 resets before WinPE'
}
if ($qemu -notmatch "'-m', '8192'") {
    throw 'QEMU USB probe must give the guest 8192 MiB so winload can ramdisk boot.wim'
}
if ($qemu -match 'virtio-(blk|scsi|gpu)') {
    throw 'QEMU USB probe must not bypass USB mass storage with VirtIO or replace Windows GOP with virtio-gpu'
}
if ($qemu -notmatch '(?m)^[^\S\r\n]*''-device'', ''ramfb'',') {
    throw 'QEMU USB probe must provide ramfb; virt has no GOP and Windows boot resets without a linear framebuffer'
}
if ($qemu -notmatch 'winmint-boot-probe\.json') {
    throw 'QEMU USB probe must require evidence written by WinPE'
}
if ($qemu -notmatch 'pristine manifest' -or $qemu -notmatch 'probe\.challenge -ceq \$challenge') {
    throw 'QEMU USB probe must reject reused images and require challenge-bound evidence'
}

$pikvm = Read-RepoText 'tools/usb/Invoke-PiKvmUsbBootProbe.ps1'
foreach ($required in @(
        '/api/msd/write',
        '/api/msd/set_params?image=$name&cdrom=0&rw=0',
        '/api/atx/power?action=on&wait=1',
        'ManualPower',
        'refusing stale evidence',
        'WINMINT\s+USB\s+BOOT\s+PROBE\s+PASSED')) {
    if ($pikvm -notmatch [regex]::Escape($required)) { throw "PiKVM USB probe is missing: $required" }
}

$static = Read-RepoText 'tools/usb/Test-UsbMediaArtifact.ps1'
foreach ($required in @(
        'wimlib',
        'Get-WinPeApplyDefect',
        '--preserve-dir-structure',
        'Get-AuthenticodeSignature',
        'Windows UEFI CA 2023',
        'Test-WinMintBootManagerCa2023',
        '[IO.File]::ReadAllBytes($bcdPath)',
        'winload.efi',
        'bootaa64.efi and bootmgfw.efi must be the same SHA-256',
        'efi/microsoft/boot/boot.stl',
        'boot.stl is empty',
        'bootStl')) {
    if ($static -notmatch [regex]::Escape($required)) { throw "USB static verifier is missing: $required" }
}
if ($static -match '@\(\s*Get-WinPeApplyDefect') {
    throw 'USB static verifier must assign Get-WinPeApplyDefect directly; @() wraps the returned string[] and -join prints System.String[]'
}
if ($static -match 'bcdedit') {
    throw 'USB static verifier must not open the BCD store with bcdedit'
}
$guardAt = $image.IndexOf('Resolve-WinMintUsbAttachedDiskNumber', [StringComparison]::Ordinal)
$layoutAt = $image.IndexOf('Write-WinMintUsbPartitionContent', [StringComparison]::Ordinal)
if ($guardAt -lt 0 -or $layoutAt -lt 0 -or $guardAt -gt $layoutAt) {
    throw 'USB test-image builder must resolve the attached disk before the partition recipe'
}
if ($layout -notmatch 'function Invoke-WinMintUsbDiskpart' -or $layout -notmatch 'Elapsed\.TotalSeconds -lt 15') {
    throw 'USB layout must own the diskpart runner and the 15 second attached-disk poll'
}
if ($image -match 'function Invoke-ProbeDiskpart' -or $qemu -match 'function Invoke-ProbeDiskpart') {
    throw 'USB probe tools must not keep a private diskpart runner'
}
foreach ($required in @('IsBoot', 'IsSystem', 'is not the probe VHD')) {
    if ($image.Substring(0, $layoutAt) -notmatch [regex]::Escape($required)) {
        throw "USB test-image disk guard is missing before the partition recipe: $required"
    }
}
if ($image.IndexOf('Test-WinMintUsbReceiptContent', [StringComparison]::Ordinal) -ge 0) {
    throw 'USB test-image builder must verify through Write-WinMintUsbPartitionContent'
}
if ($image -match 'winmint-install\.txt' -or $layout -match 'winmint-install\.txt' -or $writer -match 'winmint-install\.txt') {
    throw 'USB publish, test-image builder, and layout must not plant winmint-install.txt'
}
foreach ($forbidden in @(
        'Install-WinMintProbeLauncher',
        'replace LaunchApply.cmd',
        'replacing LaunchApply.cmd',
        'LaunchApply.cmd inside boot.wim')) {
    if ($image -match [regex]::Escape($forbidden)) {
        throw 'USB test-image builder must not install LaunchProbe.cmd over LaunchApply.cmd'
    }
}
foreach ($source in @($static, $image)) {
    if ($source -match 'Write-UsbMedia\.ps1') {
        throw 'USB tools must dot-source UsbMediaLayout.ps1, not Write-UsbMedia.ps1'
    }
    if ($source -notmatch 'UsbMediaLayout\.ps1') {
        throw 'USB tools must dot-source UsbMediaLayout.ps1'
    }
}

if ($launch -match '(?m)^call wpeinit\s*$') { throw 'LaunchApply must not call bare wpeinit' }
$wpeXml = Join-Path $repo 'payload/winpe/wpeinit.xml'
if ((Get-Content -LiteralPath $wpeXml -Raw -Encoding utf8) -notmatch '<EnableNetwork>\s*false\s*</EnableNetwork>') {
    throw 'wpeinit.xml must set EnableNetwork false'
}

$installBoot = Join-Path $repo 'src/WinMint.WinPeApply/InstallBoot.cs'
if (-not (Test-Path -LiteralPath $installBoot)) {
    throw 'InstallBoot.cs must own the install-file gate outcomes'
}
$bootSource = Get-Content -LiteralPath $installBoot -Raw -Encoding utf8
foreach ($required in @(
        'FromMarkers',
        'BindToBootDisk',
        'ShutdownUnarmed',
        'ContinueToTarget',
        'FailBootDiskNotRecorded')) {
    if ($bootSource -notmatch [regex]::Escape($required)) {
        throw "InstallBoot.cs is missing $required"
    }
}

Write-Output 'Test-UsbBootProbe ok'
exit 0
