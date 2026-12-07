#requires -Version 7.6
<#
.SYNOPSIS
  Publish a WinMint Native AOT project with ARM64 MSVC linker resolution.
.DESCRIPTION
  Resolves the Visual Studio ARM64 library toolchain and the newest installed
  MSVC link.exe. When a newer MSVC linker is installed side-by-side with an
  older VS ARM64 library toolchain, initializes vcvarsall.bat arm64, prepends
  the newer linker directory to PATH, and passes -p:IlcUseEnvironmentalTools=true
  so ARM64 AOT linking succeeds without disabling linker hazard checks.
#>
[CmdletBinding(DefaultParameterSetName = 'Publish')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Publish')]
    [string] $Project,

    [Parameter(Mandatory, ParameterSetName = 'Publish')]
    [string] $OutputDirectory,

    [Parameter(ParameterSetName = 'Publish')]
    [string] $Runtime = 'win-arm64',

    [Parameter(ParameterSetName = 'Publish')]
    [string] $Configuration = 'Release',

    [Parameter(ParameterSetName = 'Publish')]
    [string[]] $AdditionalArgs = @(),

    [Parameter(Mandatory, ParameterSetName = 'DotSource')]
    [switch] $DotSourceOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-WinMintVisualStudioInstallRoots {
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $roots = [System.Collections.Generic.List[string]]::new()

    $addRoot = {
        param([string] $Candidate)
        if ([string]::IsNullOrWhiteSpace($Candidate)) { return }
        $normalized = $Candidate.Trim().TrimEnd('\', '/')
        if ([string]::IsNullOrWhiteSpace($normalized)) { return }
        if ((Test-Path -LiteralPath $normalized -PathType Container) -and $seen.Add($normalized)) {
            $roots.Add($normalized)
        }
    }

    $programFilesRoots = [System.Collections.Generic.List[string]]::new()
    foreach ($pf in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, 'C:\Program Files (x86)', 'C:\Program Files')) {
        if (-not [string]::IsNullOrWhiteSpace($pf) -and -not $programFilesRoots.Contains($pf)) {
            $programFilesRoots.Add($pf)
        }
    }

    foreach ($pf in $programFilesRoots) {
        $vswhere = Join-Path $pf 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { continue }
        try {
            $found = & $vswhere -all -prerelease -products * -property installationPath 2>$null
            if ($LASTEXITCODE -eq 0) {
                foreach ($line in @($found)) {
                    & $addRoot ([string]$line)
                }
            }
        }
        catch {
            $null = $_
        }
    }

    foreach ($pf in $programFilesRoots) {
        $vsBase = Join-Path $pf 'Microsoft Visual Studio'
        if (-not (Test-Path -LiteralPath $vsBase -PathType Container)) { continue }
        foreach ($yearDir in @(Get-ChildItem -LiteralPath $vsBase -Directory -ErrorAction SilentlyContinue)) {
            foreach ($editionDir in @(Get-ChildItem -LiteralPath $yearDir.FullName -Directory -ErrorAction SilentlyContinue)) {
                $msvcDir = Join-Path $editionDir.FullName 'VC\Tools\MSVC'
                if (Test-Path -LiteralPath $msvcDir -PathType Container) {
                    & $addRoot $editionDir.FullName
                }
            }
        }
    }

    return $roots.ToArray()
}

function Resolve-WinMintArm64LinkerToolchain {
    param(
        [string[]] $InstallRoots,
        [string] $Runtime = 'win-arm64'
    )

    if ($Runtime -ne 'win-arm64') {
        return [pscustomobject]@{
            UseEnvironmentalTools = $false
            VcVarsAllPath         = $null
            VcVarsArch            = $null
            LinkerDirectory       = $null
            LinkerPath            = $null
            LinkerVersion         = $null
            Arm64LibsVersion      = $null
            Arm64LibsInstallRoot  = $null
            ExtraMsBuildArgs      = @()
        }
    }

    $roots = if ($PSBoundParameters.ContainsKey('InstallRoots')) {
        @($InstallRoots)
    }
    else {
        @(Get-WinMintVisualStudioInstallRoots)
    }

    $arm64LibCandidates = [System.Collections.Generic.List[object]]::new()
    $linkerCandidates = [System.Collections.Generic.List[object]]::new()
    $linkerRelativePaths = @(
        @{ RelativePath = 'bin\Hostarm64\arm64\link.exe'; HostPreference = 2 }
        @{ RelativePath = 'bin\Hostarm64\x64\link.exe'; HostPreference = 1 }
    )

    foreach ($root in $roots) {
        if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root -PathType Container)) {
            continue
        }

        $msvcRoot = Join-Path $root 'VC\Tools\MSVC'
        if (-not (Test-Path -LiteralPath $msvcRoot -PathType Container)) {
            continue
        }

        $vcVarsAll = Join-Path $root 'VC\Auxiliary\Build\vcvarsall.bat'
        $hasVcVarsAll = Test-Path -LiteralPath $vcVarsAll -PathType Leaf

        foreach ($versionDir in @(Get-ChildItem -LiteralPath $msvcRoot -Directory -ErrorAction SilentlyContinue)) {
            [version] $parsedVersion = $null
            if (-not [version]::TryParse($versionDir.Name, [ref]$parsedVersion)) {
                continue
            }

            if ($hasVcVarsAll) {
                $arm64Lib = Join-Path $versionDir.FullName 'lib\arm64\libcmt.lib'
                if (Test-Path -LiteralPath $arm64Lib -PathType Leaf) {
                    $arm64LibCandidates.Add([pscustomobject]@{
                            Version     = $parsedVersion
                            InstallRoot = $root
                            VcVarsAll   = $vcVarsAll
                            MsvcRoot    = $versionDir.FullName
                        })
                }
            }

            foreach ($probe in $linkerRelativePaths) {
                $linkPath = Join-Path $versionDir.FullName $probe.RelativePath
                if (Test-Path -LiteralPath $linkPath -PathType Leaf) {
                    $linkerCandidates.Add([pscustomobject]@{
                            Version         = $parsedVersion
                            HostPreference  = $probe.HostPreference
                            InstallRoot     = $root
                            LinkerDirectory = Split-Path -Parent $linkPath
                            LinkerPath      = $linkPath
                        })
                }
            }
        }
    }

    $bestLibs = $arm64LibCandidates |
        Sort-Object -Property @{ Expression = { $_.Version }; Descending = $true } |
        Select-Object -First 1

    $bestLinker = $linkerCandidates |
        Sort-Object -Property @(
            @{ Expression = { $_.Version -ge [version]'14.50' }; Descending = $true }
            @{ Expression = { $_.Version }; Descending = $true }
            @{ Expression = { $_.HostPreference }; Descending = $true }
        ) |
        Select-Object -First 1

    $useEnvTools = ($null -ne $bestLibs) -and ($null -ne $bestLinker) -and ($bestLinker.Version -gt $bestLibs.Version)

    return [pscustomobject]@{
        UseEnvironmentalTools = $useEnvTools
        VcVarsAllPath         = if ($null -ne $bestLibs) { $bestLibs.VcVarsAll } else { $null }
        VcVarsArch            = if ($useEnvTools) { 'arm64' } else { $null }
        LinkerDirectory       = if ($null -ne $bestLinker) { $bestLinker.LinkerDirectory } else { $null }
        LinkerPath            = if ($null -ne $bestLinker) { $bestLinker.LinkerPath } else { $null }
        LinkerVersion         = if ($null -ne $bestLinker) { $bestLinker.Version } else { $null }
        Arm64LibsVersion      = if ($null -ne $bestLibs) { $bestLibs.Version } else { $null }
        Arm64LibsInstallRoot  = if ($null -ne $bestLibs) { $bestLibs.InstallRoot } else { $null }
        ExtraMsBuildArgs      = if ($useEnvTools) { @('-p:IlcUseEnvironmentalTools=true') } else { @() }
    }
}

