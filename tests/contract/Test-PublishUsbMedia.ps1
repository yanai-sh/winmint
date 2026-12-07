#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'servicing\WinPeApplyContract.ps1')
. (Join-Path $repo 'servicing\Publish-UsbMedia.ps1') `
    -MediaDir 'unused' -WorkDirectory 'unused' -UsbMediaReceiptPath 'unused' `
    -SourceIsoSha256 ('0' * 64) -WimIndex 1

function Assert-Throws {
    param([scriptblock] $Action, [string] $Pattern)
    try {
        & $Action
        throw "Expected failure matching '$Pattern'"
    }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
    }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('winmint-usb-publish-' + [guid]::NewGuid().ToString('N'))
$media = Join-Path $tmp 'media'
try {
    foreach ($dir in @('efi\boot', 'efi\microsoft\boot', 'boot', 'sources')) {
        New-Item -ItemType Directory -Force -Path (Join-Path $media $dir) | Out-Null
    }
    Set-Content -LiteralPath (Join-Path $media 'efi\boot\bootaa64.efi') -Value 'arm64' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'efi\microsoft\boot\bootmgfw.efi') -Value 'mgfw' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'efi\microsoft\boot\boot.stl') -Value 'stl' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'boot\bcd') -Value 'bcd' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'sources\boot.wim') -Value 'boot-wim' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'sources\install.wim') -Value 'install-wim' -Encoding utf8 -NoNewline
    Set-Content -LiteralPath (Join-Path $media 'sources\.winmint-boot-apply') `
        -Value (Get-WinPeApplyMarkerText) -Encoding utf8 -NoNewline

    $one = ConvertTo-WinMintUsbMediaReceipt -MediaDir $media -SourceIsoSha256 ('a' * 64) -WimIndex 3
    $two = ConvertTo-WinMintUsbMediaReceipt -MediaDir $media -SourceIsoSha256 ('a' * 64) -WimIndex 3
    $jsonOne = $one | ConvertTo-Json -Depth 8
    $jsonTwo = $two | ConvertTo-Json -Depth 8
    if ($jsonOne -cne $jsonTwo) { throw 'receipt must be deterministic' }
    if ($one.schemaVersion -cne 'winmint.usb-media/v1') { throw 'receipt schema' }
    if ($one.layout.partitionStyle -cne 'GPT') { throw 'partition style' }
    if ($one.layout.boot.fileSystem -cne 'FAT32' -or $one.layout.payload.fileSystem -cne 'NTFS') {
        throw 'partition filesystems'
    }
    $paths = @($one.files | ForEach-Object { [string] $_.path })
    $sorted = [string[]] $paths.Clone()
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    if ([string]::Join('|', $paths) -cne [string]::Join('|', $sorted)) { throw 'receipt paths not ordinal sorted' }
    $boot = @($one.files | Where-Object { $_.path -eq 'sources/boot.wim' })
    if ($boot.Count -ne 1 -or $boot[0].destination -cne 'both') { throw 'boot.wim must target both partitions' }
    $install = @($one.files | Where-Object { $_.path -eq 'sources/install.wim' })
    if ($install.Count -ne 1 -or $install[0].destination -cne 'payload') { throw 'install.wim must target payload only' }

    Remove-Item -LiteralPath (Join-Path $media 'efi\boot\bootaa64.efi') -Force
    Assert-Throws {
        ConvertTo-WinMintUsbMediaReceipt -MediaDir $media -SourceIsoSha256 ('a' * 64) -WimIndex 3
    } 'required file missing'
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

$publishPath = Join-Path $repo 'servicing\Publish-UsbMedia.ps1'
$publishText = Get-Content -LiteralPath $publishPath -Raw
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    $publishPath,
    [ref] $tokens,
    [ref] $parseErrors)
if ($parseErrors.Count -gt 0) {
    throw "Publish-UsbMedia parser errors: $($parseErrors -join '; ')"
}
$receiptFn = $ast.Find(
    {
        param($Node)
        $Node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $Node.Name -eq 'ConvertTo-WinMintUsbMediaReceipt'
    },
    $true)
if ($null -eq $receiptFn) { throw 'ConvertTo-WinMintUsbMediaReceipt missing' }
$receiptBody = $receiptFn.Body.Extent.Text
if ($receiptBody -match 'Get-WinPeApplyDefect|Invoke-WinMintDism') {
    throw 'receipt function must not call Get-WinPeApplyDefect or Invoke-WinMintDism'
}
if ($receiptBody -match '@\(\s*Get-WinMintUsbRequiredMediaPath') {
    throw 'receipt must assign Get-WinMintUsbRequiredMediaPath directly; @() wraps the returned string[] into one key'
}

$kernelAt = $publishText.IndexOf("if (`$MyInvocation.InvocationName -ne '.')", [StringComparison]::Ordinal)
if ($kernelAt -lt 0) { throw 'kernel entry missing' }
$kernel = $publishText.Substring($kernelAt)
$helperAt = $publishText.IndexOf('Invoke-WinMintDism.ps1', [StringComparison]::Ordinal)
if ($helperAt -lt $kernelAt) { throw 'Invoke-WinMintDism.ps1 must be dot-sourced from the kernel entry only' }
if ($kernel -match '@\(\s*Get-WinPeApplyDefect') {
    throw 'kernel must assign Get-WinPeApplyDefect directly; @() wraps the returned string[] and -join prints System.String[]'
}
$staticText = Get-Content -LiteralPath (Join-Path $repo 'tools\usb\Test-UsbMediaArtifact.ps1') -Raw
$patcherText = Get-Content -LiteralPath (Join-Path $repo 'servicing\Patch-BootWimApply.ps1') -Raw
$gateText = Get-Content -LiteralPath (Join-Path $repo 'tools\apply\Assert-ApplyEvidence.ps1') -Raw
foreach ($caller in @(
        @{ Name = 'publish kernel'; Text = $kernel },
        @{ Name = 'USB static verifier'; Text = $staticText },
        @{ Name = 'boot.wim patcher'; Text = $patcherText },
        @{ Name = 'apply evidence gate'; Text = $gateText })) {
    if ($caller.Text -notmatch 'Get-WinPeBootWimIndex\b') {
        throw "$($caller.Name) must call Get-WinPeBootWimIndex"
    }
    if ($caller.Text -notmatch 'Get-WinPeApplyIndexDefect\b') {
        throw "$($caller.Name) must call Get-WinPeApplyIndexDefect"
    }
    if ($caller.Text -match '\[regex\]::Matches\(\$.*,\s*''\(\?m\)\^Index') {
        throw "$($caller.Name) must not keep a private Index regex"
    }
}
if ($receiptBody -notmatch 'Get-WinMintUsbRequiredMediaPath\b') {
    throw 'receipt function must take the required media inventory from WinPeApplyContract'
}
if ($staticText -notmatch 'Get-WinPeApplyInspectRelativePath\b') {
    throw 'USB static verifier must take the apply inspect inventory from WinPeApplyContract'
}
if ($staticText -notmatch 'Get-WinMintUsbBoundReceipt\b') {
    throw 'USB static verifier must keep the shared receipt preflight'
}

