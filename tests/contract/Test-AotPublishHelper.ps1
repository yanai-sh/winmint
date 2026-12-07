#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$helperPath = Join-Path $repo 'tools\host\Invoke-WinMintAotPublish.ps1'
. $helperPath -DotSourceOnly

function New-MockFile {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [string] $Content = ''
    )
    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    [System.IO.File]::WriteAllText($Path, $Content)
}

function New-SyntheticPeFile {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [uint16] $Machine
    )
    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    $bytes = [byte[]]::new(0x90)
    $bytes[0] = [byte][char]'M'
    $bytes[1] = [byte][char]'Z'
    [BitConverter]::GetBytes([int32]0x80).CopyTo($bytes, 0x3C)
    $bytes[0x80] = [byte][char]'P'
    $bytes[0x81] = [byte][char]'E'
    $bytes[0x82] = 0
    $bytes[0x83] = 0
    [BitConverter]::GetBytes($Machine).CopyTo($bytes, 0x84)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('winmint-aot-publish-' + [guid]::NewGuid().ToString('N'))
try {
    # Case 1: VS2022 (14.44 ARM64 libs + 14.44 linker) + VS18 (14.51 Hostarm64\x64 linker, no ARM64 libs).
    $vs2022 = Join-Path $root 'vs2022\BuildTools'
    $vs18 = Join-Path $root 'vs18\BuildTools'

    $expectedVcVars = Join-Path $vs2022 'VC\Auxiliary\Build\vcvarsall.bat'
    New-MockFile -Path $expectedVcVars -Content '@echo off'
    New-MockFile -Path (Join-Path $vs2022 'VC\Tools\MSVC\14.44.35207\lib\arm64\libcmt.lib')
    New-MockFile -Path (Join-Path $vs2022 'VC\Tools\MSVC\14.44.35207\bin\Hostarm64\arm64\link.exe')

    $expectedLinkerDir = Join-Path $vs18 'VC\Tools\MSVC\14.51.36231\bin\Hostarm64\x64'
    New-MockFile -Path (Join-Path $vs18 'VC\Auxiliary\Build\vcvarsall.bat') -Content '@echo off'
    New-MockFile -Path (Join-Path $expectedLinkerDir 'link.exe')

    $splitResult = Resolve-WinMintArm64LinkerToolchain -InstallRoots @($vs2022, $vs18) -Runtime 'win-arm64'
    if (-not $splitResult.UseEnvironmentalTools) {
        throw 'Test-AotPublishHelper: split VS2022+VS18 toolchain must set UseEnvironmentalTools = $true'
    }
    if ($splitResult.VcVarsAllPath -cne $expectedVcVars) {
        throw "Test-AotPublishHelper: expected VS2022 vcvarsall '$expectedVcVars', got '$($splitResult.VcVarsAllPath)'"
    }
    if ($splitResult.VcVarsArch -cne 'arm64') {
        throw "Test-AotPublishHelper: expected VcVarsArch 'arm64', got '$($splitResult.VcVarsArch)'"
    }
    if ($splitResult.LinkerDirectory -cne $expectedLinkerDir) {
        throw "Test-AotPublishHelper: expected VS18 linker dir '$expectedLinkerDir', got '$($splitResult.LinkerDirectory)'"
    }
    if ($splitResult.LinkerVersion -ne [version]'14.51.36231') {
        throw "Test-AotPublishHelper: expected linker version 14.51.36231, got '$($splitResult.LinkerVersion)'"
    }
    if ($splitResult.Arm64LibsVersion -ne [version]'14.44.35207') {
        throw "Test-AotPublishHelper: expected ARM64 libs version 14.44.35207, got '$($splitResult.Arm64LibsVersion)'"
    }
    if (@($splitResult.ExtraMsBuildArgs) -notcontains '-p:IlcUseEnvironmentalTools=true') {
        throw 'Test-AotPublishHelper: split toolchain must pass -p:IlcUseEnvironmentalTools=true'
    }

    # Case 2: Unified newer toolchain (14.51 ARM64 libs + 14.51 linker) uses standard publish.
    $vs18Unified = Join-Path $root 'vs18-unified\BuildTools'
    New-MockFile -Path (Join-Path $vs18Unified 'VC\Auxiliary\Build\vcvarsall.bat') -Content '@echo off'
    New-MockFile -Path (Join-Path $vs18Unified 'VC\Tools\MSVC\14.51.36231\lib\arm64\libcmt.lib')
    New-MockFile -Path (Join-Path $vs18Unified 'VC\Tools\MSVC\14.51.36231\bin\Hostarm64\arm64\link.exe')

    $unifiedResult = Resolve-WinMintArm64LinkerToolchain -InstallRoots @($vs2022, $vs18Unified) -Runtime 'win-arm64'
    if ($unifiedResult.UseEnvironmentalTools) {
        throw 'Test-AotPublishHelper: unified 14.51 toolchain must set UseEnvironmentalTools = $false'
    }
    if ($unifiedResult.Arm64LibsVersion -ne [version]'14.51.36231') {
        throw "Test-AotPublishHelper: unified ARM64 libs version mismatch: $($unifiedResult.Arm64LibsVersion)"
    }
    if ($unifiedResult.LinkerVersion -ne [version]'14.51.36231') {
        throw "Test-AotPublishHelper: unified linker version mismatch: $($unifiedResult.LinkerVersion)"
    }
    if (@($unifiedResult.ExtraMsBuildArgs).Count -ne 0) {
        throw 'Test-AotPublishHelper: unified toolchain must not pass IlcUseEnvironmentalTools'
    }

    # Case 3: PE machine verification accepts ARM64 (0xAA64) and rejects non-ARM64 (0x8664).
    $arm64Out = Join-Path $root 'out-arm64'
    $arm64Exe = Join-Path $arm64Out 'WinMint.Provisioning.exe'
    New-SyntheticPeFile -Path $arm64Exe -Machine ([uint16]0xAA64)
    if ((Get-WinMintPeMachine -Path $arm64Exe) -ne [uint16]0xAA64) {
        throw 'Test-AotPublishHelper: Get-WinMintPeMachine did not return 0xAA64'
    }
    Assert-WinMintPublishedArm64Executable -OutputDirectory $arm64Out

    $x64Out = Join-Path $root 'out-x64'
    $x64Exe = Join-Path $x64Out 'WinMint.Provisioning.exe'
    New-SyntheticPeFile -Path $x64Exe -Machine ([uint16]0x8664)
    $rejectedX64 = $false
    try {
        Assert-WinMintPublishedArm64Executable -OutputDirectory $x64Out
    }
    catch {
        $rejectedX64 = $true
        if ([string]$_.Exception.Message -notmatch '0x8664') {
            throw
        }
    }
    if (-not $rejectedX64) {
        throw 'Test-AotPublishHelper: Assert-WinMintPublishedArm64Executable must reject x64 PE'
    }
}
finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Static safety and wiring assertions.
$helperText = Get-Content -LiteralPath $helperPath -Raw -Encoding utf8
if ($helperText -match '(?i)/ignore|ignore:1322|nocortex|disable.*a53|bypass.*hazard') {
    throw 'Test-AotPublishHelper: Invoke-WinMintAotPublish.ps1 must not contain /IGNORE or hazard-bypass flags'
}

