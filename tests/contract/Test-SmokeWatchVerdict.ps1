#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'tools/vm/SmokeStatus.ps1')
. (Join-Path $repo 'tools/host/WinMintHostConsole.ps1')

$smoke = Read-RepoText -RelativePath 'tools/vm/Invoke-Smoke.ps1' -RepoRoot $repo
$watchSrc = Read-RepoText -RelativePath 'tools/vm/SmokeWatchStatus.ps1' -RepoRoot $repo
if ($watchSrc -notmatch 'function Get-SmokeWatchVerdict') {
    throw 'SmokeWatchStatus must define Get-SmokeWatchVerdict'
}
if ($smoke -notmatch 'publish-watch') {
    throw 'Invoke-Smoke must just publish-watch before spawning Spectre Watch'
}
if ($smoke.IndexOf('Write-SmokeStatus') -gt $smoke.IndexOf('Start-WinMintHostWatchProcess')) {
    throw 'Invoke-Smoke must write this run''s status before spawning Watch-Host (stale-status guard)'
}
if ($smoke -notmatch 'Stopping prior host Watch') {
    throw 'Invoke-Smoke must stop a prior Watch before publish-watch (DLL lock)'
}

$spawnAt = $smoke.IndexOf('Start-WinMintHostWatchProcess')
if ($spawnAt -lt 0) { throw 'Invoke-Smoke must spawn watch via Start-WinMintHostWatchProcess' }
$spawn = $smoke.Substring($spawnAt, [Math]::Min(400, $smoke.Length - $spawnAt))
if ($spawn -notmatch 'PriorRunId') {
    throw 'spawned watcher must receive leftover or empty -PriorRunId (parent already stamped)'
}
if ($spawn -match '\$runId') {
    throw 'spawned watcher must not receive this run''s already-written runId as PriorRunId'
}

$fakeWt = Join-Path ([IO.Path]::GetTempPath()) ('winmint-fake-wt-status-' + [guid]::NewGuid().ToString('N') + '.exe')
Set-Content -LiteralPath $fakeWt -Value 'stub' -Encoding ascii -Force
$script:WinMintFakeWtPath = $fakeWt
function Resolve-WinMintWindowsTerminal { return $script:WinMintFakeWtPath }
$spawnWork = New-ContractTempDir -Prefix 'winmint-watch-spawn'
$spawnMarker = Join-Path $spawnWork 'watch-smoke.pid'
Set-Content -LiteralPath $spawnMarker -Value $PID -Encoding utf8 -NoNewline
$script:WinMintWatchSpawnArgv = [string[]]@()
function Invoke-WinMintWatchSpawnRecorder {
    param([System.Diagnostics.ProcessStartInfo] $StartInfo)
    $script:WinMintWatchSpawnArgv = @(
        foreach ($a in $StartInfo.ArgumentList) { [string]$a })
    return [pscustomobject]@{ Id = $PID }
}
try {
    $pwshExe = (Get-Command pwsh.exe -ErrorAction Stop).Source
    $null = Start-WinMintHostConsole -RepoRoot $repo -Work $spawnWork -Kind smoke `
        -PriorRunId '' -MarkerPath $spawnMarker -PwshExe $pwshExe `
        -ProcessStarter ${function:Invoke-WinMintWatchSpawnRecorder}
    if ($script:WinMintWatchSpawnArgv -contains '-NonInteractive') {
        throw 'Watch spawn argv must not include -NonInteractive (needs console UI)'
    }
}
finally {
    Remove-Item -LiteralPath $spawnWork -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $fakeWt -Force -ErrorAction SilentlyContinue
}

$justfile = Read-RepoText -RelativePath 'Justfile' -RepoRoot $repo
if ($justfile -notmatch '(?m)^publish-watch:') {
    throw 'Justfile must define publish-watch for Spectre host Watch'
}
if ($justfile -match '(?ms)^watch-smoke[^\n]*:\s*\r?\n\s+pwsh[^\n]*-NonInteractive') {
    throw 'just watch-smoke must not use -NonInteractive (Spectre Live needs a console)'
}
if ($justfile -match '(?ms)^watch-apply[^\n]*:\s*\r?\n\s+pwsh[^\n]*-NonInteractive') {
    throw 'just watch-apply must not use -NonInteractive (Spectre Live needs a console)'
}

$watch = Read-RepoText -RelativePath 'tools/host/Watch-Host.ps1' -RepoRoot $repo
if ($watch -notmatch 'WinMint\.Watch') { throw 'Watch-Host smoke must launch WinMint.Watch' }
if ($watch -notmatch 'PriorRunId') { throw 'Watch-Host smoke must pass prior run id to WinMint.Watch' }
if ($watch -notmatch 'PSBoundParameters' -or $watch -notmatch 'ContainsKey') {
    throw 'Watch-Host must not treat the post-stamp file as PriorRunId when the parent bound leftover/empty'
}

$watchCs = (Get-ChildItem -LiteralPath (Join-Path $repo 'src/WinMint.Watch') -Filter '*.cs' |
    Sort-Object Name |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8 }) -join "`n"