function Get-WinMintPeMachine {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "PE file not found: $Path"
    }

    $stream = [System.IO.File]::OpenRead($Path)
    try {
        if ($stream.Length -lt 0x40) {
            throw "File is too small to be a valid PE executable: $Path"
        }

        $reader = [System.IO.BinaryReader]::new($stream)
        try {
            $mz = $reader.ReadUInt16()
            if ($mz -ne [uint16]0x5A4D) {
                throw "Missing MZ signature in PE executable: $Path"
            }

            $null = $stream.Seek(0x3C, [System.IO.SeekOrigin]::Begin)
            $peOffset = $reader.ReadInt32()
            if ($peOffset -lt 0 -or ($peOffset + 6) -gt $stream.Length) {
                throw "Invalid PE header offset ($peOffset) in: $Path"
            }

            $null = $stream.Seek($peOffset, [System.IO.SeekOrigin]::Begin)
            $peSig = $reader.ReadUInt32()
            if ($peSig -ne [uint32]0x00004550) {
                throw "Missing PE signature in executable: $Path"
            }

            return $reader.ReadUInt16()
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-WinMintPublishedArm64Executable {
    param(
        [Parameter(Mandatory)]
        [string] $OutputDirectory
    )

    if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
        throw "Published output directory not found: $OutputDirectory"
    }

    $exes = @(Get-ChildItem -LiteralPath $OutputDirectory -Filter '*.exe' -File)
    if ($exes.Count -eq 0) {
        throw "No published .exe found in '$OutputDirectory'."
    }

    $arm64Machine = [uint16]0xAA64
    foreach ($exe in $exes) {
        $machine = Get-WinMintPeMachine -Path $exe.FullName
        if ($machine -ne $arm64Machine) {
            throw ("Published executable '{0}' has PE machine 0x{1:X4}; expected ARM64 (0xAA64)." -f $exe.FullName, $machine)
        }
    }
}

function Invoke-WinMintAotPublish {
    param(
        [Parameter(Mandatory)]
        [string] $Project,

        [Parameter(Mandatory)]
        [string] $OutputDirectory,

        [string] $Runtime = 'win-arm64',

        [string] $Configuration = 'Release',

        [string[]] $AdditionalArgs = @()
    )

    $toolchain = Resolve-WinMintArm64LinkerToolchain -Runtime $Runtime

    $dotnetArgs = [System.Collections.Generic.List[string]]::new()
    $dotnetArgs.Add('publish')
    $dotnetArgs.Add($Project)
    $dotnetArgs.Add('-c')
    $dotnetArgs.Add($Configuration)
    $dotnetArgs.Add('-r')
    $dotnetArgs.Add($Runtime)
    foreach ($arg in @($AdditionalArgs)) {
        if (-not [string]::IsNullOrWhiteSpace($arg)) {
            $dotnetArgs.Add($arg)
        }
    }
    foreach ($extra in @($toolchain.ExtraMsBuildArgs)) {
        $dotnetArgs.Add($extra)
    }
    $dotnetArgs.Add('-o')
    $dotnetArgs.Add($OutputDirectory)

    $exitCode = 0
    if ($toolchain.UseEnvironmentalTools) {
        Write-Host ("AOT publish ({0}): VS ARM64 environment ({1}) + MSVC linker ({2}) via IlcUseEnvironmentalTools" -f $Runtime, $toolchain.Arm64LibsVersion, $toolchain.LinkerVersion)
        $wrapperPath = Join-Path ([System.IO.Path]::GetTempPath()) ('winmint-aot-publish-' + [guid]::NewGuid().ToString('N') + '.cmd')
        $prevVcVars = $env:WINMINT_AOT_VCVARSALL
        $prevLinkerDir = $env:WINMINT_AOT_LINKER_DIR
        try {
            @'
@echo off
call "%WINMINT_AOT_VCVARSALL%" arm64
if errorlevel 1 exit /b %errorlevel%
set "PATH=%WINMINT_AOT_LINKER_DIR%;%PATH%"
dotnet %*
exit /b %errorlevel%
'@ | Set-Content -LiteralPath $wrapperPath -Encoding ascii

            $env:WINMINT_AOT_VCVARSALL = $toolchain.VcVarsAllPath
            $env:WINMINT_AOT_LINKER_DIR = $toolchain.LinkerDirectory
            & $wrapperPath @($dotnetArgs.ToArray())
            $exitCode = $LASTEXITCODE
        }
        finally {
            $env:WINMINT_AOT_VCVARSALL = $prevVcVars
            $env:WINMINT_AOT_LINKER_DIR = $prevLinkerDir
            if (Test-Path -LiteralPath $wrapperPath -PathType Leaf) {
                Remove-Item -LiteralPath $wrapperPath -Force -ErrorAction SilentlyContinue
            }
        }
    }
    else {
        & dotnet @($dotnetArgs.ToArray())
        $exitCode = $LASTEXITCODE
    }

    if ($exitCode -ne 0) {
        $global:LASTEXITCODE = $exitCode
        throw "AOT publish failed for '$Project' (exit code $exitCode)."
    }

    if ($Runtime -eq 'win-arm64') {
        Assert-WinMintPublishedArm64Executable -OutputDirectory $OutputDirectory
    }
}

if (-not $DotSourceOnly -and $MyInvocation.InvocationName -ne '.') {
    Invoke-WinMintAotPublish `
        -Project $Project `
        -OutputDirectory $OutputDirectory `
        -Runtime $Runtime `
        -Configuration $Configuration `
        -AdditionalArgs $AdditionalArgs
}
