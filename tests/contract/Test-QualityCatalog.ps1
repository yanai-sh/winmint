#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'servicing\Resolve-WinMintQualityUpdate.ps1')
$fx = Join-Path $repo 'tests\fixtures\catalog'
$search25 = Get-Content -LiteralPath (Join-Path $fx 'search-25h2-mixed.html') -Raw
$searchJunk = Get-Content -LiteralPath (Join-Path $fx 'search-26h1-and-x64.html') -Raw
$details = Get-Content -LiteralPath (Join-Path $fx 'details-kb5121003.html') -Raw

$apply = Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'ARM64' -ImageUbr 8037 `
    -SearchHtml $search25 -DetailsHtml $details
if ($apply.Skipped -or $apply.Kb -ne 'KB5121003' -or $apply.PackageUbr -ne 9168 -or $apply.Label -ne '25H2') {
    throw "Test-QualityCatalog: apply $($apply.Kb) skip=$($apply.Skipped) ubr=$($apply.PackageUbr)"
}
if ($apply.Title -match '26H1|x64-based|Preview') {
    throw "Test-QualityCatalog: picked junk $($apply.Title)"
}

$searchTitleUbr = @'
<a href="javascript:void(0);" onclick="goToDetails(&quot;aaaaaaaa-bbbb-cccc-dddd-111111111111&quot;);">2026-09 Cumulative Update for Windows 11 Version 25H2 for ARM64-based Systems (KB5121003) (26200.9457)</a>
'@
$misleadingDetails = '<p>Bundled builds include 26200.9550 and 26200.9457.</p>'
$titleUbr = Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'ARM64' -ImageUbr 8037 `
    -SearchHtml $searchTitleUbr -DetailsHtml $misleadingDetails
if ($titleUbr.PackageUbr -ne 9457) {
    throw "Test-QualityCatalog: title OS UBR must beat details max scrape, got $($titleUbr.PackageUbr)"
}

$skip = Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'ARM64' -ImageUbr 9168 `
    -SearchHtml $search25 -DetailsHtml $details
if (-not $skip.Skipped -or $skip.Kb -ne 'KB5121003') {
    throw "Test-QualityCatalog: expected skip at image UBR 9168"
}

Assert-Throws -Action {
    Resolve-WinMintQualityUpdate -Version '10.0.28000.1' -Architecture 'ARM64' -ImageUbr 1 `
        -SearchHtml $search25 -DetailsHtml $details
} -ExpectedPattern 'No Catalog LCU mapping for Version family 28000' -Case 'Test-QualityCatalog: expected refuse 26H1 family'

Assert-Throws -Action {
    Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'x64' -ImageUbr 1 `
        -SearchHtml $search25 -DetailsHtml $details
} -ExpectedPattern "Quality updates require ARM64 \(got 'x64'\)" -Case 'Test-QualityCatalog: expected refuse x64'

Assert-Throws -Action {
    Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'ARM64' -ImageUbr 1 `
        -SearchHtml $searchJunk -DetailsHtml $details
} -ExpectedPattern 'Catalog had no ARM64 25H2 Security \(B-release\) Cumulative Update' -Case 'Test-QualityCatalog: expected refuse 26H1/x64-only fixture'