$watchDisplay = Read-RepoText -RelativePath 'src/WinMint.Watch/SmokeWatchDisplay.cs' -RepoRoot $repo
if ($watchCs -notmatch 'GetSmokeWatchVerdict') { throw 'WinMint.Watch must implement smoke verdict logic' }
if ($watchCs -notmatch 'Diagnostics\.Stopwatch') { throw 'WinMint.Watch smoke age must use Stopwatch' }
if ($watchCs -notmatch 'applyStage \?\?=') { throw 'WinMint.Watch BuildFrame must null-coalesce applyStage (failed/empty apply)' }
if ($watchCs -notmatch 'lastHostLine') { throw 'WinMint.Watch SmokeStatusSnap must deserialize lastHostLine' }
if ($watchDisplay -notmatch 'IsAlarmVerdict') { throw 'WinMint.Watch must classify harness-stale / empty-vhd alarm verdicts' }
if ($watchDisplay -notmatch 'harness-stale' -or $watchDisplay -notmatch 'VerdictSpectreColor[\s\S]{0,400}red') {
    throw 'WinMint.Watch must render alarm verdicts in red via VerdictSpectreColor'
}
if ($watchCs -match 'harness-stale[\s\S]{0,80}break|empty-vhd[\s\S]{0,80}break') {
    throw 'WinMint.Watch must not exit on harness-stale or empty-vhd (watch-only)'
}

$tmp = New-ContractTempDir -Prefix 'smoke-watch-verdict'
$statusPath = Join-Path $tmp 'smoke-status.json'
try {
    Write-SmokeStatus -Path $statusPath -Phase apply -VmName 'winmint-smoke' `
        -StallMinutesLeft 45 -WallMinutesLeft 180 -LastHostLine 'Applying'
    $doc = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
    if ($doc.schemaVersion -cne 'winmint.smoke.status/v1') { throw 'schema' }
    if ($doc.phase -cne 'apply') { throw 'written phase' }
    if ($null -eq $doc.updatedAt) { throw 'updatedAt missing' }
    if ([int]$doc.waiterPid -ne [int]$PID) { throw "waiterPid should default to this pwsh (got $($doc.waiterPid))" }

    $watchParams = (Get-Command Get-SmokeWatchVerdict).Parameters.Keys
    if ($watchParams -match 'Pid') { throw 'Get-SmokeWatchVerdict must not take a PID list' }

    if ((Get-SmokeWatchVerdict -Phase green) -cne 'done') { throw 'green is done' }
    if ((Get-SmokeWatchVerdict -Phase failed) -cne 'done') { throw 'failed is done' }
    if ((Get-SmokeWatchVerdict -Phase assert) -cne 'done') { throw 'assert is done' }
    if ((Get-SmokeWatchVerdict -Phase apply -StatusAgeSeconds 99999) -cne 'continue') { throw 'apply may be silent for hours' }
    if ((Get-SmokeWatchVerdict -Phase apply -VmState Running -VhdFileSizeMB 36 -EmptyVhdRunningSeconds 480) -cne 'continue') { throw 'apply is host DISM, not empty-VHD' }
    if ((Get-SmokeWatchVerdict -Phase guest-up -VmState Running -VhdFileSizeMB 17000 -StatusAgeSeconds 5) -cne 'continue') { throw 'guest-up with fresh status is live' }
    if ((Get-SmokeWatchVerdict -Phase guest-up -StatusAgeSeconds 200) -cne 'harness-stale') { throw 'stale status after wait phases' }
    if ((Get-SmokeWatchVerdict -Phase vm-boot -VmState Running -VhdFileSizeMB 36 -EmptyVhdRunningSeconds 60) -cne 'continue') { throw 'empty VHD under budget' }
    if ((Get-SmokeWatchVerdict -Phase vm-boot -VmState Running -VhdFileSizeMB 36 -EmptyVhdRunningSeconds 480) -cne 'empty-vhd') { throw 'empty VHD after Running budget' }

    Write-SmokeStatus -Path $statusPath -Phase failed -VmName 'winmint-smoke' -RunId 'run-a' -LastHostLine 'old failure'
    $stale = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
    if ($stale.runId -cne 'run-a') { throw 'runId written to status' }
    if ((Get-SmokeWatchVerdict -Phase failed -StatusRunId 'run-a' -PriorRunId 'run-a') -cne 'awaiting-run') { throw 'prior-run failed is not done' }
    if ((Get-SmokeWatchVerdict -Phase failed -StatusRunId '' -PriorRunId '') -cne 'awaiting-run') { throw 'runId-less stale status is not done' }
    if ((Get-SmokeWatchVerdict -Phase failed -StatusRunId 'run-b' -PriorRunId 'run-a') -cne 'done') { throw 'new run failed is done' }
    if ((Get-SmokeWatchVerdict -Phase apply -StatusRunId 'run-b' -PriorRunId 'run-a' -StatusAgeSeconds 99999) -cne 'continue') { throw 'new run apply may be silent for hours' }

    $blocked = Join-Path $tmp 'blocked'
    Set-Content -LiteralPath $blocked -Value 'not-a-dir' -Encoding utf8
    try {
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        Write-SmokeStatus -Path (Join-Path $blocked 'smoke-status.json') -Phase failed `
            -VmName 'winmint-smoke' -StallMinutesLeft 0 -WallMinutesLeft 0 -LastHostLine 'fail'
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output 'Test-SmokeWatchVerdict ok'
exit 0
