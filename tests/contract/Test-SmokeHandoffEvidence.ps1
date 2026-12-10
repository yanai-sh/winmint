#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')
. (Join-Path $repo 'tools/vm/SmokeStatus.ps1')
. (Join-Path $repo 'tools/host/Write-WinMintHostProgress.ps1')

$smoke = @(
    Read-RepoText -RelativePath 'tools/vm/Invoke-Smoke.ps1' -RepoRoot $repo
    Read-RepoText -RelativePath 'tools/vm/SmokeGuestProbe.ps1' -RepoRoot $repo
) -join "`n"
$convergeSrc = Read-RepoText -RelativePath 'tools/vm/SmokeConverge.ps1' -RepoRoot $repo
$assertSrc = Read-RepoText -RelativePath 'tools/vm/Assert-SmokeEvidence.ps1' -RepoRoot $repo

if ($smoke -notmatch 'Select-WinMintGuestEvidencePath') { throw 'guest evidence must select by outcome, not LastWriteTime' }
if ($smoke -notmatch 'Get-WinMintGuestHandoffReadiness') {
    throw 'Invoke-Smoke must classify guest snap via Get-WinMintGuestHandoffReadiness'
}
if ($assertSrc -notmatch 'Get-WinMintGuestHandoffReadiness') {
    throw 'Assert-SmokeEvidence must share Get-WinMintGuestHandoffReadiness facts'
}
if ($assertSrc -match "statusCode -ne 'jobs\.ok'") {
    throw 'Assert-SmokeEvidence must not restate jobs.ok statusCode; handoff readiness owns that fact'
}
if ($convergeSrc -notmatch 'function Get-WinMintGuestHandoffReadiness') {
    throw 'SmokeConverge must define Get-WinMintGuestHandoffReadiness'
}
if ($assertSrc -notmatch 'SmokeConverge\.ps1') {
    throw 'Assert-SmokeEvidence must dot-source SmokeConverge (handoff locality)'
}
if ($smoke -notmatch 'Resolve-WinMintSmokeGuestCredential') {
    throw 'Invoke-Smoke must resolve guest credentials via Resolve-WinMintSmokeGuestCredential'
}
if ($smoke -notmatch 'ExpectNativePackageAudit:\$expectNativePackageAudit') {
    throw 'assert splat must bind -ExpectNativePackageAudit as a switch, not a positional string'
}
if ($smoke -notmatch "kind -ceq 'package\.auditNative'") {
    throw 'ExpectNativePackageAudit must key off payload/jobs.json package.auditNative (not Profile.packages.winget)'
}
if ($assertSrc -match 'Profile had winget packages') {
    throw 'Assert-SmokeEvidence must not treat authored Profile.packages.winget as guest plan truth'
}
if ($smoke -notmatch 'ExplorerRunning') {
    throw 'Live handoff probe must check explorer.exe is running'
}

