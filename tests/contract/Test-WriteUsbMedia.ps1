#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'servicing\Write-UsbMedia.ps1') -WorkDirectory 'unused' -DiskNumber 1

function New-TestIdentity {
    param(
        [string] $BusType = 'USB',
        [bool] $IsBoot = $false,
        [bool] $IsSystem = $false,
        [bool] $IsOffline = $false,
        [bool] $IsReadOnly = $false,
        [long] $Size = 16GB,
        [string] $UniqueId = 'usb-unique',
        [string] $SerialNumber = 'usb-serial'
    )
    return [pscustomobject]@{
        Number = 7
        UniqueId = $UniqueId
        SerialNumber = $SerialNumber
        Model = 'Fixture USB'
        Size = $Size
        BusType = $BusType
        IsBoot = $IsBoot
        IsSystem = $IsSystem
        IsOffline = $IsOffline
        IsReadOnly = $IsReadOnly
        PartitionStyle = 'RAW'
        Disk = $null
    }
}

function Assert-Throws {
    param([scriptblock] $Action, [string] $Pattern)
    try {
        & $Action
    }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected failure matching '$Pattern'"
}

Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity) -RequiredDiskBytes 8GB
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -BusType NVMe) -RequiredDiskBytes 1 } 'not USB'
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -IsBoot $true) -RequiredDiskBytes 1 } 'boot/system'
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -IsSystem $true) -RequiredDiskBytes 1 } 'boot/system'
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -IsOffline $true) -RequiredDiskBytes 1 } 'offline'
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -IsReadOnly $true) -RequiredDiskBytes 1 } 'read-only'
Assert-Throws {
    Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -UniqueId '' -SerialNumber '') -RequiredDiskBytes 1
} 'no stable'
Assert-Throws { Assert-WinMintUsbDiskSafe -Identity (New-TestIdentity -Size 1GB) -RequiredDiskBytes 2GB } 'too small'

Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -BusType File) -RequiredDiskBytes 8GB
Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -BusType File -UniqueId '' -SerialNumber '') -RequiredDiskBytes 1GB
Assert-Throws { Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -BusType File -IsBoot $true) -RequiredDiskBytes 1 } 'boot/system'
Assert-Throws { Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -BusType File -IsSystem $true) -RequiredDiskBytes 1 } 'boot/system'
Assert-Throws { Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -IsOffline $true) -RequiredDiskBytes 1 } 'offline'
Assert-Throws { Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -IsReadOnly $true) -RequiredDiskBytes 1 } 'read-only'
Assert-Throws { Assert-WinMintUsbLayoutDisk -Identity (New-TestIdentity -Size 1GB) -RequiredDiskBytes 2GB } 'too small'