$justfileText = Get-Content -LiteralPath (Join-Path $repo 'Justfile') -Raw -Encoding utf8
$publishMatch = [regex]::Match($justfileText, '(?ms)^publish-provisioning:\r?\n(?<body>.*?)(?=^\S|\z)')
if (-not $publishMatch.Success) {
    throw 'Test-AotPublishHelper: Justfile missing publish-provisioning recipe'
}
$publishBody = $publishMatch.Groups['body'].Value
if ($publishBody -notmatch 'Invoke-WinMintAotPublish\.ps1[^\r\n]*WinMint\.WinPeApply\.csproj') {
    throw 'Test-AotPublishHelper: Justfile publish-provisioning must invoke Invoke-WinMintAotPublish.ps1 for WinMint.WinPeApply'
}
if ($publishBody -notmatch 'Invoke-WinMintAotPublish\.ps1[^\r\n]*WinMint\.Provisioning\.csproj') {
    throw 'Test-AotPublishHelper: Justfile publish-provisioning must invoke Invoke-WinMintAotPublish.ps1 for WinMint.Provisioning'
}
if ($publishBody -notmatch 'Write-WinMintSourceStamp\.ps1') {
    throw 'Test-AotPublishHelper: Justfile publish-provisioning must preserve Write-WinMintSourceStamp.ps1'
}

$releaseText = Get-Content -LiteralPath (Join-Path $repo 'tools\release\Publish-WinMintRelease.ps1') -Raw -Encoding utf8
if ($releaseText -notmatch 'Invoke-WinMintAotPublish\.ps1') {
    throw 'Test-AotPublishHelper: Publish-WinMintRelease.ps1 must invoke Invoke-WinMintAotPublish.ps1'
}
if ($releaseText -notmatch '(?ms)WinMint\.Provisioning\.csproj.*?-AdditionalArgs\s+\$publishProps') {
    throw 'Test-AotPublishHelper: Publish-WinMintRelease.ps1 must pass $publishProps to Invoke-WinMintAotPublish.ps1 for WinMint.Provisioning'
}
if ($releaseText -notmatch '(?ms)WinMint\.WinPeApply\.csproj.*?-AdditionalArgs\s+\$publishProps') {
    throw 'Test-AotPublishHelper: Publish-WinMintRelease.ps1 must pass $publishProps to Invoke-WinMintAotPublish.ps1 for WinMint.WinPeApply'
}
if ($releaseText -notmatch 'Write-WinMintSourceStamp\.ps1') {
    throw 'Test-AotPublishHelper: Publish-WinMintRelease.ps1 must preserve Write-WinMintSourceStamp.ps1'
}

Write-Output 'Test-AotPublishHelper ok'