# 24H2 (26100) is out of product scope. Primary train is 26H2 (26300); 25H2 (26200) remains.
Assert-Throws -Action {
    Resolve-WinMintQualityUpdate -Version '10.0.26100.1' -Architecture 'ARM64' -ImageUbr 1 `
        -SearchHtml $search25 -DetailsHtml $details
} -ExpectedPattern 'No Catalog LCU mapping' -Case 'Test-QualityCatalog: family 26100 must fail closed on mapping'

# 26H2 retail ISO (family 26300) is the primary train.
$search26 = @'
<a href="javascript:void(0);" onclick="goToDetails(&quot;bbbbbbbb-cccc-dddd-eeee-222222222222&quot;);">2026-09 Cumulative Update for Windows 11 Version 26H2 for ARM64-based Systems (KB5130001) (26300.9457)</a>
'@
$apply26 = Resolve-WinMintQualityUpdate -Version '10.0.26300.9457' -Architecture 'ARM64' -ImageUbr 1 `
    -SearchHtml $search26 -DetailsHtml '<p>no extra builds</p>'
if ($apply26.Skipped -or $apply26.Label -ne '26H2' -or $apply26.Family -ne 26300 -or $apply26.Kb -ne 'KB5130001' -or $apply26.PackageUbr -ne 9457) {
    throw "Test-QualityCatalog: 26H2 apply label=$($apply26.Label) family=$($apply26.Family) kb=$($apply26.Kb) ubr=$($apply26.PackageUbr)"
}
$skip26 = Resolve-WinMintQualityUpdate -Version '10.0.26300.9457' -Architecture 'ARM64' -ImageUbr 9457 `
    -SearchHtml $search26 -DetailsHtml '<p>no extra builds</p>'
if (-not $skip26.Skipped -or $skip26.Label -ne '26H2') {
    throw 'Test-QualityCatalog: 26H2 image already at Catalog UBR must skip'
}
$rollup26 = @"
Package Identity : Package_for_RollupFix~31bf3856ad364e35~arm64~~26100.9457.1.19
State : Installed
"@
try {
    Test-WinMintRollupFixPresent -GetPackagesText $rollup26 -Family 26300 -Ubr 9457 -Architecture 'ARM64'
}
catch {
    throw "Test-QualityCatalog: 26H2 must accept RollupFix 26100.<ubr>: $($_.Exception.Message)"
}
$rollup26Own = @"
Package Identity : Package_for_RollupFix~31bf3856ad364e35~arm64~~26300.9457.1.19
State : Installed
"@
try {
    Test-WinMintRollupFixPresent -GetPackagesText $rollup26Own -Family 26300 -Ubr 9457 -Architecture 'ARM64'
}
catch {
    throw "Test-QualityCatalog: 26H2 must accept RollupFix 26300.<ubr>: $($_.Exception.Message)"
}

# 25H2 enablement: RollupFix package identity stays on 26100.<ubr> even when WIM family is 26200.
$rollup25 = @"
Package Identity : Package_for_RollupFix~31bf3856ad364e35~arm64~~26100.9168.1.19
State : Installed
"@
try {
    Test-WinMintRollupFixPresent -GetPackagesText $rollup25 -Family 26200 -Ubr 9168 -Architecture 'ARM64'
}
catch {
    throw "Test-QualityCatalog: 25H2 must accept RollupFix 26100.<ubr>: $($_.Exception.Message)"
}
Assert-Throws -Action {
    Test-WinMintRollupFixPresent -GetPackagesText $rollup25 -Family 26200 -Ubr 9168 -Architecture 'x64'
} -ExpectedPattern 'DISM /Get-Packages missing RollupFix 26200\.9168 \(x64\)' -Case 'Test-QualityCatalog: RollupFix assert must still require matching arch'
Assert-Throws -Action {
    Test-WinMintRollupFixPresent -GetPackagesText $rollup25 -Family 26200 -Ubr 9999 -Architecture 'ARM64'
} -ExpectedPattern 'DISM /Get-Packages missing RollupFix 26200\.9999 \(ARM64\)' -Case 'Test-QualityCatalog: RollupFix assert must still require matching UBR'

# Rowless Catalog page (markup change / throttle / outage) must fail closed with the
# Catalog message, not a null -Rows parameter binding error (22 Aug prove-out failure).
Assert-Throws -Action {
    Resolve-WinMintQualityUpdate -Version '10.0.26200.1' -Architecture 'ARM64' -ImageUbr 1 `
        -SearchHtml '<html><body>We did not find any results for your search.</body></html>' `
        -DetailsHtml $details
} -ExpectedPattern 'Catalog had no ARM64.*parsed 0 Catalog search rows' -Case 'Test-QualityCatalog: rowless search must throw the Catalog fail-closed message'

# Transient rowless Catalog page: search retries and recovers without caller involvement.
# Rowless attempts dump the raw HTML for forensics and warn into the stage log.
$dumpDir = Join-Path ([IO.Path]::GetTempPath()) ('winmint-quality-rowless-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dumpDir | Out-Null
try {
    $script:fetchCalls = 0
    $goodHtml = $search25
    $retried = Invoke-WinMintCatalogSearchHtml -Query 'q' -RetryDelaysSeconds @(0, 0, 0, 0) `
        -RowlessDumpDir $dumpDir -WarningAction SilentlyContinue -WarningVariable retryWarnings -Fetch {
        param($Uri)
        $script:fetchCalls++
        if ($script:fetchCalls -lt 2) { return '<html>rowless chrome page</html>' }
        return $goodHtml
    }
    if ($script:fetchCalls -ne 2) { throw "Test-QualityCatalog: expected retry after rowless page (fetches=$script:fetchCalls)" }
    $retriedRows = ConvertFrom-WinMintCatalogSearchHtml -Html $retried
    if (@($retriedRows).Count -lt 1) {
        throw 'Test-QualityCatalog: retry must return the page that parsed rows'
    }
    if (@($retryWarnings).Count -ne 1 -or $retryWarnings[0] -notmatch 'rowless \(attempt 1 of 5.*saved .*winmint-catalog-rowless-') {
        throw "Test-QualityCatalog: rowless retry must warn with attempt count and dump path, got: $retryWarnings"
    }
    $script:fetchCalls = 0
    $exhausted = Invoke-WinMintCatalogSearchHtml -Query 'q' -RetryDelaysSeconds @(0, 0, 0, 0) `
        -RowlessDumpDir $dumpDir -WarningAction SilentlyContinue -Fetch {
        param($Uri)
        $script:fetchCalls++
        return '<html>rowless chrome page</html>'
    }
    if ($script:fetchCalls -ne 5) { throw "Test-QualityCatalog: expected 5 attempts before giving up (fetches=$script:fetchCalls)" }
    $exhaustedRows = ConvertFrom-WinMintCatalogSearchHtml -Html $exhausted
    if (@($exhaustedRows).Count -ne 0) {
        throw 'Test-QualityCatalog: exhausted retries must surface the rowless page for fail-closed callers'
    }
    $dumps = @(Get-ChildItem -LiteralPath $dumpDir -Filter 'winmint-catalog-rowless-*.html' -File)
    if ($dumps.Count -ne 6) {
        throw "Test-QualityCatalog: expected 6 rowless forensics dumps (1 recovered + 5 exhausted), got $($dumps.Count)"
    }

    # A thrown fetch (connection reset mid-spell) rides the same backoff ladder.
    $script:fetchCalls = 0
    $errRecovered = Invoke-WinMintCatalogSearchHtml -Query 'q' -RetryDelaysSeconds @(0, 0) `
        -RowlessDumpDir $dumpDir -WarningAction SilentlyContinue -Fetch {
        param($Uri)
        $script:fetchCalls++
        if ($script:fetchCalls -lt 2) { throw 'Catalog search failed (host offline or Catalog down): reset' }
        return $goodHtml
    }
    if ($script:fetchCalls -ne 2) { throw "Test-QualityCatalog: expected retry after thrown fetch (fetches=$script:fetchCalls)" }
    if (@(ConvertFrom-WinMintCatalogSearchHtml -Html $errRecovered).Count -lt 1) {
        throw 'Test-QualityCatalog: thrown-fetch retry must return the page that parsed rows'
    }
    $script:fetchCalls = 0
    $threw = $false
    try {
        Invoke-WinMintCatalogSearchHtml -Query 'q' -RetryDelaysSeconds @(0, 0) `
            -RowlessDumpDir $dumpDir -WarningAction SilentlyContinue -Fetch {
            param($Uri)
            $script:fetchCalls++
            throw 'Catalog search failed (host offline or Catalog down): reset'
        } | Out-Null
    }
    catch {
        $threw = $true
        if ($_.Exception.Message -notmatch 'Catalog search failed') {
            throw "Test-QualityCatalog: exhausted thrown fetches must rethrow the fetch error, got: $($_.Exception.Message)"
        }
    }
    if (-not $threw) { throw 'Test-QualityCatalog: expected throw after exhausted fetch errors' }
    if ($script:fetchCalls -ne 3) { throw "Test-QualityCatalog: expected 3 fetch attempts before rethrow (fetches=$script:fetchCalls)" }
}
finally {
    Remove-Item -LiteralPath $dumpDir -Recurse -Force -ErrorAction SilentlyContinue
}

$urls = ConvertFrom-WinMintCatalogDownloadDialog -Text (Get-Content -LiteralPath (Join-Path $fx 'download-dialog-kb5121003.txt') -Raw)
$msu = Select-WinMintCatalogMsuUrl -Urls $urls -Kb 'KB5121003'
if ($msu -notmatch 'kb5121003-arm64') { throw "Test-QualityCatalog: msu $msu" }
if (-not (Test-WinMintDownloadWindowsupdateUri -Uri $msu)) { throw 'Test-QualityCatalog: download host' }
$delivery = ConvertFrom-WinMintCatalogDownloadDialog -Text (Get-Content -LiteralPath (Join-Path $fx 'download-dialog-kb5121003-delivery.txt') -Raw)
$deliveryMsu = Select-WinMintCatalogMsuUrl -Urls $delivery -Kb 'KB5121003'
if ($deliveryMsu -notmatch 'kb5121003-arm64') { throw "Test-QualityCatalog: delivery msu $deliveryMsu" }
$ckptFirst = ConvertFrom-WinMintCatalogDownloadDialog -Text (Get-Content -LiteralPath (Join-Path $fx 'download-dialog-checkpoint-first.txt') -Raw)
$ckptPick = Select-WinMintCatalogMsuUrl -Urls $ckptFirst -Kb 'KB5121003'
if ($ckptPick -notmatch 'kb5121003-arm64' -or $ckptPick -match 'kb5043080') {
    throw "Test-QualityCatalog: checkpoint-first picked $ckptPick"
}
$safeOsCab = Select-WinMintCatalogMsuUrl -Urls @(
    'https://catalog.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/x/public/windows11.0-kb5121002-arm64_bd34458fa840a0f0ea95f42346110eaf2e97e1a3.cab'
) -Kb 'KB5121002'
if ($safeOsCab -notmatch 'kb5121002-arm64.*\.cab$') {
    throw "Test-QualityCatalog: Safe OS DU cab leaf $safeOsCab"
}
Assert-Throws -Action {
    Select-WinMintCatalogMsuUrl -Urls @(
        'https://catalog.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/x/public/windows11.0-kb5043080-arm64_x.msu'
    ) -Kb 'KB5121003'
} -ExpectedPattern 'Catalog download had no \.msu/\.cab leaf for KB5121003' -Case 'Test-QualityCatalog: expected refuse checkpoint-only dialog for LCU KB'

$poisonRoot = Join-Path ([IO.Path]::GetTempPath()) ('winmint-quality-poison-' + [guid]::NewGuid().ToString('N'))
$mixedRoot = Join-Path ([IO.Path]::GetTempPath()) ('winmint-quality-mixed-' + [guid]::NewGuid().ToString('N'))
try {
    $poisonDir = Join-Path $poisonRoot 'KB5121003\arm64\deadbeef'
    New-Item -ItemType Directory -Force -Path $poisonDir | Out-Null
    Set-Content -LiteralPath (Join-Path $poisonDir 'windows11.0-kb5043080-arm64_x.msu') -Value 'not-an-lcu'
    $poisonHit = Resolve-WinMintCachedQualityFile -CacheRoot $poisonRoot -Kb 'KB5121003' -Architecture 'ARM64'
    if ($null -ne $poisonHit) { throw "Test-QualityCatalog: poisoned cache must miss, got $poisonHit" }
    if (Test-Path -LiteralPath $poisonDir) { throw 'Test-QualityCatalog: poison SHA dir must leave the hit path' }
    $quarantined = @(
        Get-ChildItem -LiteralPath (Join-Path $poisonRoot 'quarantine') -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like 'deadbeef.invalid-*' }
    )
    if ($quarantined.Count -ne 1) {
        throw "Test-QualityCatalog: expected one quarantined SHA dir, got $($quarantined.Count)"
    }
    $goodDir = Join-Path $mixedRoot 'KB5121003\arm64\cafebabe'
    $badDir = Join-Path $mixedRoot 'KB5121003\arm64\deadbeef'
    New-Item -ItemType Directory -Force -Path $goodDir, $badDir | Out-Null
    Set-Content -LiteralPath (Join-Path $goodDir 'windows11.0-kb5121003-arm64_x.msu') -Value 'lcu'
    Set-Content -LiteralPath (Join-Path $badDir 'windows11.0-kb5043080-arm64_x.msu') -Value 'ckpt'
    $mixedHit = Resolve-WinMintCachedQualityFile -CacheRoot $mixedRoot -Kb 'KB5121003' -Architecture 'ARM64'
    if ($mixedHit -notmatch 'kb5121003') { throw "Test-QualityCatalog: mixed cache must hit LCU, got $mixedHit" }
    if (Test-Path -LiteralPath $badDir) { throw 'Test-QualityCatalog: mixed poison SHA dir must leave the hit path' }
    if (-not (Test-Path -LiteralPath $goodDir)) { throw 'Test-QualityCatalog: mixed LCU SHA dir must stay' }
    $writeRefuse = Join-Path $poisonRoot 'windows11.0-kb5043080-arm64_x.msu'
    Set-Content -LiteralPath $writeRefuse -Value 'not-an-lcu'
    Assert-Throws -Action {
        Save-WinMintQualityCacheFile -CacheRoot $poisonRoot -Kb 'KB5121003' -Architecture 'ARM64' -SourcePath $writeRefuse
    } -ExpectedPattern 'Refuse quality-cache write: leaf is not KB5121003' -Case 'Test-QualityCatalog: expected refuse writing checkpoint leaf under LCU KB'
}
finally {
    Remove-Item -LiteralPath $mixedRoot, $poisonRoot -Recurse -Force -ErrorAction SilentlyContinue
}

# Miss path via fixture acquire — same cache layout, no DownloadDialog / BITS.
$missRoot = Join-Path ([IO.Path]::GetTempPath()) ('winmint-quality-miss-' + [guid]::NewGuid().ToString('N'))
try {
    $missStage = Join-Path $missRoot 'staging'
    $fxSrc = Join-Path $missRoot 'fixture-src'
    New-Item -ItemType Directory -Force -Path $missStage, $fxSrc | Out-Null
    $fxMsu = Join-Path $fxSrc 'windows11.0-kb5121003-arm64_fixture.msu'
    Set-Content -LiteralPath $fxMsu -Value 'fixture-lcu' -Encoding ascii -NoNewline
    $script:acquireCalls = 0
    $acquired = Get-WinMintCatalogPayload `
        -UpdateId '00000000-0000-0000-0000-000000000001' `
        -CacheRoot $missRoot `
        -Kb 'KB5121003' `
        -Architecture 'ARM64' `
        -StagingDir $missStage `
        -Acquire {
            param($UpdateId, $Kb, $Architecture, $StagingDir)
            $script:acquireCalls++
            Invoke-WinMintFixtureQualityAcquire -FixturePath $fxMsu -Kb $Kb -StagingDir $StagingDir
        }
    if ($script:acquireCalls -ne 1) {
        throw "Test-QualityCatalog: miss must call Acquire once, got $($script:acquireCalls)"
    }
    if ($acquired -notmatch '(?i)KB5121003[\\/]arm64[\\/][a-f0-9]{64}[\\/]windows11\.0-kb5121003-arm64_fixture\.msu$') {
        throw "Test-QualityCatalog: miss must land in quality-cache layout, got $acquired"
    }
    if ((Get-Content -LiteralPath $acquired -Raw) -ne 'fixture-lcu') {
        throw 'Test-QualityCatalog: miss cache bytes must match fixture'
    }
    $resolvedMiss = Resolve-WinMintCachedQualityFile -CacheRoot $missRoot -Kb 'KB5121003' -Architecture 'ARM64'
    if ($resolvedMiss -ne $acquired) {
        throw "Test-QualityCatalog: post-miss Resolve must hit acquired path, got $resolvedMiss"
    }
    $hitAgain = Get-WinMintCatalogPayload `
        -UpdateId '00000000-0000-0000-0000-000000000001' `
        -CacheRoot $missRoot `
        -Kb 'KB5121003' `
        -Architecture 'ARM64' `
        -StagingDir $missStage `
        -Acquire {
            param($UpdateId, $Kb, $Architecture, $StagingDir)
            $script:acquireCalls++
            throw 'Test-QualityCatalog: hit must not invoke Acquire'
        }
    if ($script:acquireCalls -ne 1) {
        throw "Test-QualityCatalog: hit must skip Acquire (calls=$script:acquireCalls)"
    }
    if ($hitAgain -ne $acquired) {
        throw "Test-QualityCatalog: hit must return same cache path, got $hitAgain"
    }
    $wrongFx = Join-Path $fxSrc 'windows11.0-kb5043080-arm64_x.msu'
    Set-Content -LiteralPath $wrongFx -Value 'ckpt' -Encoding ascii
    Assert-Throws -Action {
        Invoke-WinMintFixtureQualityAcquire -FixturePath $wrongFx -Kb 'KB5121003' -StagingDir $missStage
    } -ExpectedPattern 'Fixture payload leaf is not KB5121003' -Case 'Test-QualityCatalog: fixture acquire must refuse wrong-KB leaf'
}
finally {
    Remove-Item -LiteralPath $missRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-WinMintDownloadWindowsupdateUri -Uri $deliveryMsu)) { throw 'Test-QualityCatalog: delivery host' }
if (Test-WinMintDownloadWindowsupdateUri -Uri 'https://catalog.update.microsoft.com/DownloadDialog.aspx') {
    throw 'Test-QualityCatalog: Catalog HTML host is not a payload CDN'
}
Assert-Throws -Action {
    ConvertFrom-WinMintCatalogDownloadDialog -Text "url:'https://evil.example/payload.msu'"
} -ExpectedPattern 'Catalog DownloadDialog returned no Catalog payload URL' -Case 'Test-QualityCatalog: expected refuse non-WU host'

$tmp = New-ContractTempDir -Prefix 'winmint-quality-leaf'
try {
    $missing = @(Get-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot)
    if ($missing.Count -ne 0) { throw 'Test-QualityCatalog: missing list must be empty' }
    Write-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot -Leaf @()
    $empty = @(Get-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot)
    if ($empty.Count -ne 0) { throw 'Test-QualityCatalog: empty list must skip Add-Package' }
    Write-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot -Leaf @('SSU.cab', 'LCU.msu', 'SetupDU.cab')
    Write-WinMintQualityPackageLeaf -PackageDir $tmp -Kind winre -Leaf @('SSU.cab', 'SafeOS.cab')
    $boot = @(Get-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot)
    $winre = @(Get-WinMintQualityPackageLeaf -PackageDir $tmp -Kind winre)
    if (($boot -join ',') -ne 'SSU.cab,LCU.msu,SetupDU.cab') {
        throw "Test-QualityCatalog: boot leaves $($boot -join ',')"
    }
    if (($winre -join ',') -ne 'SSU.cab,SafeOS.cab') {
        throw "Test-QualityCatalog: winre leaves $($winre -join ',')"
    }
    Assert-Throws -Action {
        Write-WinMintQualityPackageLeaf -PackageDir $tmp -Kind boot -Leaf @('..\escape.cab')
    } -ExpectedPattern 'Quality package leaf must be a filename' -Case 'Test-QualityCatalog: expected refuse path leaf'
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

$msuProbe = Join-Path ([IO.Path]::GetTempPath()) ('winmint-msu-probe-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $msuProbe | Out-Null
try {
    $wimMsu = Join-Path $msuProbe 'wim.msu'
    $cabMsu = Join-Path $msuProbe 'cab.msu'
    [IO.File]::WriteAllBytes($wimMsu, [Text.Encoding]::ASCII.GetBytes('MSWIM') + [byte[]](0, 0, 0))
    [IO.File]::WriteAllBytes($cabMsu, [Text.Encoding]::ASCII.GetBytes('MSCF') + [byte[]](0, 0, 0))
    if (-not (Test-WinMintQualityMsuIsWim -Path $wimMsu)) { throw 'Test-QualityCatalog: MSWIM must be WIM-MSU' }
    if (Test-WinMintQualityMsuIsWim -Path $cabMsu) { throw 'Test-QualityCatalog: MSCF must not be WIM-MSU' }

    $wimOut = Join-Path $msuProbe 'wim-out'
    $script:appliedWim = $false
    $ssuFromWim = Expand-WinMintQualitySsu -MsuPath $wimMsu -Destination $wimOut -ApplyWim {
        param($Src, $Dst)
        $script:appliedWim = $true
        # DISM-like success-stream noise (empty lines first) must not become the return.
        Write-Output ''
        Write-Output 'Deployment Image Servicing and Management tool'
        Set-Content -LiteralPath (Join-Path $Dst 'SSU-26100.1-arm64.cab') -Value 'ssu' -Encoding ascii
    }
    if (-not $script:appliedWim) { throw 'Test-QualityCatalog: WIM-MSU must use ApplyWim, not expand.exe' }
    if ($ssuFromWim -is [Array]) { throw 'Test-QualityCatalog: Expand must return one path, not DISM stdout array' }
    if ([string]::IsNullOrWhiteSpace($ssuFromWim)) { throw 'Test-QualityCatalog: WIM-MSU SSU path empty' }
    if (-not (Test-Path -LiteralPath $ssuFromWim)) { throw 'Test-QualityCatalog: WIM-MSU SSU path missing' }
    $null = Split-Path -Leaf $ssuFromWim  # must not throw Path empty (regression)
    # Production DISM branch (no -ApplyWim) must not Write-Output progress — assignment capture (#120).
    if ((Get-Command Expand-WinMintQualitySsu).Definition -match 'Write-Output\s+.*quality expand DISM') {
        throw 'Test-QualityCatalog: quality expand DISM progress must not Write-Output (pollutes $ssuPath)'
    }
    # BITS progress on the success stream turns $tmp into Object[] → -SourcePath [string] EndInvoke fail.
    $bitsBody = (Get-Command Save-WinMintCatalogPayload).Definition
    if ($bitsBody -match '(?m)^\s*Write-Output\b') {
        throw 'Test-QualityCatalog: Save-WinMintCatalogPayload must not Write-Output (pollutes acquire path)'
    }

    $cabOut = Join-Path $msuProbe 'cab-out'
    $script:expandedCab = $false
    $ssuFromCab = Expand-WinMintQualitySsu -MsuPath $cabMsu -Destination $cabOut -ExpandCab {
        param($Src, $Dst)
        $script:expandedCab = $true
        Set-Content -LiteralPath (Join-Path $Dst 'SSU-26100.1-arm64.cab') -Value 'ssu' -Encoding ascii
    }
    if (-not $script:expandedCab) { throw 'Test-QualityCatalog: CAB-MSU must use ExpandCab' }
    if (-not (Test-Path -LiteralPath $ssuFromCab)) { throw 'Test-QualityCatalog: CAB-MSU SSU path missing' }
}
finally {
    Remove-Item -LiteralPath $msuProbe -Recurse -Force -ErrorAction SilentlyContinue
}

# Package order: install SSU → checkpoints → LCU; boot SSU → LCU + Setup; winre SSU + SafeOS.
$orderFull = Resolve-WinMintQualityPackageOrder -SsuLeaf 'SSU.cab' -CheckpointLeaves @('CK1.msu', 'CK2.msu') `
    -LcuLeaf 'LCU.msu' -SetupLeaf 'Setup.cab' -SafeOsLeaf 'SafeOS.cab'
if (@($orderFull.Install) -join ',' -ne 'SSU.cab,CK1.msu,CK2.msu,LCU.msu') {
    throw "Test-QualityCatalog: install order $($orderFull.Install -join ',')"
}
if (@($orderFull.Boot) -join ',' -ne 'SSU.cab,LCU.msu,Setup.cab') {
    throw "Test-QualityCatalog: boot order $($orderFull.Boot -join ',')"
}
if (@($orderFull.WinRe) -join ',' -ne 'SSU.cab,SafeOS.cab') {
    throw "Test-QualityCatalog: winre order $($orderFull.WinRe -join ',')"
}
$orderBare = Resolve-WinMintQualityPackageOrder -SsuLeaf 'SSU.cab' -CheckpointLeaves @() -LcuLeaf 'LCU.msu'
if (@($orderBare.Install) -join ',' -ne 'SSU.cab,LCU.msu') {
    throw "Test-QualityCatalog: bare install $($orderBare.Install -join ',')"
}
if (@($orderBare.Boot) -join ',' -ne 'SSU.cab,LCU.msu') {
    throw "Test-QualityCatalog: bare boot $($orderBare.Boot -join ',')"
}
if (@($orderBare.WinRe) -join ',' -ne 'SSU.cab') {
    throw "Test-QualityCatalog: bare winre $($orderBare.WinRe -join ',')"
}

if (-not (Test-WinMintBootWimQualityLeaf -Leaf 'SSU-26100.1-arm64.cab')) { throw 'Test-QualityCatalog: SSU cab is boot leaf' }
if (-not (Test-WinMintBootWimQualityLeaf -Leaf 'windows11.0-kb5129195-arm64_deadbeef.msu')) { throw 'Test-QualityCatalog: LCU msu is boot leaf' }
if (Test-WinMintBootWimQualityLeaf -Leaf 'windows11.0-kb5127216-arm64_deadbeef.cab') {
    throw 'Test-QualityCatalog: gap-fill checkpoint cab is not a boot leaf'
}
if (-not (Test-WinMintBootWimQualityLeaf -Leaf 'Setup.cab')) { throw 'Test-QualityCatalog: Setup DU cab may apply to boot.wim' }

# Orchestration with injected DISM Adapters (no live DISM).
$pkgApply = Join-Path ([IO.Path]::GetTempPath()) ('winmint-qual-apply-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $pkgApply | Out-Null
try {
    foreach ($leaf in @('SSU.cab', 'CK.msu', 'LCU.msu', 'Setup.cab', 'SafeOS.cab')) {
        Set-Content -LiteralPath (Join-Path $pkgApply $leaf) -Value 'pkg' -Encoding ascii
    }
    $script:addCalls = [System.Collections.Generic.List[string]]::new()
    $rollupText = @"
Deployment Image Servicing and Management tool

Package Identity : Package_for_RollupFix~31bf3856ad364e35~arm64~~26100.9168.1.0
"@
    $null = Invoke-WinMintQualityPackagesApply `
        -MountDir 'C:\fake-mount' `
        -PackageDir $pkgApply `
        -SsuLeaf 'SSU.cab' `
        -CheckpointLeaves @('CK.msu') `
        -LcuLeaf 'LCU.msu' `
        -SetupLeaf 'Setup.cab' `
        -SafeOsLeaf 'SafeOS.cab' `
        -Family 26200 `
        -PackageUbr 9168 `
        -Architecture 'ARM64' `
        -AddPackage {
            param($Mount, $Path)
            $script:addCalls.Add([IO.Path]::GetFileName($Path))
        } `
        -GetPackages { param($Mount) $rollupText }
    if (@($script:addCalls) -join ',' -ne 'SSU.cab,CK.msu,LCU.msu') {
        throw "Test-QualityCatalog: Add-Package order $($script:addCalls -join ',')"
    }
    $bootLeaves = @(Get-WinMintQualityPackageLeaf -PackageDir $pkgApply -Kind boot)
    $winreLeaves = @(Get-WinMintQualityPackageLeaf -PackageDir $pkgApply -Kind winre)
    if ($bootLeaves -join ',' -ne 'SSU.cab,LCU.msu,Setup.cab') {
        throw "Test-QualityCatalog: boot.packages $($bootLeaves -join ',')"
    }
    if ($winreLeaves -join ',' -ne 'SSU.cab,SafeOS.cab') {
        throw "Test-QualityCatalog: winre.packages $($winreLeaves -join ',')"
    }
}
finally {
    Remove-Item -LiteralPath $pkgApply -Recurse -Force -ErrorAction SilentlyContinue
}

# Package-set discovery (LCU + checkpoint + DU identities) via fixture Discover adapter.
$detailsWithCkpt = $details.Replace(
    'This package does not list a checkpoint.',
    'Checkpoint cumulative updates include KB5043080.')
$searchCkpt5043080 = @'
<a href="javascript:void(0);" onclick="goToDetails(&quot;cccccccc-dddd-eeee-ffff-000000000001&quot;);">2026-07 Cumulative Update for Windows 11 Version 25H2 for ARM64-based Systems (KB5043080)</a>
'@
$searchDu258 = @'
<a href="javascript:void(0);" onclick="goToDetails(&quot;dddddddd-eeee-ffff-0000-111111111111&quot;);">2026-08 Dynamic Update for Windows 11 Version 25H2 for ARM64-based Systems (KB5127216)</a>
<a href="javascript:void(0);" onclick="goToDetails(&quot;eeeeeeee-ffff-0000-1111-222222222222&quot;);">2026-08 Safe OS Dynamic Update for Windows 11 Version 25H2 for ARM64-based Systems (KB5121002)</a>
'@
$set = Get-WinMintQualityPackageSet `
    -Version '10.0.26200.8037' `
    -Architecture 'ARM64' `
    -ImageUbr 8037 `
    -Discover {
        param($Context)
        return @{
            LcuSearchHtml          = $search25
            DetailsHtml            = $detailsWithCkpt
            CheckpointSearchHtml   = @{ KB5043080 = $searchCkpt5043080 }
            DuSearchHtml           = $searchDu258
        }
    }
if ($set.Skipped) { throw 'Test-QualityCatalog: expected non-skipped package-set for fixture train' }
if ([string]::IsNullOrWhiteSpace($set.Kb) -or [string]::IsNullOrWhiteSpace($set.UpdateId)) {
    throw 'Test-QualityCatalog: package-set missing LCU identity'
}
if ($set.Kb -ne 'KB5121003') { throw "Test-QualityCatalog: package-set LCU $($set.Kb)" }
foreach ($ck in @($set.Checkpoints)) {
    if ([string]::IsNullOrWhiteSpace($ck.Kb) -or [string]::IsNullOrWhiteSpace($ck.UpdateId)) {
        throw "Test-QualityCatalog: checkpoint identity incomplete: $($ck | ConvertTo-Json -Compress)"
    }
}
if (@($set.Checkpoints).Count -ne 1 -or $set.Checkpoints[0].Kb -ne 'KB5043080') {
    throw "Test-QualityCatalog: expected one checkpoint KB5043080, got $(@($set.Checkpoints | ForEach-Object { $_.Kb }) -join ',')"
}
if ($null -eq $set.Setup -or $set.Setup.Kb -ne 'KB5127216') {
    throw "Test-QualityCatalog: package-set Setup identity $($set.Setup.Kb)"
}
if ($null -eq $set.SafeOs -or $set.SafeOs.Kb -ne 'KB5121002') {
    throw "Test-QualityCatalog: package-set SafeOs identity $($set.SafeOs.Kb)"
}

$setSkip = Get-WinMintQualityPackageSet `
    -Version '10.0.26200.8037' `
    -Architecture 'ARM64' `
    -ImageUbr 9168 `
    -Discover {
        param($Context)
        return @{
            LcuSearchHtml        = $search25
            DetailsHtml          = $details
            CheckpointSearchHtml = @{}
            DuSearchHtml         = $searchDu258
        }
    }
if (-not $setSkip.Skipped) { throw 'Test-QualityCatalog: package-set must skip when image UBR >= Catalog' }
if (@($setSkip.Checkpoints).Count -ne 0) { throw 'Test-QualityCatalog: skipped package-set must not discover checkpoints' }
if ($null -ne $setSkip.Setup -or $null -ne $setSkip.SafeOs) {
    throw 'Test-QualityCatalog: skipped package-set must not discover DU members'
}

$addSrc = Get-Content -LiteralPath (Join-Path $repo 'servicing\Add-QualityUpdates.ps1') -Raw
if ($addSrc -notmatch 'Get-WinMintQualityPackageSet') {
    throw 'Add-QualityUpdates must call Get-WinMintQualityPackageSet'
}
if ($addSrc -match 'Invoke-WinMintCatalogSearchHtml') {
    throw 'Add-QualityUpdates must not call Invoke-WinMintCatalogSearchHtml (package-set owns discovery)'
}
if ($addSrc -match 'ConvertFrom-WinMintCatalogSearchHtml') {
    throw 'Add-QualityUpdates must not call ConvertFrom-WinMintCatalogSearchHtml (package-set owns discovery)'
}

Write-Output 'Test-QualityCatalog ok'
exit 0
