#requires -Version 7.6
Set-StrictMode -Version Latest

# Microsoft Update Catalog client, HTML parsers, train mapping, and URL selection (ADR-013).
# Live Catalog is Apply + `just quality-check` only — never `just check`.

function Get-WinMintQualityTrain {
    param(
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [string] $Architecture
    )
    $arch = $Architecture.Trim()
    if ($arch -notmatch '^(?i)ARM64$') {
        throw "Quality updates require ARM64 (got '$Architecture')"
    }
    if ($Version -notmatch '^10\.0\.(\d+)(?:\.|$)') {
        throw "Unrecognized WIM Version '$Version' (need 10.0.<family>)"
    }
    $family = [int]$Matches[1]
    # 26H2 (26300) is the primary retail train. 25H2 (26200) stays a same-train mapping.
    # 26H1 (28000) and every unmapped family fail closed.
    $label = switch ($family) {
        26300 { '26H2' }
        26200 { '25H2' }
        default { $null }
    }
    if ($null -eq $label) {
        throw "No Catalog LCU mapping for Version family $family (primary train is 26H2 family 26300; 25H2 family 26200 remains; do not guess other trains)"
    }
    return [pscustomobject]@{
        Family       = $family
        Label        = $label
        Architecture = 'ARM64'
        Query        = "Cumulative Update for Windows 11 Version $label"
    }
}

function ConvertFrom-WinMintCatalogSearchHtml {
    param([Parameter(Mandatory)] [string] $Html)
    $rows = [System.Collections.Generic.List[object]]::new()
    $seen = @{}
    $pattern = '(?is)goToDetails\((?:&quot;|&#39;|[''"])([0-9a-fA-F-]{36})(?:&quot;|&#39;|[''"])\).*?>([^<]+)<'
    foreach ($m in [regex]::Matches($Html, $pattern)) {
        $id = $m.Groups[1].Value
        $title = [System.Net.WebUtility]::HtmlDecode($m.Groups[2].Value).Trim()
        if ([string]::IsNullOrWhiteSpace($title) -or $seen.ContainsKey($id)) { continue }
        $seen[$id] = $true
        $kb = $null
        if ($title -match '\((KB\d+)\)') { $kb = $Matches[1] }
        $rows.Add([pscustomobject]@{
                UpdateId = $id
                Title    = $title
                Kb       = $kb
            })
    }
    # Comma keeps an empty list intact through pipeline unroll — otherwise a rowless
    # Catalog page becomes $null and Mandatory -Rows binding fails before the real throw.
    return , $rows
}

function Test-WinMintQualityBReleaseTitle {
    param(
        [Parameter(Mandatory)] [string] $Title,
        [Parameter(Mandatory)] [string] $FamilyLabel,
        [Parameter(Mandatory)] [string] $Architecture
    )
    if ($Title -notmatch '(?i)Cumulative Update') { return $false }
    if ($Title -match '(?i)Preview|\.NET|Dynamic') { return $false }
    if ($Title -match '(?i)26H1') { return $false }
    if ($Title -notmatch [regex]::Escape("Version $FamilyLabel")) { return $false }
    $archToken = if ($Architecture -eq 'ARM64') { 'ARM64-based Systems' } else { 'x64-based Systems' }
    if ($Title -notmatch [regex]::Escape($archToken)) { return $false }
    if ($Architecture -eq 'ARM64' -and $Title -match '(?i)x64-based Systems') { return $false }
    return $true
}

function Select-WinMintQualityUpdate {
    param(
        [Parameter(Mandatory)] $Rows,
        [Parameter(Mandatory)] [string] $FamilyLabel,
        [Parameter(Mandatory)] [string] $Architecture
    )
    $candidates = @(
        $Rows |
            Where-Object { Test-WinMintQualityBReleaseTitle -Title $_.Title -FamilyLabel $FamilyLabel -Architecture $Architecture } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_.Kb) }
    )
    if ($candidates.Count -lt 1) {
        # Row count separates a rowless page (markup change / throttle / outage) from a filter miss.
        throw "Catalog had no ARM64 $FamilyLabel Security (B-release) Cumulative Update (parsed $(@($Rows).Count) Catalog search rows)"
    }
    $sorted = @(
        $candidates | Sort-Object {
            if ($_.Title -match '^(\d{4})-(\d{2})') { '{0}{1}' -f $Matches[1], $Matches[2] } else { '000000' }
        }, { $_.Kb } -Descending
    )
    return $sorted[0]
}

function ConvertFrom-WinMintCatalogTitleUbr {
    param(
        [Parameter(Mandatory)] [string] $Title,
        [Parameter(Mandatory)] [int] $Family
    )
    if ($Title -match '\(' + [regex]::Escape("$Family") + '\.(\d{3,5})\)') {
        return [int]$Matches[1]
    }
    return $null
}