function Assert-WimIndex {
    param($Actual, [int[]] $Expected, [string] $Label)
    if ($Actual -isnot [System.Array]) { throw "$Label did not return a list" }
    if ($Actual.Count -ne $Expected.Count) {
        throw "$Label count $($Actual.Count) expected $($Expected.Count)"
    }
    for ($i = 0; $i -lt $Expected.Count; $i++) {
        if ([int] $Actual[$i] -ne $Expected[$i]) {
            throw "$Label[$i] is $($Actual[$i]), expected $($Expected[$i])"
        }
    }
}

$dism = @'
Deployment Image Servicing and Management tool
Version: 10.0.26100.1

Index : 1
Name : Windows 11 Home
Architecture : ARM64
Edition : Core
ServicePack Build : 26100

Index : 3
Name : Windows 11 Pro
Architecture : ARM64
Edition : Professional
Installation : Client
ProductType : WinNT
ProductSuite : Terminal Server
ServicePack Build : 26100

The operation completed successfully.
'@
$dismIndexes = Get-WinPeWimIndex -Text $dism
Assert-WimIndex -Actual $dismIndexes -Expected ([int[]](1, 3)) -Label 'DISM'
$dismRequired = Get-WinPeBootWimIndex -Text $dism
Assert-WimIndex -Actual $dismRequired -Expected ([int[]](1, 3)) -Label 'DISM required'

