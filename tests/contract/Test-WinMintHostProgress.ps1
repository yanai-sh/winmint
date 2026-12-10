#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'servicing/Write-ServicingProgress.ps1')
. (Join-Path $repo 'tools/host/Write-WinMintHostProgress.ps1')

$helper = Get-Content -LiteralPath (Join-Path $repo 'tools/host/Write-WinMintHostProgress.ps1') -Raw -Encoding utf8
$servicingProgress = Get-Content -LiteralPath (Join-Path $repo 'servicing/Write-ServicingProgress.ps1') -Raw -Encoding utf8
$console = Get-Content -LiteralPath (Join-Path $repo 'tools/host/WinMintHostConsole.ps1') -Raw -Encoding utf8
if ($console -notmatch 'function Start-WinMintHostConsole') { throw 'WinMintHostConsole must export Start-WinMintHostConsole' }
if ($helper -notmatch '\$PSStyle') { throw 'helper must use $PSStyle' }
if ($servicingProgress -notmatch "Progress\.View = 'Minimal'") { throw 'servicing progress helper must set Progress.View to Minimal' }
if ($helper -match 'Spectre') { throw 'helper must not pull a TUI package' }
if ($helper -match 'Clear-Host') { throw 'Format-WinMintHostWatch must return a string; no Clear-Host inside' }
if ($helper -notmatch 'Foreground\.BrightBlack') { throw 'watch format must dim labels via BrightBlack' }
if ($helper -notmatch 'Foreground\.Cyan') { throw 'watch format must color continue verdict' }
if ($servicingProgress -notmatch 'function Write-WinMintHostHeartbeat') { throw 'servicing progress helper must define Write-WinMintHostHeartbeat' }
if ($servicingProgress -notmatch 'function Test-WinMintDismProgressBarLine') { throw 'servicing progress helper must define Test-WinMintDismProgressBarLine' }
if ($helper -notmatch 'function Format-WinMintWatchClip') { throw 'helper must define Format-WinMintWatchClip' }
$clipped = Format-WinMintWatchClip -Text ('Remove-ProvisionedAppxPackage PackageName=' + ('x' * 200) + ' catalogId=Microsoft.GetHelp') -MaxWidth 60
if ($clipped.Length -gt 60) { throw 'Format-WinMintWatchClip must not exceed MaxWidth' }
if ($clipped[-1] -cne [char]0x2026) { throw 'Format-WinMintWatchClip must end with … when clipped' }
if ($console -notmatch 'function Start-WinMintHostWatchProcess') { throw 'console module must spawn watch via Start-WinMintHostWatchProcess' }
if ($console -notmatch 'ParameterSetName = ''Elevate''') { throw 'console module must expose -Elevate parameter set' }
if ($console -notmatch 'transcriptLocked') { throw 'console module must enforce single-flight transcript lock' }
if ($console -notmatch 'overlapAlive') { throw 'console module must enforce overlapAlive single-flight' }
if ($console -notmatch '\$ProcessStarter') { throw 'console module must expose ProcessStarter for behavioural spawn contracts' }
if ($helper -match 'function Resolve-WinMintWindowsTerminal') { throw 'progress helper must not own wt resolve' }
if ($helper -match 'function Start-WinMintHostConsole') { throw 'progress helper must not own Start-WinMintHostConsole' }
if ($servicingProgress -notmatch 'UseOSCIndicator') { throw 'servicing progress helper must set Progress.UseOSCIndicator when interactive VT' }
$sampleBar = '[=====     50.0%                          ]'
if (-not (Test-WinMintDismProgressBarLine -Line $sampleBar)) { throw 'DISM bar detector missed bracket percent line' }
if (Test-WinMintDismProgressBarLine -Line 'quality hash 50% leaf.msu') { throw 'DISM bar detector false positive on milestone' }
if (Test-WinMintDismProgressBarLine -Line '') { throw 'empty DISM bar line must be non-match (not throw)' }
if ($servicingProgress -match 'function Test-WinMintDismProgressBarLine \{[\s\S]{0,120}\[Parameter\(Mandatory\)\]') {
    throw 'Test-WinMintDismProgressBarLine must allow empty Line (not Mandatory)'
}