function ConvertFrom-WinMintCatalogUbr {
    param(
        [Parameter(Mandatory)] [string] $Text,
        [Parameter(Mandatory)] [int] $Family
    )
    $hits = [regex]::Matches($Text, "$Family\.(\d{3,5})")
    if ($hits.Count -lt 1) {
        throw "Catalog details missing OS build $Family.<ubr>"
    }
    $best = 0
    foreach ($h in $hits) {
        $n = [int]$h.Groups[1].Value
        if ($n -gt $best) { $best = $n }
    }
    return $best
}

function Test-WinMintDownloadWindowsupdateUri {
    param([string] $Uri)
    $parsed = $null
    if (-not [System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref]$parsed)) { return $false }
    if ($parsed.Scheme -notin @('http', 'https')) { return $false }
    # Catalog DownloadDialog (2026): files[].url is catalog.sf.dl.delivery.mp.microsoft.com, not WU.
    return $parsed.Host -match '(?i)(^|\.)download\.windowsupdate\.com$' -or
        $parsed.Host -match '(?i)(^|\.)dl\.delivery\.mp\.microsoft\.com$'
}

function ConvertFrom-WinMintCatalogDownloadDialog {
    param([Parameter(Mandatory)] [string] $Text)
    # Catalog JS often escapes slashes; payload host moved to dl.delivery.mp.microsoft.com.
    $normalized = $Text.Replace('\/', '/')
    $urls = @(
        [regex]::Matches($normalized, "https?://[^'""\s<>]+") |
            ForEach-Object { $_.Value.TrimEnd('\', ',', ';') } |
            Select-Object -Unique |
            Where-Object { Test-WinMintDownloadWindowsupdateUri -Uri $_ }
    )
    if ($urls.Count -lt 1) {
        throw 'Catalog DownloadDialog returned no Catalog payload URL (download.windowsupdate.com or dl.delivery.mp.microsoft.com)'
    }
    return $urls
}

function ConvertFrom-WinMintCatalogCheckpointKb {
    param(
        [Parameter(Mandatory)] [string] $Text,
        [Parameter(Mandatory)] [string] $TargetKb
    )
    $kbs = [System.Collections.Generic.List[string]]::new()
    if ($Text -notmatch '(?i)checkpoint') { return @() }
    foreach ($m in [regex]::Matches($Text, '(KB\d+)')) {
        $kb = $m.Groups[1].Value
        if ($kb -eq $TargetKb) { continue }
        if ($kbs -notcontains $kb) { $kbs.Add($kb) }
    }
    return @($kbs)
}

function Invoke-WinMintCatalogSearchHtml {
    # Catalog intermittently serves a rowless page: HTTP 200, full search chrome
    # (~41KB), zero goToDetails result rows. Probed 22 Aug 2026: the rowless
    # response arrives after ~100s (vs ~700ms healthy) — a backend search stall,
    # not a bot check or rate limit (25 back-to-back requests were all healthy;
    # a rowless spell then ran 25+ minutes across two processes). Back off up to
    # ~45 min wall (sleeps below + ~100s per stalled response) — cheap insurance
    # inside a multi-hour Apply. Write-Warning (not Write-Verbose) so retries
    # reach the stage log via the kernel's *>&1 | Tee-Object.
    param(
        [Parameter(Mandatory)] [string] $Query,
        [int[]] $RetryDelaysSeconds = @(15, 30, 60, 120, 300, 600, 900),
        [string] $RowlessDumpDir = [IO.Path]::GetTempPath(),
        [scriptblock] $Fetch = {
            param($Uri)
            try {
                (Invoke-WebRequest -Uri $Uri -UseBasicParsing).Content
            }
            catch {
                throw "Catalog search failed (host offline or Catalog down): $($_.Exception.Message)"
            }
        }
    )
    $uri = 'https://www.catalog.update.microsoft.com/Search.aspx?q=' + [uri]::EscapeDataString($Query)
    $attempts = @($RetryDelaysSeconds).Count + 1
    $html = ''
    for ($i = 1; $i -le $attempts; $i++) {
        # A thrown fetch (connection reset mid-spell, 22 Aug 2026) is the same
        # transient as a rowless page: warn, back off, retry. Rethrow only when
        # the ladder is exhausted.
        try {
            $html = [string](& $Fetch $uri)
        }
        catch {
            if ($i -ge $attempts) { throw }
            Write-Warning "Catalog search errored (attempt $i of $attempts): $($_.Exception.Message)"
            Start-Sleep -Seconds ([int]$RetryDelaysSeconds[$i - 1])
            continue
        }
        # Assign before counting: @() around the call would count the wrapped list as one object.
        $parsed = ConvertFrom-WinMintCatalogSearchHtml -Html $html
        if (@($parsed).Count -ge 1) { return $html }
        $saved = 'dump failed'
        try {
            $dump = Join-Path $RowlessDumpDir ("winmint-catalog-rowless-{0}-attempt{1}-{2}.html" -f `
                    [datetime]::UtcNow.ToString('yyyyMMddTHHmmssZ'), $i, [guid]::NewGuid().ToString('N').Substring(0, 8))
            Set-Content -LiteralPath $dump -Value $html -Encoding utf8
            $saved = "saved $dump"
        }
        catch {
            $saved = "dump failed: $($_.Exception.Message)"
        }
        Write-Warning "Catalog search rowless (attempt $i of $attempts, htmlLen $($html.Length), $saved): $Query"
        if ($i -lt $attempts) {
            Start-Sleep -Seconds ([int]$RetryDelaysSeconds[$i - 1])
        }
    }
    # Rowless after retries: return the last page; callers fail closed on 0 parsed rows.
    return $html
}

function Invoke-WinMintCatalogDetailsHtml {
    param([Parameter(Mandatory)] [string] $UpdateId)
    $uri = 'https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=' + [uri]::EscapeDataString($UpdateId)
    try {
        return (Invoke-WebRequest -Uri $uri -UseBasicParsing).Content
    }
    catch {
        throw "Catalog details failed: $($_.Exception.Message)"
    }
}

function Invoke-WinMintCatalogDownloadDialog {
    param([Parameter(Mandatory)] [string] $UpdateId)
    $payload = 'updateIDs=' + [uri]::EscapeDataString(
        ('[{{"size":0,"languages":"","uidInfo":"{0}","updateID":"{0}"}}]' -f $UpdateId))
    try {
        $resp = Invoke-WebRequest -Uri 'https://www.catalog.update.microsoft.com/DownloadDialog.aspx' `
            -Method POST -Body $payload -ContentType 'application/x-www-form-urlencoded' -UseBasicParsing
        return $resp.Content
    }
    catch {
        throw "Catalog DownloadDialog failed: $($_.Exception.Message)"
    }
}

function Select-WinMintDynamicUpdate {
    param(
        [Parameter(Mandatory)] $Rows,
        [Parameter(Mandatory)] [string] $FamilyLabel,
        [Parameter(Mandatory)] [string] $Architecture,
        [Parameter(Mandatory)] [ValidateSet('Setup', 'SafeOS')] [string] $Kind,
        [string] $MonthPrefix
    )
    $archToken = 'ARM64-based Systems'
    if ($Architecture -ne 'ARM64') { $archToken = 'x64-based Systems' }
    $candidates = @(
        $Rows | Where-Object {
            $t = [string]$_.Title
            if ($t -match '(?i)Preview') { return $false }
            if ($t -notmatch [regex]::Escape("Version $FamilyLabel")) { return $false }
            if ($t -notmatch [regex]::Escape($archToken)) { return $false }
            if ($Kind -eq 'SafeOS') {
                if ($t -notmatch '(?i)Safe OS Dynamic Update') { return $false }
            }
            else {
                if ($t -notmatch '(?i)Dynamic Update') { return $false }
                if ($t -match '(?i)Safe OS') { return $false }
            }
            if ($MonthPrefix -and $t -notmatch [regex]::Escape($MonthPrefix)) { return $false }
            return $true
        }
    )
    if ($candidates.Count -lt 1) { return $null }
    return @($candidates | Sort-Object Title -Descending)[0]
}

function Test-WinMintQualityKbLeaf {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $Kb
    )
    $token = $Kb.Trim()
    if ($token -notmatch '^(?i)KB') { $token = 'KB' + $token }
    return $Name -match ('(?i)' + [regex]::Escape($token))
}

function Select-WinMintCatalogMsuUrl {
    param(
        [Parameter(Mandatory)] $Urls,
        [string] $Kb
    )
    # Combined LCUs / checkpoints are usually .msu; Safe OS / Setup Dynamic Updates are .cab.
    $msu = @($Urls | Where-Object { $_ -match '(?i)\.msu(\?|$)' })
    $cab = @($Urls | Where-Object { $_ -match '(?i)\.cab(\?|$)' })
    if (-not [string]::IsNullOrWhiteSpace($Kb)) {
        $hit = @(
            $msu | Where-Object {
                Test-WinMintQualityKbLeaf -Name ([IO.Path]::GetFileName(([uri]$_).AbsolutePath)) -Kb $Kb
            }
        )
        if ($hit.Count -ge 1) { return [string]$hit[0] }
        $cabHit = @(
            $cab | Where-Object {
                Test-WinMintQualityKbLeaf -Name ([IO.Path]::GetFileName(([uri]$_).AbsolutePath)) -Kb $Kb
            }
        )
        if ($cabHit.Count -ge 1) { return [string]$cabHit[0] }
        throw "Catalog download had no .msu/.cab leaf for $Kb"
    }
    if ($msu.Count -ge 1) { return [string]$msu[0] }
    if ($cab.Count -ge 1) { return [string]$cab[0] }
    throw 'Catalog download had no .msu/.cab payload'
}