$tmp = New-ContractTempDir -Prefix 'smoke-handoff'
try {
    $applyWork = Join-Path $tmp 'apply-work'
    New-Item -ItemType Directory -Force -Path $applyWork | Out-Null
    Set-Content -LiteralPath (Join-Path $applyWork 'apply-status.txt') -Value "stage=failed:AddQualityUpdates`nlog=x" -Encoding utf8
    '{"message":"combined LCU missing SSU"}' | Set-Content -LiteralPath (Join-Path $applyWork 'failure.json') -Encoding utf8
    if ((Get-WinMintApplyHostFailure -WorkDirectory $applyWork) -cne 'combined LCU missing SSU') { throw 'apply-status projects failure.json' }
    Set-Content -LiteralPath (Join-Path $applyWork 'apply-status.txt') -Value "stage=failed:MountInstallWim`nlog=x" -Encoding utf8
    '{"message":"servicing already active"}' | Set-Content -LiteralPath (Join-Path $applyWork 'failure.json') -Encoding utf8
    $lockFail = Get-WinMintApplyHostFailure -WorkDirectory $applyWork
    if ($lockFail -notmatch 'servicing already active — another Apply holds') {
        throw "expected servicing-lock fail line, got: $lockFail"
    }
    if ((Format-WinMintServicingLockFailure -Message 'boom servicing already active here') -notmatch 'ImageServicing lock') {
        throw 'Format-WinMintServicingLockFailure must rewrite servicing already active'
    }
    Set-Content -LiteralPath (Join-Path $applyWork 'apply-status.txt') -Value "stage=MountInstallWim`n" -Encoding utf8
    if ($null -ne (Get-WinMintApplyHostFailure -WorkDirectory $applyWork)) {
        throw 'Get-WinMintApplyHostFailure must ignore a live Apply'
    }

    $evDir = Join-Path $tmp 'guest-ev'
    New-Item -ItemType Directory -Force -Path $evDir | Out-Null
    '{"outcome":"Reboot"}' | Set-Content -LiteralPath (Join-Path $evDir 'evidence-newer-reboot.json') -Encoding utf8
    '{"outcome":"Complete"}' | Set-Content -LiteralPath (Join-Path $evDir 'evidence-older-complete.json') -Encoding utf8
    (Get-Item -LiteralPath (Join-Path $evDir 'evidence-newer-reboot.json')).LastWriteTimeUtc = [datetime]::UtcNow
    (Get-Item -LiteralPath (Join-Path $evDir 'evidence-older-complete.json')).LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-2)
    $picked = Select-WinMintGuestEvidencePath -Directory $evDir
    if ($picked -notmatch 'evidence-older-complete') {
        throw "Select-WinMintGuestEvidencePath must prefer Complete over newer Reboot, got $picked"
    }

    $evNew = Join-Path $tmp 'guest-ev-newest'
    New-Item -ItemType Directory -Force -Path $evNew | Out-Null
    '{"outcome":"Complete"}' | Set-Content -LiteralPath (Join-Path $evNew 'evidence-20260101000000000-old.json') -Encoding utf8
    '{"outcome":"Complete","statusCode":"jobs.ok","phases":["jobs.ok"]}' |
        Set-Content -LiteralPath (Join-Path $evNew 'evidence-20260201000000000-new.json') -Encoding utf8
    $newest = Select-WinMintGuestEvidencePath -Directory $evNew
    if ($newest -notmatch 'evidence-20260201000000000-new') {
        throw "Select-WinMintGuestEvidencePath must pick newest Complete, got $newest"
    }

    $evRun = Join-Path $tmp 'guest-ev-runid'
    New-Item -ItemType Directory -Force -Path $evRun | Out-Null
    '{"outcome":"Complete","smokeRunId":"old-run"}' |
        Set-Content -LiteralPath (Join-Path $evRun 'evidence-20260101000000001.json') -Encoding utf8
    '{"outcome":"Complete","smokeRunId":"this-run","statusCode":"jobs.ok"}' |
        Set-Content -LiteralPath (Join-Path $evRun 'evidence-20260101000000002.json') -Encoding utf8
    if ($null -ne (Select-WinMintGuestEvidencePath -Directory $evRun -RequiredSmokeRunId 'missing')) {
        throw 'Select-WinMintGuestEvidencePath must reject when no evidence matches RequiredSmokeRunId'
    }
    $matched = Select-WinMintGuestEvidencePath -Directory $evRun -RequiredSmokeRunId 'this-run'
    if ($matched -notmatch 'evidence-20260101000000002') {
        throw "Select-WinMintGuestEvidencePath must pick matching smokeRunId, got $matched"
    }

    $noStamp = [pscustomobject]@{
        outcome    = 'Complete'
        statusCode = 'jobs.ok'
        phases     = @('shell.firstPaint', 'jobs.ok', 'oobe.dismiss')
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $noStamp `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -RequiredSmokeRunId 'this-run') -cne 'wait-handoff') {
        throw 'Complete without matching smokeRunId must wait-handoff when RequiredSmokeRunId is set'
    }
    if (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $noStamp `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -RequiredSmokeRunId 'this-run') {
        throw 'Complete without matching smokeRunId must fail when RequiredSmokeRunId is set'
    }

    # First red (#130): Complete Evidence + Supervisor still alive -> not ready.
    $completeAlive = [pscustomobject]@{
        outcome    = 'Complete'
        statusCode = 'jobs.ok'
        phases     = @('shell.firstPaint', 'jobs.ok', 'oobe.dismiss')
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $completeAlive `
            -LiveShell 'explorer.exe' -SupervisorRunning:$true) -cne 'wait-handoff') {
        throw 'Complete + Supervisor alive must be wait-handoff (not ready)'
    }

    $staleComplete = [pscustomobject]@{
        outcome    = 'Complete'
        statusCode = 'jobs.ok'
        phases     = @('shell.firstPaint', 'jobs.ok')
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $staleComplete `
            -LiveShell 'C:\Windows\WinMint\Supervisor.exe' -SupervisorRunning:$true) -cne 'wait-handoff') {
        throw 'Complete without oobe.dismiss under Supervisor must wait-handoff'
    }
    if (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $staleComplete `
            -LiveShell 'C:\Windows\WinMint\Supervisor.exe' -SupervisorRunning:$true) {
        throw 'Complete evidence must not pass while Supervisor is still running'
    }
    $noDismiss = [pscustomobject]@{
        outcome    = 'Complete'
        statusCode = 'jobs.ok'
        phases     = @('shell.firstPaint', 'jobs.ok')
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $noDismiss `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false) -cne 'wait-handoff') {
        throw 'Complete without oobe.dismiss must wait-handoff'
    }
    if (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $noDismiss `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false) {
        throw 'Complete evidence without oobe.dismiss must fail handoff gate'
    }
    $handoff = [pscustomobject]@{
        outcome    = 'Complete'
        statusCode = 'jobs.ok'
        phases     = @('shell.firstPaint', 'jobs.ok', 'oobe.dismiss')
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false) -cne 'ready') {
        throw 'Complete + explorer shell + no Supervisor must be ready'
    }
    if (-not (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false)) {
        throw 'Complete + explorer shell + no Supervisor must pass handoff gate'
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$true) -cne 'wait-handoff') {
        throw 'Supervisor running must wait-handoff even with Complete evidence'
    }
    if (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$true) {
        throw 'Supervisor running must fail handoff gate even with Complete evidence'
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -ExplorerRunning $false) -cne 'wait-handoff') {
        throw 'live mode must wait-handoff when explorer.exe is not running'
    }
    if (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -ExplorerRunning $false) {
        throw 'live mode must fail-close when explorer.exe is not running'
    }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -ExplorerRunning $true) -cne 'ready') {
        throw 'live mode must be ready when explorer.exe is running'
    }
    if (-not (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $handoff `
            -LiveShell 'explorer.exe' -SupervisorRunning:$false -ExplorerRunning $true)) {
        throw 'live mode must pass when explorer.exe is running'
    }

    $rebootDoc = [pscustomobject]@{ outcome = 'Reboot' }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $rebootDoc -LiveShell '') -cne 'wait-reboot') {
        throw 'Reboot evidence must be wait-reboot'
    }
    $failedDoc = [pscustomobject]@{ outcome = 'Failed' }
    if ((Get-WinMintGuestHandoffReadiness -EvidenceDoc $failedDoc -LiveShell '') -cne 'failed') {
        throw 'Failed evidence must be failed'
    }
    if (-not (Test-WinMintGuestEvidenceTerminal -EvidenceDoc $failedDoc -LiveShell '')) {
        throw 'Failed evidence must be terminal for the wait loop'
    }

    $evRebootOnly = Join-Path $tmp 'guest-ev-reboot'
    New-Item -ItemType Directory -Force -Path $evRebootOnly | Out-Null
    '{"outcome":"Reboot"}' | Set-Content -LiteralPath (Join-Path $evRebootOnly 'evidence-20260101000000010.json') -Encoding utf8
    $rebootPath = Select-WinMintGuestEvidencePath -Directory $evRebootOnly
    if ($rebootPath -notmatch 'evidence-20260101000000010') {
        throw "Select must return Reboot when no Complete/Failed, got $rebootPath"
    }

    $credDir = Join-Path $tmp 'creds'
    New-Item -ItemType Directory -Force -Path $credDir | Out-Null
    '{"schemaVersion":"winmint.profile/v1","account":{"username":"winmint","password":"inline"}}' |
        Set-Content -LiteralPath (Join-Path $credDir 'inline.json') -Encoding utf8
    $inlineCred = Resolve-WinMintSmokeGuestCredential -ProfilePath (Join-Path $credDir 'inline.json')
    if ($inlineCred.UserName -cne 'winmint') { throw 'inline password username' }

    $secret = Join-Path $credDir 'secret.txt'
    Set-Content -LiteralPath $secret -Value "path-pass`n" -NoNewline -Encoding utf8
    '{"schemaVersion":"winmint.profile/v1","account":{"username":"yanai","passwordPath":"secret.txt"}}' |
        Set-Content -LiteralPath (Join-Path $credDir 'path.json') -Encoding utf8
    $pathCred = Resolve-WinMintSmokeGuestCredential -ProfilePath (Join-Path $credDir 'path.json')
    if ($pathCred.UserName -cne 'yanai') { throw 'passwordPath username' }
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pathCred.Password)
    try {
        if (([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)) -cne 'path-pass') { throw 'passwordPath contents' }
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }

    '{"schemaVersion":"winmint.profile/v1","account":{"username":"yanai","passwordPath":"missing.password"}}' |
        Set-Content -LiteralPath (Join-Path $credDir 'missing.json') -Encoding utf8
    Assert-Throws -Action { Resolve-WinMintSmokeGuestCredential -ProfilePath (Join-Path $credDir 'missing.json') } `
        -ExpectedPattern 'missing file' -Case 'missing passwordPath must throw'

    '{"schemaVersion":"winmint.profile/v1","account":{"username":"yanai","passwordPath":"\\scratch\\pw"}}' |
        Set-Content -LiteralPath (Join-Path $credDir 'rooted.json') -Encoding utf8
    Assert-Throws -Action { Resolve-WinMintSmokeGuestCredential -ProfilePath (Join-Path $credDir 'rooted.json') } `
        -ExpectedPattern 'root-relative' -Case 'root-relative passwordPath must throw'

    '{"schemaVersion":"winmint.profile/v1","account":{"mode":"localAutoLogon","username":"winmint"}}' |
        Set-Content -LiteralPath (Join-Path $credDir 'nopw.json') -Encoding utf8
    Assert-Throws -Action { Resolve-WinMintSmokeGuestCredential -ProfilePath (Join-Path $credDir 'nopw.json') } `
        -ExpectedPattern 'password' -Case 'missing password must throw'
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output 'Test-SmokeHandoffEvidence ok'
exit 0
