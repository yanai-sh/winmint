#requires -Version 7.6
Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot 'Invoke-WinMintDism.ps1')

# SSU expansion, DISM Add-Package orchestration, boot/winre leaf lists, and RollupFix verification.

function Test-WinMintRollupFixPresent {
    param(
        [Parameter(Mandatory)] [string] $GetPackagesText,
        [Parameter(Mandatory)] [int] $Family,
        [Parameter(Mandatory)] [int] $Ubr,
        [Parameter(Mandatory)] [string] $Architecture
    )
    $arch = $Architecture.ToLowerInvariant()
    # 25H2 (26200) and 26H2 (26300) are enablement builds on the 24H2 binary train.
    # Catalog LCUs still install as Package_for_RollupFix~...~~26100.<ubr>.
    # 26H2 may also report 26200.<ubr>. Accept the WIM family plus those identities.
    $families = [System.Collections.Generic.List[int]]::new()
    [void]$families.Add($Family)
    if ($Family -eq 26200 -or $Family -eq 26300) { [void]$families.Add(26100) }
    if ($Family -eq 26300) { [void]$families.Add(26200) }
    $alt = (@($families | ForEach-Object { [regex]::Escape(("$_.$Ubr")) }) -join '|')
    $pattern = "(?im)^Package Identity\s*:\s*Package_for_RollupFix~\w+~$arch~~(?:$alt)\."
    if ($GetPackagesText -notmatch $pattern) {
        throw "DISM /Get-Packages missing RollupFix ${Family}.${Ubr} ($Architecture)"
    }
}

function Test-WinMintQualityMsuIsWim {
    param([Parameter(Mandatory)] [string] $Path)
    # Classic .msu is CAB (MSCF); large combined LCUs ship as WIM-packaged .msu (MSWIM).
    $fs = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $buf = New-Object byte[] 5
        if ($fs.Read($buf, 0, 5) -ne 5) { return $false }
        return [Text.Encoding]::ASCII.GetString($buf) -eq 'MSWIM'
    }
    finally {
        $fs.Dispose()
    }
}

