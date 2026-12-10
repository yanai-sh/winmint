#requires -Version 7.6
Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot 'Write-ServicingProgress.ps1')
. (Join-Path $PSScriptRoot 'Invoke-WinMintDownload.ps1')
. (Join-Path $PSScriptRoot 'QualityCatalogClient.ps1')

# Quality-update payload acquisition (BITS + fixture) and content-addressed cache helpers.

function Save-WinMintCatalogPayload {
    param(
        [Parameter(Mandatory)] [string] $Uri,
        [Parameter(Mandatory)] [string] $Destination
    )
    if (-not (Test-WinMintDownloadWindowsupdateUri -Uri $Uri)) {
        throw "Quality download host is not a Catalog payload CDN: $Uri"
    }
    # Write-Host (via default OnLog, never Write-Output): progress must not ride the success stream —
    # $tmp = Invoke-WinMintCatalogQualityAcquire … → Save-WinMintQualityCacheFile -SourcePath
    # would receive Object[] and fail [string] bind (EndInvoke / smoke AddQualityUpdates).
    Invoke-WinMintBitsDownload `
        -Uri $Uri `
        -Destination $Destination `
        -JobPrefix 'WinMintQuality-' `
        -Label 'quality BITS' `
        -Attempts 1 `
        -OnProgress { param($status) Write-WinMintHostProgress -Activity 'Catalog BITS' -Status $status }
}

# Acquire adapters: produce a staged payload path; Get-WinMintCatalogPayload saves into quality-cache.
# Catalog = DownloadDialog + BITS; Fixture = local copy (contract miss path, no network/admin).
function Invoke-WinMintCatalogQualityAcquire {
    param(
        [Parameter(Mandatory)] [string] $UpdateId,
        [Parameter(Mandatory)] [string] $Kb,
        [Parameter(Mandatory)] [string] $StagingDir
    )
    Write-Host "quality download $Kb"
    $dialog = Invoke-WinMintCatalogDownloadDialog -UpdateId $UpdateId
    $url = Select-WinMintCatalogMsuUrl -Urls (ConvertFrom-WinMintCatalogDownloadDialog -Text $dialog) -Kb $Kb
    $leaf = [IO.Path]::GetFileName(([uri]$url).AbsolutePath)
    if ([string]::IsNullOrWhiteSpace($leaf)) { $leaf = "$Kb.msu" }
    if (-not (Test-WinMintQualityKbLeaf -Name $leaf -Kb $Kb)) {
        throw "Catalog payload leaf is not ${Kb}: $leaf"
    }
    $tmp = Join-Path $StagingDir $leaf
    Save-WinMintCatalogPayload -Uri $url -Destination $tmp
    return $tmp
}

function Invoke-WinMintFixtureQualityAcquire {
    param(
        [Parameter(Mandatory)] [string] $FixturePath,
        [Parameter(Mandatory)] [string] $Kb,
        [Parameter(Mandatory)] [string] $StagingDir
    )
    if (-not (Test-Path -LiteralPath $FixturePath -PathType Leaf)) {
        throw "Quality fixture payload missing: $FixturePath"
    }
    $leaf = Split-Path -Leaf $FixturePath
    if (-not (Test-WinMintQualityKbLeaf -Name $leaf -Kb $Kb)) {
        throw "Fixture payload leaf is not ${Kb}: $leaf"
    }
    New-Item -ItemType Directory -Force -Path $StagingDir | Out-Null
    $tmp = Join-Path $StagingDir $leaf
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    Copy-Item -LiteralPath $FixturePath -Destination $tmp -Force
    return $tmp
}

function Get-WinMintCatalogPayload {
    param(
        [Parameter(Mandatory)] [string] $UpdateId,
        [Parameter(Mandatory)] [string] $CacheRoot,
        [Parameter(Mandatory)] [string] $Kb,
        [Parameter(Mandatory)] [string] $Architecture,
        [Parameter(Mandatory)] [string] $StagingDir,
        # Injectable acquire — contract tests use fixture; production leaves unset (Catalog+BITS).
        [scriptblock] $Acquire
    )
    $cached = Resolve-WinMintCachedQualityFile -CacheRoot $CacheRoot -Kb $Kb -Architecture $Architecture
    if ($cached) {
        $mb = [math]::Round((Get-Item -LiteralPath $cached).Length / 1MB)
        Write-Host "quality-cache hit $Kb ${mb}MB $(Split-Path -Leaf $cached)"
        return $cached
    }
    if ($Acquire) {
        $tmp = & $Acquire $UpdateId $Kb $Architecture $StagingDir
    }
    else {
        $tmp = Invoke-WinMintCatalogQualityAcquire -UpdateId $UpdateId -Kb $Kb -StagingDir $StagingDir
    }
    # Last object only — stray success-stream lines must not become -SourcePath.
    $path = [string](@($tmp)[-1])
    if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Catalog acquire did not yield a payload file path (got: $tmp)"
    }
    return (Save-WinMintQualityCacheFile -CacheRoot $CacheRoot -Kb $Kb -Architecture $Architecture -SourcePath $path).Path
}