$plan = Get-Content -LiteralPath (Join-Path $repo 'servicing/Invoke-ServicingPlan.ps1') -Raw -Encoding utf8
if ($plan -notmatch 'Write-ServicingProgress\.ps1') { throw 'elevated loop must dot-source Write-ServicingProgress.ps1' }
if ($plan -notmatch 'Write-WinMintHostPhase') { throw 'elevated loop must print host phases' }
if ($plan -notmatch 'Write-WinMintHostProgress') { throw 'elevated loop must drive Write-Progress' }
if ($plan -notmatch 'Invoke-WinMintLoggedKernel') { throw 'elevated loop must log kernels through Invoke-WinMintLoggedKernel' }
if ($servicingProgress -notmatch 'function Invoke-WinMintLoggedKernel') { throw 'servicing progress helper must define Invoke-WinMintLoggedKernel' }
if ($servicingProgress -notmatch 'Write-WinMintHostHeartbeat -Opcode') { throw 'heartbeat helper not called with -Opcode' }
if ($servicingProgress -notmatch 'Test-WinMintDismProgressBarLine') { throw 'logged kernel must skip DISM progress bar lines' }
if (-not (Get-Command Invoke-WinMintLoggedKernel -ErrorAction SilentlyContinue)) { throw 'Invoke-WinMintLoggedKernel must be dot-sourceable from Write-ServicingProgress.ps1' }
$kernelDir = New-ContractTempDir -Prefix 'winmint-logged-kernel'
try {
    $kernelProbe = Join-Path $kernelDir 'winmint-logged-kernel.ps1'
    $kernelLog = Join-Path $kernelDir 'winmint-logged-kernel.log'
    Set-Content -LiteralPath $kernelProbe -Encoding utf8 -Value @(
        "Write-Output 'kernel-line'"
        "Write-Output '$sampleBar'"
        "Write-Host 'kernel-host'"
        'Start-Sleep -Seconds 4'
    )
    Invoke-WinMintLoggedKernel -Path $kernelProbe -Parameters @{} -LogFile $kernelLog -Opcode 'ProbeOp' -QuietSeconds 1
    $kernelText = Get-Content -LiteralPath $kernelLog -Raw -Encoding utf8
}
finally {
    Remove-Item -LiteralPath $kernelDir -Recurse -Force -ErrorAction SilentlyContinue
}
if ($kernelText -notmatch 'kernel-line') { throw 'logged kernel dropped stdout' }
if ($kernelText -notmatch 'kernel-host') { throw 'logged kernel dropped host line' }
if ($kernelText -match [regex]::Escape($sampleBar)) { throw 'logged kernel must not tee DISM progress bars' }
if ($kernelText -notmatch 'ProbeOp running') { throw 'silent kernel produced no heartbeat' }
if ($plan -notmatch "seq=.*`r?`n.*stage=.*`r?`n.*log=") { throw 'apply-status schema keys changed' }
if ($plan -match "Resolve-KernelScript.*Write-WinMintHostProgress") { throw 'helper must not be an opcode kernel' }

$quality = Get-Content -LiteralPath (Join-Path $repo 'servicing/Add-QualityUpdates.ps1') -Raw -Encoding utf8
if ($quality -notmatch 'Write-ServicingProgress\.ps1') { throw 'AddQualityUpdates must dot-source Write-ServicingProgress.ps1' }
if ($quality -notmatch 'quality package-set start') { throw 'AddQualityUpdates must announce package-set discovery' }
if ($quality -notmatch 'Catalog BITS start') { throw 'AddQualityUpdates must announce BITS' }
if ($quality -notmatch 'quality hash start') { throw 'AddQualityUpdates must announce hash' }
if ($quality -notmatch 'quality expand start') { throw 'AddQualityUpdates must announce expand' }
if ($quality -notmatch 'quality packages apply') { throw 'AddQualityUpdates must announce package apply' }
if ($quality -notmatch 'Get-WinMintHeartbeatSha256') { throw 'AddQualityUpdates must call Get-WinMintHeartbeatSha256' }
if (-not (Get-Command Get-WinMintHeartbeatSha256 -ErrorAction SilentlyContinue)) { throw 'Get-WinMintHeartbeatSha256 must be dot-sourceable from Write-ServicingProgress.ps1' }
$hashDir = New-ContractTempDir -Prefix 'winmint-heartbeat-sha256'
try {
    $hashSample = Join-Path $hashDir 'winmint-heartbeat-sha256.txt'
    Set-Content -LiteralPath $hashSample -Value 'winmint-heartbeat' -Encoding ascii -NoNewline
    $heartbeat = @(Get-WinMintHeartbeatSha256 -Path $hashSample) | Select-Object -Last 1
    $expectedSha = (Get-FileHash -LiteralPath $hashSample -Algorithm SHA256).Hash.ToLowerInvariant()
}
finally {
    Remove-Item -LiteralPath $hashDir -Recurse -Force -ErrorAction SilentlyContinue
}
if ($heartbeat -ne $expectedSha) { throw "heartbeat sha256 $heartbeat != $expectedSha" }
$searchAt = $quality.IndexOf('quality package-set start')
$resolvedAt = $quality.IndexOf('$set = Get-WinMintQualityPackageSet')
$bitsAt = $quality.IndexOf('Catalog BITS start')
$lcuAt = $quality.IndexOf('$lcuPath = Get-WinMintCatalogPayload')
if (-not ($searchAt -ge 0 -and $searchAt -lt $resolvedAt)) { throw 'quality package-set start must not live inside the $set assignment' }
if (-not ($bitsAt -ge 0 -and $bitsAt -lt $lcuAt)) { throw 'Catalog BITS start must not live inside the $lcuPath assignment' }
foreach ($fn in [regex]::Matches($quality, '(?ms)^function\s+\S+.*?^}')) {
    if ($fn.Value -match 'quality package-set start') { throw 'quality package-set start must not live inside a function' }
    if ($fn.Value -match 'Catalog BITS start') { throw 'Catalog BITS start must not live inside a function' }
}