# libwim-15.dll prints "Index:                  %d" (18 spaces). The exe header is
# "Image Count:    %d" and "Boot Index:     %d". Those header fields are not images.
$wimlib = @(
    'WIM Information:'
    'Image Count:' + (' ' * 4) + '2'
    'Boot Index:' + (' ' * 5) + '3'
    'Available Images:'
    'Index:' + (' ' * 18) + '1'
    'Name:                   Microsoft Windows Setup (arm64)'
    'Description:            Microsoft Windows Setup (arm64)'
    'Index:' + (' ' * 18) + '3'
    'Name:                   Microsoft Windows PE (arm64)'
    'Description:            Microsoft Windows PE (arm64)'
) -join "`n"
$wimlibIndexes = Get-WinPeWimIndex -Text $wimlib
Assert-WimIndex -Actual $wimlibIndexes -Expected ([int[]](1, 3)) -Label 'wimlib'
$wimlibRequired = Get-WinPeBootWimIndex -Text $wimlib
Assert-WimIndex -Actual $wimlibRequired -Expected ([int[]](1, 3)) -Label 'wimlib required'

$noIndex = @(
    'WIM Information:'
    'Image Count:' + (' ' * 4) + '2'
    'Boot Index:' + (' ' * 5) + '1'
    'Available Images:'
) -join "`n"
$emptyIndexes = Get-WinPeWimIndex -Text $noIndex
Assert-WimIndex -Actual $emptyIndexes -Expected ([int[]]@()) -Label 'no index lines'
Assert-Throws { Get-WinPeBootWimIndex -Text $noIndex } 'boot\.wim has no indexes'

$requiredMedia = Get-WinMintUsbRequiredMediaPath
if ($requiredMedia -isnot [string[]] -or $requiredMedia.Count -ne 6) {
    throw "required media count $($requiredMedia.Count), expected string[6]"
}
foreach ($path in @(
        'efi/boot/bootaa64.efi',
        'efi/microsoft/boot/bootmgfw.efi',
        'efi/microsoft/boot/boot.stl',
        'sources/boot.wim',
        'sources/install.wim',
        'sources/.winmint-boot-apply')) {
    if ($requiredMedia -cnotcontains $path) {
        throw "required media inventory missing $path"
    }
}

$inspectPaths = Get-WinPeApplyInspectRelativePath
if ($inspectPaths -isnot [string[]] -or $inspectPaths.Count -ne 5) {
    throw "apply inspect count $($inspectPaths.Count), expected string[5]"
}
foreach ($path in @(
        'Windows/System32/LaunchApply.cmd',
        'Windows/System32/winpeshl.ini',
        'Windows/System32/WinMintApply.exe',
        'Windows/System32/winpe.jpg',
        'Windows/System32/wpeinit.xml')) {
    if ($inspectPaths -cnotcontains $path) {
        throw "apply inspect inventory missing $path"
    }
}
$contractText = Get-Content -LiteralPath (Join-Path $repo 'servicing\WinPeApplyContract.ps1') -Raw
foreach ($leaf in @('LaunchApply.cmd', 'winpeshl.ini', 'WinMintApply.exe', 'winpe.jpg', 'wpeinit.xml')) {
    if ($contractText -notmatch [regex]::Escape("Windows\System32\$leaf") -and
        $contractText -notmatch [regex]::Escape("Windows/System32/$leaf")) {
        throw "Get-WinPeApplyDefect must still read $leaf under Windows\System32"
    }
}