$identity = New-TestIdentity
$changed = New-TestIdentity -SerialNumber 'other'
Assert-WinMintUsbIdentityUnchanged -Expected $identity -Actual (New-TestIdentity)
Assert-Throws { Assert-WinMintUsbIdentityUnchanged -Expected $identity -Actual $changed } 'identity changed'
if ((Get-WinMintUsbDestructiveToken $identity) -cne (Get-WinMintUsbDestructiveToken (New-TestIdentity))) {
    throw 'destructive token must be stable for unchanged identity'
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('winmint-usb-write-' + [guid]::NewGuid().ToString('N'))
try {
    $work = Join-Path $tmp 'work'
    New-Item -ItemType Directory -Force -Path (Join-Path $work 'logs') | Out-Null
    $receiptPath = Join-Path $work 'usb-media.json'
    Set-Content -LiteralPath $receiptPath -Encoding utf8 -Value '{"schemaVersion":"winmint.usb-media/v1","layout":{"partitionStyle":"GPT","boot":{"fileSystem":"FAT32"},"payload":{"fileSystem":"NTFS"}},"files":[]}'
    $receiptSha = (Get-FileHash -LiteralPath $receiptPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $work 'logs\digests.json') -Encoding utf8 `
        -Value (@{ 'usbMedia.sha256' = $receiptSha } | ConvertTo-Json)
    $read = Read-WinMintUsbReceipt -WorkDirectory $work
    if ($read.Sha256 -cne $receiptSha) { throw 'receipt digest binding' }
    Remove-Item -LiteralPath (Join-Path $work 'logs\digests.json') -Force
    Assert-Throws { Read-WinMintUsbReceipt -WorkDirectory $work } 'Digest map missing'

    Set-Content -LiteralPath (Join-Path $work 'logs\digests.json') -Encoding utf8 `
        -Value (@{ 'usbMedia.sha256' = $receiptSha } | ConvertTo-Json)
    $media = Join-Path $work 'media'
    New-Item -ItemType Directory -Force -Path $media | Out-Null
    $boundEmpty = Get-WinMintUsbBoundReceipt -WorkDirectory $work
    if ($boundEmpty.Receipt.Sha256 -cne $receiptSha) { throw 'bound receipt digest binding' }
    if ($boundEmpty.MediaDir -cne $media) { throw 'bound receipt media directory' }

    $source = Join-Path $tmp 'source'
    $boot = Join-Path $tmp 'boot'
    $payload = Join-Path $tmp 'payload'
    New-Item -ItemType Directory -Force -Path (Join-Path $source 'efi\boot'), $boot, $payload | Out-Null
    $sourceFile = Join-Path $source 'efi\boot\bootaa64.efi'
    Set-Content -LiteralPath $sourceFile -Value 'fixture' -Encoding utf8 -NoNewline
    $sha = (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $receipt = [pscustomobject]@{
        Document = [pscustomobject]@{
            files = @([pscustomobject]@{
                    path = 'efi/boot/bootaa64.efi'
                    destination = 'both'
                    length = (Get-Item $sourceFile).Length
                    sha256 = $sha
                })
        }
    }
    $bothRoots = @(Get-WinMintUsbEntryRoot -Destination 'both' -BootRoot $boot -PayloadRoot $payload)
    if ($bothRoots.Count -ne 2 -or $bothRoots[0] -cne $boot -or $bothRoots[1] -cne $payload) {
        throw 'both-destination roots must be boot then payload'
    }
    Assert-WinMintUsbReceiptSource -MediaDir $source -Receipt $receipt
    Copy-WinMintUsbReceiptContent -MediaDir $source -BootRoot $boot -PayloadRoot $payload -Receipt $receipt
    Test-WinMintUsbReceiptContent -BootRoot $boot -PayloadRoot $payload -Receipt $receipt
    if (-not (Test-Path -LiteralPath (Join-Path $boot 'efi\boot\bootaa64.efi') -PathType Leaf)) {
        throw 'both-destination must land on the boot root'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $payload 'efi\boot\bootaa64.efi') -PathType Leaf)) {
        throw 'both-destination must land on the payload root'
    }
    Set-Content -LiteralPath (Join-Path $payload 'efi\boot\bootaa64.efi') -Value 'changed' -Encoding utf8
    Assert-Throws {
        Test-WinMintUsbReceiptContent -BootRoot $boot -PayloadRoot $payload -Receipt $receipt
    } 'target (length|digest) mismatch'

    $payloadOnlySource = Join-Path $tmp 'payload-only-source'
    $payloadOnlyBoot = Join-Path $tmp 'payload-only-boot'
    $payloadOnlyPayload = Join-Path $tmp 'payload-only-payload'
    New-Item -ItemType Directory -Force -Path (Join-Path $payloadOnlySource 'sources'), $payloadOnlyBoot, $payloadOnlyPayload | Out-Null
    $installFile = Join-Path $payloadOnlySource 'sources\install.wim'
    Set-Content -LiteralPath $installFile -Value 'install-fixture' -Encoding utf8 -NoNewline
    $installSha = (Get-FileHash -LiteralPath $installFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $payloadOnlyReceipt = [pscustomobject]@{
        Document = [pscustomobject]@{
            files = @([pscustomobject]@{
                    path = 'sources/install.wim'
                    destination = 'payload'
                    length = (Get-Item $installFile).Length
                    sha256 = $installSha
                })
        }
    }
    $payloadRoots = @(Get-WinMintUsbEntryRoot -Destination 'payload' -BootRoot $payloadOnlyBoot -PayloadRoot $payloadOnlyPayload)
    if ($payloadRoots.Count -ne 1 -or $payloadRoots[0] -cne $payloadOnlyPayload) {
        throw 'payload-only destination roots must be payload alone'
    }
    Assert-WinMintUsbReceiptSource -MediaDir $payloadOnlySource -Receipt $payloadOnlyReceipt
    Copy-WinMintUsbReceiptContent -MediaDir $payloadOnlySource -BootRoot $payloadOnlyBoot `
        -PayloadRoot $payloadOnlyPayload -Receipt $payloadOnlyReceipt
    Test-WinMintUsbReceiptContent -BootRoot $payloadOnlyBoot -PayloadRoot $payloadOnlyPayload `
        -Receipt $payloadOnlyReceipt
    if (Test-Path -LiteralPath (Join-Path $payloadOnlyBoot 'sources\install.wim')) {
        throw 'payload-only destination must not land on the boot root'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $payloadOnlyPayload 'sources\install.wim') -PathType Leaf)) {
        throw 'payload-only destination must land on the payload root'
    }

    Set-Content -LiteralPath $sourceFile -Value 'staged-changed' -Encoding utf8 -NoNewline
    Assert-Throws {
        Assert-WinMintUsbReceiptSource -MediaDir $source -Receipt $receipt
    } 'source (length|digest) changed'

    Assert-Throws {
        Resolve-WinMintUsbEntryPath -Root $payload -RelativePath '../escape'
    } '(normalized|escapes)'
    $volumeRoot = '\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}\'
    $volumeFile = Resolve-WinMintUsbEntryPath -Root $volumeRoot -RelativePath 'efi/boot/bootaa64.efi'
    if ($volumeFile -cne '\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}\efi\boot\bootaa64.efi') {
        throw "volume root join failed: $volumeFile"
    }
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