$smoke = @(
    Get-Content -LiteralPath (Join-Path $repo 'tools/vm/Invoke-Smoke.ps1') -Raw -Encoding utf8
    Get-Content -LiteralPath (Join-Path $repo 'tools/vm/SmokeVmLifecycle.ps1') -Raw -Encoding utf8
    Get-Content -LiteralPath (Join-Path $repo 'tools/vm/SmokeGuestProbe.ps1') -Raw -Encoding utf8
) -join "`n"
if ($smoke -notmatch 'Write-WinMintHostPhase') { throw 'Smoke host lines must use helper phase' }
if ($smoke -notmatch 'wait \$\{elapsedMin\}m') { throw 'Smoke wait must print a beat every poll' }
if ($smoke -notmatch 'packages\.evidence\.json') { throw 'Smoke must pull packages.evidence.json when the guest wrote it' }
if ($smoke -match 'Start-Sleep -Seconds 30') { throw 'Smoke wait poll must stay at 20s so the beat is visible' }
if ($smoke -notmatch 'Write-WinMintHostProgress') { throw 'Smoke host lines must use helper progress' }
if ($smoke -notmatch 'Write-WinMintHostProgress -Activity wait -Status') { throw 'wait phase uses helper without percent' }
if ($smoke -match 'PercentComplete') { throw 'Smoke wait must not invent a fake percent' }
if ($smoke -notmatch 'Start-WinMintHostWatchProcess') { throw 'Invoke-Smoke must use Start-WinMintHostWatchProcess' }
$spawnAt = $smoke.IndexOf('Start-WinMintHostWatchProcess')
if ($spawnAt -lt 0) { throw 'Invoke-Smoke must spawn watch via Start-WinMintHostWatchProcess' }
$spawn = $smoke.Substring($spawnAt, [Math]::Min(400, $smoke.Length - $spawnAt))
if ($spawn -notmatch 'PriorRunId') { throw 'spawned watcher must receive leftover or empty PriorRunId' }
if ($spawn -match '\$runId') { throw 'spawned watcher must not receive this run''s already-written runId as PriorRunId' }
$suspendWarnAt = $smoke.IndexOf('Could not capture/suspend VM after failure')
if ($suspendWarnAt -lt 0) { throw 'Smoke fail missing suspend-try warning' }
$completedAfterFailTry = $false
foreach ($m in [regex]::Matches($smoke, 'Write-WinMintHostProgress -Activity Smoke -Completed')) {
    if ($m.Index -gt $suspendWarnAt) { $completedAfterFailTry = $true }
}
if (-not $completedAfterFailTry) { throw 'Smoke fail must Completed after suspend try (including skip)' }

$watchHost = Get-Content -LiteralPath (Join-Path $repo 'tools/host/Watch-Host.ps1') -Raw -Encoding utf8
if ($watchHost -notmatch 'WinMint\.Watch') { throw 'Watch-Host smoke/check/apply must launch WinMint.Watch' }
if ($watchHost -notmatch 'dotnet.*exec') { throw 'Watch-Host smoke/check/apply must dotnet exec WinMint.Watch.dll' }
if ($watchHost -notmatch 'Resolve-WinMintWatchDll') { throw 'Watch-Host must resolve WinMint.Watch.dll under src/' }
if ($watchHost -notmatch 'artifacts/watch') { throw 'Watch-Host must prefer artifacts/watch publish leaf' }
if ($watchHost -notmatch '--kind') { throw 'Watch-Host must pass --kind to WinMint.Watch.dll' }
if ($watchHost -notmatch '--path') { throw 'Watch-Host check must pass --path to WinMint.Watch.dll' }
if ($watchHost -notmatch 'MarkerPath') { throw 'Watch-Host must accept -MarkerPath for spawn marker' }
if ($watchHost -match 'Get-Date') { throw 'Watch-Host must not pass Get-Date as a dashboard clock' }