$mount = Join-Path ([IO.Path]::GetTempPath()) ('winmint-apply-defect-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $mount | Out-Null
try {
    $defects = Get-WinPeApplyDefect -MountDir $mount -WorkDirectory $mount
    if ($defects -notcontains 'LaunchApply.cmd missing inside boot.wim') {
        throw "missing LaunchApply.cmd must be reported: $($defects -join '; ')"
    }
}
finally {
    Remove-Item -LiteralPath $mount -Recurse -Force -ErrorAction SilentlyContinue
}

# Multi-index fixtures: no DISM mount, no physical disk. A later index carries the defect.
$clean = Get-WinPeApplyIndexDefect -Index ([int[]](1, 3)) -InspectIndex { }
if ($clean.Count -ne 0) { throw 'clean indexes must return an empty findings collection' }

$seen = [Collections.Generic.List[int]]::new()
$later = Get-WinPeApplyIndexDefect -Index ([int[]](1, 3)) -InspectIndex {
    param([int] $Index)
    $seen.Add($Index)
    if ($Index -eq 3) {
        return , ([string[]]@('LaunchApply.cmd missing inside boot.wim'))
    }
    return , ([string[]]@())
}
if ($seen.Count -ne 2 -or $seen[0] -ne 1 -or $seen[1] -ne 3) {
    throw "later-index walk visited $($seen -join ','), expected 1,3"
}
if ($later.Count -ne 1 -or [int]$later[0].Index -ne 3) {
    throw 'later-index finding must report index 3'
}
if ($later[0].Defect -notcontains 'LaunchApply.cmd missing inside boot.wim') {
    throw "later-index finding defects: $($later[0].Defect -join '; ')"
}

$earlySeen = [Collections.Generic.List[int]]::new()
$early = Get-WinPeApplyIndexDefect -Index ([int[]](1, 3)) -InspectIndex {
    param([int] $Index)
    $earlySeen.Add($Index)
    return , ([string[]]@("defect at $Index"))
}
if ($earlySeen.Count -ne 1 -or $earlySeen[0] -ne 1) {
    throw "stop-on-first visited $($earlySeen -join ','), expected only 1"
}
if ($early.Count -ne 1 -or [int]$early[0].Index -ne 1) {
    throw 'stop-on-first finding must report index 1'
}

$viewRoot = Join-Path ([IO.Path]::GetTempPath()) ('winmint-index-views-' + [guid]::NewGuid().ToString('N'))
try {
    $cleaned = Get-WinPeApplyIndexDefect -Index ([int[]](1, 3)) -InspectIndex {
        param([int] $Index)
        $dir = Join-Path $viewRoot ([string] $Index)
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        try {
            if ($Index -eq 3) {
                return , ([string[]]@('LaunchApply.cmd missing inside boot.wim'))
            }
            return , ([string[]]@())
        }
        finally {
            Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    if ($cleaned.Count -ne 1 -or [int]$cleaned[0].Index -ne 3) {
        throw 'cleanup fixture must still report index 3'
    }
    if (Test-Path -LiteralPath $viewRoot) {
        $left = @(Get-ChildItem -LiteralPath $viewRoot -Force -ErrorAction SilentlyContinue)
        if ($left.Count -gt 0) {
            throw 'temporary index views were not cleaned up'
        }
    }
}
finally {
    Remove-Item -LiteralPath $viewRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output 'Test-PublishUsbMedia ok'
exit 0