function Expand-WinMintQualitySsu {
    param(
        [Parameter(Mandatory)] [string] $MsuPath,
        [Parameter(Mandatory)] [string] $Destination,
        # Injectable for contract tests — production leaves these unset.
        [scriptblock] $ExpandCab,
        [scriptblock] $ApplyWim
    )
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    if (Test-WinMintQualityMsuIsWim -Path $MsuPath) {
        # expand.exe cannot open WIM-MSUs ("Can't open input file", exit -1).
        if ($ApplyWim) {
            # Swallow helper output so it cannot pollute the returned SSU path.
            $null = & $ApplyWim $MsuPath $Destination
        }
        else {
            # Write-Host (not Write-Output): progress must not ride the success stream —
            # $ssuPath = Expand-WinMintQualitySsu … would capture it as the path (#120).
            $leaf = Split-Path -Leaf $MsuPath
            Write-Host "quality expand DISM start $leaf"
            Invoke-WinMintDism -ArgumentList @(
                '/English', '/Apply-Image', "/ImageFile:$MsuPath", '/Index:1', "/ApplyDir:$Destination") `
                -Stage 'Apply-Image-WIM-MSU'
            Write-Host "quality expand DISM ok $leaf"
        }
    }
    else {
        $expand = Join-Path $env:SystemRoot 'System32\expand.exe'
        if (-not (Test-Path -LiteralPath $expand)) { throw 'expand.exe missing' }
        if ($ExpandCab) {
            $null = & $ExpandCab $MsuPath $Destination
        }
        else {
            & $expand $MsuPath -F:* $Destination | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "expand.exe failed ($LASTEXITCODE): $MsuPath"
            }
        }
    }
    $ssu = @(Get-ChildItem -LiteralPath $Destination -Filter 'SSU-*.cab' -File -ErrorAction SilentlyContinue)
    if ($ssu.Count -lt 1) {
        foreach ($cab in @(Get-ChildItem -LiteralPath $Destination -Filter '*.cab' -File)) {
            $inner = Join-Path $Destination ($cab.BaseName + '-inner')
            New-Item -ItemType Directory -Force -Path $inner | Out-Null
            if ($ExpandCab) {
                $null = & $ExpandCab $cab.FullName $inner
            }
            else {
                $expand = Join-Path $env:SystemRoot 'System32\expand.exe'
                & $expand $cab.FullName -F:* $inner | Out-Null
            }
            $ssu += @(Get-ChildItem -LiteralPath $inner -Filter 'SSU-*.cab' -File -ErrorAction SilentlyContinue)
        }
    }
    if ($ssu.Count -lt 1) {
        throw "Combined LCU missing SSU-*.cab after expand: $MsuPath"
    }
    # Comma wrapper: one path object, even if a caller enumerates the return.
    return , [string]$ssu[0].FullName
}

function Invoke-WinMintDismAddPackage {
    param(
        [Parameter(Mandatory)] [string] $MountDir,
        [Parameter(Mandatory)] [string] $PackagePath
    )
    if (-not (Test-Path -LiteralPath $PackagePath)) {
        throw "Quality package missing: $PackagePath"
    }
    Write-Output "DISM /Add-Package $PackagePath"
    Invoke-WinMintDism -ArgumentList @('/English', "/Image:$MountDir", '/Add-Package', "/PackagePath:$PackagePath") -Stage 'Add-Package'
}

function Get-WinMintQualityPackageLeafPath {
    param(
        [Parameter(Mandatory)] [string] $PackageDir,
        [Parameter(Mandatory)] [ValidateSet('boot', 'winre')] [string] $Kind
    )
    return Join-Path $PackageDir "$Kind.packages"
}

function Test-WinMintBootWimQualityLeaf {
    param([Parameter(Mandatory)] [string] $Leaf)
    $name = $Leaf.Trim()
    if ($name -match '(?i)^SSU-.+\.cab$') { return $true }
    if ($name -match '(?i)\.msu$') { return $true }
    # Gap-fill checkpoint cumulative updates use windows11.0-kb*.cab; Setup DU uses other CAB names.
    if ($name -match '(?i)^windows11\.0-kb.+\.cab$') { return $false }
    if ($name -match '(?i)\.cab$') { return $true }
    return $false
}

function Get-WinMintQualityPackageLeaf {
    param(
        [Parameter(Mandatory)] [string] $PackageDir,
        [Parameter(Mandatory)] [ValidateSet('boot', 'winre')] [string] $Kind
    )
    $path = Get-WinMintQualityPackageLeafPath -PackageDir $PackageDir -Kind $Kind
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        return @()
    }
    return @(
        Get-Content -LiteralPath $path -Encoding utf8 |
            ForEach-Object { $_.Trim() } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    )
}

function Write-WinMintQualityPackageLeaf {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $PackageDir,
        [Parameter(Mandatory)] [ValidateSet('boot', 'winre')] [string] $Kind,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Leaf
    )
    if (-not $PSCmdlet.ShouldProcess($PackageDir, "Write $Kind package leaf list")) { return }
    New-Item -ItemType Directory -Force -Path $PackageDir | Out-Null
    $names = [System.Collections.Generic.List[string]]::new()
    foreach ($item in @($Leaf)) {
        if ([string]::IsNullOrWhiteSpace($item)) { continue }
        $name = $item.Trim()
        if ($name -match '[\\/]' -or $name -eq '.' -or $name -eq '..') {
            throw "Quality package leaf must be a filename: $name"
        }
        $names.Add($name)
    }
    Set-Content -LiteralPath (Get-WinMintQualityPackageLeafPath -PackageDir $PackageDir -Kind $Kind) `
        -Value @($names) -Encoding utf8
}

# Pure install/boot/winre leaf order: install = SSU → checkpoints → LCU;
# boot = SSU → LCU (+ Setup DU); winre = SSU (+ SafeOS DU). Checkpoints gap-fill
# install.wim only — offline WinPE rejects checkpoint CABs (DISM exit 2).
# Resolve- (not New-): returns an in-memory order, does not create files.
function Resolve-WinMintQualityPackageOrder {
    param(
        [Parameter(Mandatory)] [string] $SsuLeaf,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $CheckpointLeaves,
        [Parameter(Mandatory)] [string] $LcuLeaf,
        [string] $SetupLeaf = '',
        [string] $SafeOsLeaf = ''
    )
    $install = [System.Collections.Generic.List[string]]::new()
    $install.Add($SsuLeaf.Trim())
    foreach ($c in @($CheckpointLeaves)) {
        if (-not [string]::IsNullOrWhiteSpace($c)) { $install.Add($c.Trim()) }
    }
    $install.Add($LcuLeaf.Trim())

    $boot = [System.Collections.Generic.List[string]]::new()
    $boot.Add($SsuLeaf.Trim())
    $boot.Add($LcuLeaf.Trim())
    if (-not [string]::IsNullOrWhiteSpace($SetupLeaf)) { $boot.Add($SetupLeaf.Trim()) }

    $winre = [System.Collections.Generic.List[string]]::new()
    $winre.Add($SsuLeaf.Trim())
    if (-not [string]::IsNullOrWhiteSpace($SafeOsLeaf)) { $winre.Add($SafeOsLeaf.Trim()) }

    return [pscustomobject]@{
        Install = @($install)
        Boot    = @($boot)
        WinRe   = @($winre)
    }
}

function Invoke-WinMintQualityPackagesApply {
    <#
      Order → Add-Package loop → RollupFix verify → write boot/winre leaf files.
      Inject AddPackage / GetPackages for contract tests (no live DISM).
    #>
    param(
        [Parameter(Mandatory)] [string] $MountDir,
        [Parameter(Mandatory)] [string] $PackageDir,
        [Parameter(Mandatory)] [string] $SsuLeaf,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $CheckpointLeaves,
        [Parameter(Mandatory)] [string] $LcuLeaf,
        [string] $SetupLeaf = '',
        [string] $SafeOsLeaf = '',
        [Parameter(Mandatory)] [int] $Family,
        [Parameter(Mandatory)] [int] $PackageUbr,
        [string] $Architecture = 'ARM64',
        [scriptblock] $AddPackage,
        [scriptblock] $GetPackages
    )
    $order = Resolve-WinMintQualityPackageOrder -SsuLeaf $SsuLeaf -CheckpointLeaves $CheckpointLeaves `
        -LcuLeaf $LcuLeaf -SetupLeaf $SetupLeaf -SafeOsLeaf $SafeOsLeaf

    foreach ($leaf in @($order.Install)) {
        $pkg = Join-Path $PackageDir $leaf
        if ($AddPackage) {
            & $AddPackage $MountDir $pkg
        }
        else {
            Invoke-WinMintDismAddPackage -MountDir $MountDir -PackagePath $pkg
        }
    }

    if ($GetPackages) {
        $packages = [string](& $GetPackages $MountDir)
    }
    else {
        $packages = Invoke-WinMintDism -ArgumentList @('/English', "/Image:$MountDir", '/Get-Packages') -Stage 'Get-Packages' -PassThruText
    }
    Test-WinMintRollupFixPresent -GetPackagesText $packages -Family $Family -Ubr $PackageUbr -Architecture $Architecture

    Write-WinMintQualityPackageLeaf -PackageDir $PackageDir -Kind boot -Leaf @($order.Boot)
    Write-WinMintQualityPackageLeaf -PackageDir $PackageDir -Kind winre -Leaf @($order.WinRe)
    return $order
}