function Resolve-WinMintCachedQualityFile {
    param(
        [Parameter(Mandatory)] [string] $CacheRoot,
        [Parameter(Mandatory)] [string] $Kb,
        [Parameter(Mandatory)] [string] $Architecture,
        [string] $Sha256
    )
    $arch = $Architecture.ToLowerInvariant()
    $kbLeaf = $Kb.ToUpperInvariant()
    if (-not [string]::IsNullOrWhiteSpace($Sha256)) {
        $dir = Join-Path $CacheRoot "$kbLeaf\$arch\$($Sha256.ToLowerInvariant())"
        $hit = Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.msu', '.cab' -and (Test-WinMintQualityKbLeaf -Name $_.Name -Kb $Kb) } |
            Select-Object -First 1
        if ($null -ne $hit) { return [string]$hit.FullName }
        if (Test-Path -LiteralPath $dir) {
            Move-WinMintInvalidQualityCacheEntry -EntryPath $dir -CacheRoot $CacheRoot
        }
        return $null
    }
    $base = Join-Path $CacheRoot "$kbLeaf\$arch"
    if (-not (Test-Path -LiteralPath $base)) { return $null }
    $hits = @(
        Get-ChildItem -LiteralPath $base -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.msu', '.cab' }
    )
    $matched = @($hits | Where-Object { Test-WinMintQualityKbLeaf -Name $_.Name -Kb $Kb })
    $unmatched = @($hits | Where-Object { -not (Test-WinMintQualityKbLeaf -Name $_.Name -Kb $Kb) })
    $matchedDirs = @($matched | ForEach-Object { $_.DirectoryName } | Select-Object -Unique)
    $poisonDirs = @(
        $unmatched |
            ForEach-Object { $_.DirectoryName } |
            Select-Object -Unique |
            Where-Object { $matchedDirs -notcontains $_ }
    )
    foreach ($dir in $poisonDirs) {
        Move-WinMintInvalidQualityCacheEntry -EntryPath $dir -CacheRoot $CacheRoot
    }
    if ($matched.Count -ge 1) { return [string]$matched[0].FullName }
    return $null
}

function Move-WinMintInvalidQualityCacheEntry {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $EntryPath,
        [Parameter(Mandatory)] [string] $CacheRoot
    )
    if (-not (Test-Path -LiteralPath $EntryPath)) { return }
    if (-not $PSCmdlet.ShouldProcess($EntryPath, 'Quarantine invalid quality-cache entry')) { return }
    $dir = $EntryPath
    if (Test-Path -LiteralPath $EntryPath -PathType Leaf) {
        $dir = Split-Path -Parent $EntryPath
    }
    $stamp = [datetime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
    $name = (Split-Path -Leaf $dir) + '.invalid-' + $stamp + '-' + [guid]::NewGuid().ToString('N')
    $qroot = Join-Path $CacheRoot 'quarantine'
    New-Item -ItemType Directory -Force -Path $qroot | Out-Null
    $dest = Join-Path $qroot $name
    try {
        Move-Item -LiteralPath $dir -Destination $dest
    }
    catch {
        Write-Verbose "quality-cache quarantine skipped: $($_.Exception.Message)"
    }
}

function Save-WinMintQualityCacheFile {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $CacheRoot,
        [Parameter(Mandatory)] [string] $Kb,
        [Parameter(Mandatory)] [string] $Architecture,
        [Parameter(Mandatory)] [string] $SourcePath
    )
    $sha = (Get-FileHash -LiteralPath $SourcePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $leaf = Split-Path -Leaf $SourcePath
    if (-not (Test-WinMintQualityKbLeaf -Name $leaf -Kb $Kb)) {
        throw "Refuse quality-cache write: leaf is not ${Kb}: $leaf"
    }
    $arch = $Architecture.ToLowerInvariant()
    $dir = Join-Path $CacheRoot "$($Kb.ToUpperInvariant())\$arch\$sha"
    if (-not $PSCmdlet.ShouldProcess($dir, "Save quality-cache $leaf")) { return }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $dest = Join-Path $dir $leaf
    if (-not (Test-Path -LiteralPath $dest)) {
        Copy-Item -LiteralPath $SourcePath -Destination $dest -Force
    }
    return [pscustomobject]@{ Path = $dest; Sha256 = $sha }
}