$writer = Get-Content -LiteralPath (Join-Path $repo 'servicing\Write-UsbMedia.ps1') -Raw -Encoding utf8
if ($writer -match 'evidence\.json|outputIso') {
    throw 'USB write must bind usb-media.json, not ImageEvidence or the Output ISO'
}
if ($writer -match 'PhysicalDrive|WriteAllBytes') { throw 'writer must not raw-write a physical drive' }
if ($writer -notmatch 'UsbMediaLayout\.ps1') {
    throw 'Write-UsbMedia must dot-source UsbMediaLayout.ps1'
}
if ($writer -notmatch 'Get-WinMintUsbBoundReceipt') {
    throw 'Write-UsbMedia must take the bound receipt from UsbMediaLayout'
}
$recheckAt = $writer.IndexOf('Assert-WinMintUsbIdentityUnchanged', [StringComparison]::Ordinal)
$clearAt = $writer.LastIndexOf('Clear-Disk', [StringComparison]::Ordinal)
if ($recheckAt -lt 0 -or $clearAt -lt 0 -or $recheckAt -ge $clearAt) {
    throw 'writer must recheck identity before Clear-Disk'
}
$probeImage = Get-Content -LiteralPath (Join-Path $repo 'tools\usb\New-UsbMediaTestImage.ps1') -Raw -Encoding utf8
if ($probeImage -notmatch 'Get-WinMintUsbBoundReceipt') {
    throw 'New-UsbMediaTestImage must take the bound receipt from UsbMediaLayout'
}
$layoutPath = Join-Path $repo 'servicing\UsbMediaLayout.ps1'
$layout = Get-Content -LiteralPath $layoutPath -Raw -Encoding utf8
if ($layout -match 'DestructiveToken|Clear-Disk') {
    throw 'USB layout must not own the destructive token or Clear-Disk'
}
if ($layout -match 'BusType') {
    throw 'USB layout must not require a USB bus'
}
if ($writer -match 'winmint-install\.txt' -or $layout -match 'winmint-install\.txt') {
    throw 'USB publish must not plant winmint-install.txt; the maintainer places that file'
}
$copyAt = $layout.IndexOf('function Copy-WinMintUsbReceiptContent', [StringComparison]::Ordinal)
$testAt = $layout.IndexOf('function Test-WinMintUsbReceiptContent', [StringComparison]::Ordinal)
$rootsAt = $layout.IndexOf('function Get-WinMintUsbEntryRoot', [StringComparison]::Ordinal)
if ($rootsAt -lt 0 -or $copyAt -lt 0 -or $testAt -lt 0) {
    throw 'USB layout must own copy, verify, and shared entry-root placement'
}
$copyBody = $layout.Substring($copyAt, $testAt - $copyAt)
if ($copyBody -notmatch 'Get-WinMintUsbEntryRoot') {
    throw 'copy must use the shared entry-root placement helper'
}
$testBody = $layout.Substring($testAt)
$nextFn = $testBody.IndexOf("`nfunction ", 1)
if ($nextFn -gt 0) { $testBody = $testBody.Substring(0, $nextFn) }
if ($testBody -notmatch 'Get-WinMintUsbEntryRoot') {
    throw 'verify must use the shared entry-root placement helper'
}
if (($copyBody -split 'destination -ceq').Count -gt 1 -or ($testBody -split 'destination -ceq').Count -gt 1) {
    throw 'copy and verify must not re-interpret destination spelling'
}
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($layoutPath, [ref] $tokens, [ref] $parseErrors)
if ($parseErrors.Count -gt 0) { throw "USB layout parser errors: $($parseErrors -join '; ')" }
if ($null -ne $ast.ParamBlock) { throw 'USB layout file must not have a param block' }
$topLevel = @($ast.EndBlock.Statements | Where-Object {
        $_ -isnot [System.Management.Automation.Language.FunctionDefinitionAst]
    })
if ($topLevel.Count -gt 0) { throw 'USB layout file must contain functions only' }

Write-Output 'Test-WriteUsbMedia ok'
exit 0