$just = Get-Content -LiteralPath (Join-Path $repo 'Justfile') -Raw -Encoding utf8
$watchAttach = Get-Content -LiteralPath (Join-Path $repo 'tools/host/Invoke-WinMintHostWatchAttach.ps1') -Raw -Encoding utf8
if ($watchAttach -notmatch 'WinMintHostConsole\.ps1') {
    throw 'watch attach helper must dot-source WinMintHostConsole.ps1'
}
if ($watchAttach -notmatch 'Start-WinMintHostConsole\s+-Here') {
    throw 'watch attach helper must call Start-WinMintHostConsole -Here'
}
if ($just -notmatch 'Invoke-WinMintHostWatchAttach\.ps1') {
    throw 'just watch-smoke/apply must route through Invoke-WinMintHostWatchAttach'
}
if ($just -notmatch 'Invoke-WinMintHostWatchAttach\.ps1.*-Kind apply') {
    throw 'just watch-apply must pass -Kind apply via attach helper'
}
if ($just -match '(?ms)^watch-(?:smoke|apply)[^\n]*:\s*\r?\n[^\n]*Watch-Host\.ps1') {
    throw 'just watch-smoke/apply must not call Watch-Host.ps1 directly'
}
if ($just -match 'Get-Content -LiteralPath.*apply-status') { throw 'just watch-apply must not Get-Content -Wait the apply-status file' }

$hostConsole = Get-Content -LiteralPath (Join-Path $repo 'tools/host/WinMintHostConsole.ps1') -Raw -Encoding utf8
if ($hostConsole -notmatch '\[switch\]\s*\$Here') { throw 'WinMintHostConsole must expose -Here for in-console attach' }
if ($hostConsole -notmatch "disposition\s*=\s*'RunHere'") {
    throw 'WinMintHostConsole -Here must return RunHere disposition'
}

$old = $PSStyle.OutputRendering
# Host may still embed ANSI in $PSStyle strings under PlainText; strip for layout asserts.
$plain = { param([string] $Text) ($Text -replace '\x1b\[[0-9;]*m', '') -replace "`r", '' }
try {
    $PSStyle.OutputRendering = 'PlainText'
    $clipDash = & $plain (Format-WinMintHostWatch -Title 'check' -Verdict 'continue' -Phase 'test' `
        -Leaf 'Test-Long.ps1' -LastHostLine ('Running Check=' + ('p' * 200)))
    if ($clipDash -isnot [string]) { throw 'Format-WinMintHostWatch must return a string' }
    foreach ($clipLine in @($clipDash -split "`n")) {
        if ($clipLine.Length -gt 120) { throw "watch row exceeds clip budget: $($clipLine.Length) chars" }
    }
    if ($clipDash -notmatch [char]0x2026) { throw 'watch must ellipsis-clip long host rows' }

    $checkDash = & $plain (Format-WinMintHostWatch -Title 'check' -Verdict 'continue' -Phase 'test' -Leaf '' -LastHostLine 'dotnet test')
    if ($checkDash -match 'stall') { throw 'check layout must omit stall/wall' }
    if ($checkDash -match 'heartbeat') { throw 'check layout must omit VM/heartbeat' }
    if ($checkDash -notmatch 'verdict') { throw 'check layout missing verdict' }
    if ($checkDash -notmatch 'test') { throw 'check layout missing phase' }
    if ($checkDash -notmatch 'dotnet test') { throw 'check layout missing last host line' }
    if ($checkDash -match '12:00:00') { throw 'check layout must omit clock' }

    Write-WinMintHostPhase -Lane Apply -Name 'AddQualityUpdates' -Index 9 -Count 14 -Outcome ok -DurationMs 1234
    Write-WinMintHostProgress -Activity Apply -Status 'AddQualityUpdates' -PercentComplete 64
    Write-WinMintHostProgress -Activity Apply -Completed
}
finally {
    $PSStyle.OutputRendering = $old
}

Write-Output 'Test-WinMintHostProgress ok'
