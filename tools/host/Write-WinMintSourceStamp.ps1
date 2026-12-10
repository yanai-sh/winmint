#requires -Version 7.6
<#
.SYNOPSIS
  Write a source-tree SHA-256 beside a published exe. Same bytes as ImageServicing.ComputeSourceTreeDigest.
#>
param(
    [string] $Exe,
    [string[]] $SourceRoots
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-WinMintBuildOutputPath {
    param([Parameter(Mandatory)] [string] $Path)

    $sep = [IO.Path]::DirectorySeparatorChar
    return $Path.Contains("${sep}obj${sep}", [StringComparison]::Ordinal) -or
        $Path.Contains("${sep}bin${sep}", [StringComparison]::Ordinal)
}

function Add-WinMintEmbeddedResourcesFromProject {
    param(
        [Parameter(Mandatory)] [string] $Root,
        [Parameter(Mandatory)] [string] $Project,
        [Parameter(Mandatory)] [string] $CsprojPath,
        [Parameter(Mandatory)] [System.Collections.Generic.Dictionary[string, string]] $FilesByKey
    )

    $csprojDir = [IO.Path]::GetDirectoryName($CsprojPath)
    if ([string]::IsNullOrWhiteSpace($csprojDir)) {
        return
    }

    try {
        $doc = [System.Xml.Linq.XDocument]::Load($CsprojPath)
    }
    catch [System.Xml.XmlException], [System.IO.IOException], [System.UnauthorizedAccessException] {
        return
    }

    $splitOptions = [StringSplitOptions]::RemoveEmptyEntries -bor [StringSplitOptions]::TrimEntries
    foreach ($element in $doc.Descendants()) {
        if (-not $element.Name.LocalName.Equals('EmbeddedResource', [StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        $includeAttr = $element.Attribute('Include')
        $include = if ($null -ne $includeAttr) { $includeAttr.Value } else { $null }
        if ([string]::IsNullOrWhiteSpace($include)) {
            continue
        }

        foreach ($rawItem in $include.Split([char]';', $splitOptions)) {
            if ($rawItem.Contains('*', [StringComparison]::Ordinal) -or $rawItem.Contains('?', [StringComparison]::Ordinal)) {
                continue
            }

            $resolved = [IO.Path]::GetFullPath([IO.Path]::Combine($csprojDir, $rawItem))
            if (-not [IO.File]::Exists($resolved)) {
                continue
            }

            $relative = [IO.Path]::GetRelativePath($Root, $resolved).Replace('\', '/')
            $FilesByKey["$Project/$relative"] = $resolved
        }
    }
}

function Get-WinMintSourceTreeDigest {
    param([Parameter(Mandatory)] [string[]] $Roots)

    $filesByKey = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($root in $Roots) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        $project = [IO.DirectoryInfo]::new($root).Name
        foreach ($file in [IO.Directory]::EnumerateFiles($root, '*', [IO.SearchOption]::AllDirectories)) {
            if (Test-WinMintBuildOutputPath -Path $file) {
                continue
            }

            $fileName = [IO.Path]::GetFileName($file)
            $isCsproj = $fileName.EndsWith('.csproj', [StringComparison]::OrdinalIgnoreCase)
            $include = $fileName.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase) -or
                $isCsproj -or
                $fileName.Equals('NativeMethods.txt', [StringComparison]::OrdinalIgnoreCase) -or
                $fileName.Equals('NativeMethods.json', [StringComparison]::OrdinalIgnoreCase)
            if (-not $include) {
                continue
            }

            $relative = [IO.Path]::GetRelativePath($root, $file).Replace('\', '/')
            $filesByKey["$project/$relative"] = $file

            if ($isCsproj) {
                Add-WinMintEmbeddedResourcesFromProject -Root $root -Project $project -CsprojPath $file -FilesByKey $filesByKey
            }
        }
    }

    $ordered = [System.Collections.Generic.List[System.Collections.Generic.KeyValuePair[string, string]]]::new($filesByKey)
    $ordered.Sort([System.Comparison[System.Collections.Generic.KeyValuePair[string, string]]]{
            param($left, $right)
            [string]::CompareOrdinal($left.Key, $right.Key)
        })

    $sha = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    try {
        $nl = [byte[]](10)
        foreach ($entry in $ordered) {
            $sha.AppendData([Text.Encoding]::UTF8.GetBytes($entry.Key))
            $sha.AppendData($nl)
            $sha.AppendData([IO.File]::ReadAllBytes($entry.Value))
            $sha.AppendData($nl)
        }
        return [Convert]::ToHexString($sha.GetHashAndReset()).ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Write-WinMintSourceStamp {
    param(
        [Parameter(Mandatory)] [string] $Exe,
        [Parameter(Mandatory)] [string[]] $SourceRoots
    )

    $digest = Get-WinMintSourceTreeDigest -Roots $SourceRoots
    [IO.File]::WriteAllText("$Exe.sha256", $digest)
}

function Test-WinMintPublishedStampCurrent {
    param(
        [Parameter(Mandatory)] [string] $Exe,
        [Parameter(Mandatory)] [string[]] $SourceRoots
    )

    if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { return $false }
    $present = @($SourceRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container })
    if ($present.Count -eq 0) { return $true }
    $stamp = "$Exe.sha256"
    if (-not (Test-Path -LiteralPath $stamp -PathType Leaf)) { return $false }
    $expected = (Get-Content -LiteralPath $stamp -Raw).Trim()
    $actual = Get-WinMintSourceTreeDigest -Roots $present
    return $expected -ceq $actual
}

if ($MyInvocation.InvocationName -ne '.') {
    if ([string]::IsNullOrWhiteSpace($Exe) -or $null -eq $SourceRoots -or $SourceRoots.Count -eq 0) {
        throw 'Write-WinMintSourceStamp -Exe <path> -SourceRoots <dir>[,<dir>]'
    }
    Write-WinMintSourceStamp -Exe $Exe -SourceRoots $SourceRoots
}
