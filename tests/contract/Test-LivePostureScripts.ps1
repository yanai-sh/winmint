#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'ContractTestHelpers.ps1')

$liveDir = Join-Path $repo 'post-install'
$registryTasks = @(
    'Disable-ConsumerFeatures.ps1'
    'Set-QuietTaskbar.ps1'
    'Disable-EdgePromotions.ps1'
    'Set-ExplorerView.ps1'
    'Set-SystemPolicy.ps1'
)
$registryForbidden = @(
    'GlobalUserDisabled'
    'SvcHostSplitThresholdInKB'
    'Set-Service'
    'ConsentPromptBehaviorAdmin'
    'Set-WinHomeLocation'
    'Set-ReservedStorageState'
    'Remove-WindowsCapability'
    'OneDriveSetup.exe'
    'Remove-AppxPackage'
    'New-ItemProperty'
    'Registry.ps1'
)

# --- PS 5.1 parse, elevation, parameter, and standalone posture for every post-install script ---
$liveScripts = @(Get-ChildItem -LiteralPath $liveDir -Filter '*.ps1' -File -Recurse | Sort-Object FullName)
Assert-True ($liveScripts.Count -ge 11) "Expected at least 11 post-install scripts, found $($liveScripts.Count)"

foreach ($file in $liveScripts) {
    $body = Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
    Assert-True ($parseErrors.Count -eq 0) "$($file.Name) has parse errors: $(($parseErrors | ForEach-Object { $_.Message }) -join '; ')"

    # #requires -Version 5.1 and #requires -RunAsAdministrator parsed by the PowerShell AST.
    Assert-True ($null -ne $ast.ScriptRequirements) "$($file.Name) missing #requires directives"
    Assert-True ($ast.ScriptRequirements.RequiredPSVersion -eq [version]'5.1') "$($file.Name) must require PowerShell 5.1"
    Assert-True ([bool]$ast.ScriptRequirements.IsElevationRequired) "$($file.Name) must require #requires -RunAsAdministrator"
    Assert-False ($body.Contains('#requires -Version 7')) "$($file.Name) must not require PowerShell 7"

    # No PowerShell 7-only operators or dot-sourcing.
    $ps7OnlyTokens = @($tokens | Where-Object { $_.Kind -in @('AndAnd', 'OrOr', 'QuestionQuestion', 'QuestionQuestionEquals') })
    Assert-True ($ps7OnlyTokens.Count -eq 0) "$($file.Name) contains PS7-only operator tokens"
    Assert-False ($body.Contains('&&')) "$($file.Name) must not use &&"
    Assert-False ($body.Contains('??')) "$($file.Name) must not use ??"
    Assert-False ($body.Contains('. (Join-Path')) "$($file.Name) must not dot-source sibling scripts"

    # Every post-install script exposes [switch] $DryRun.
    $paramNames = @()
    $dryRunParam = $null
    if ($null -ne $ast.ParamBlock) {
        foreach ($p in $ast.ParamBlock.Parameters) {
            $name = $p.Name.VariablePath.UserPath
            $paramNames += $name
            if ($name -eq 'DryRun') { $dryRunParam = $p }
        }
    }
    Assert-True ($null -ne $dryRunParam) "$($file.Name) must expose -DryRun parameter"
    Assert-True ($dryRunParam.StaticType -eq [switch]) "$($file.Name) -DryRun must be [switch]"

    # Standalone posture: only orchestrators and registry tasks may reference $PSScriptRoot.
    if ($registryTasks -contains $file.Name) {
        Assert-Contains -Text $body -Needle "`$regExe = Join-Path `$PSScriptRoot 'Set-RegExeValue.ps1'" `
            -Message "$($file.Name) must resolve Set-RegExeValue.ps1 via PSScriptRoot"
        Assert-True (([regex]::Matches($body, 'PSScriptRoot')).Count -eq 1) `
            "$($file.Name) must reference PSScriptRoot exactly once"
    }
    elseif ($file.Name -notin @('Apply-LivePosture.ps1', 'Apply-Registry.ps1')) {
        Assert-False ($body.Contains('PSScriptRoot')) "$($file.Name) must stand alone without PSScriptRoot"
    }
}

# --- Apply-LivePosture.ps1 orchestrator ordering & parameters ---
$liveOrchestratorPath = Join-Path $liveDir 'Apply-LivePosture.ps1'
$liveOrchestrator = Get-Content -LiteralPath $liveOrchestratorPath -Raw -Encoding utf8
$idxRegistry = $liveOrchestrator.IndexOf('Apply-Registry.ps1', [StringComparison]::Ordinal)
$idxOneDrive = $liveOrchestrator.IndexOf('Uninstall-OneDrive.ps1', [StringComparison]::Ordinal)
$idxInbox = $liveOrchestrator.IndexOf('Remove-InboxApps.ps1', [StringComparison]::Ordinal)
$idxDrivers = $liveOrchestrator.LastIndexOf('Install-SurfaceDrivers.ps1', [StringComparison]::Ordinal)
Assert-True ($idxRegistry -ge 0 -and $idxRegistry -lt $idxOneDrive -and $idxOneDrive -lt $idxInbox -and $idxInbox -lt $idxDrivers) `
    'Apply-LivePosture.ps1 must invoke Apply-Registry, Uninstall-OneDrive, Remove-InboxApps, then Install-SurfaceDrivers'
Assert-Contains -Text $liveOrchestrator -Needle '[switch] $Drivers' -Message 'Apply-LivePosture.ps1 must expose -Drivers switch'
Assert-Contains -Text $liveOrchestrator -Needle 'Missing $Name next to this script.' -Message 'Apply-LivePosture.ps1 must fail closed on missing sibling'

# --- Apply-Registry.ps1 & registry task scripts ---
$registryOrchestrator = Get-Content -LiteralPath (Join-Path $liveDir 'Apply-Registry.ps1') -Raw -Encoding utf8
Assert-Contains -Text $registryOrchestrator -Needle 'Missing $Name next to this script.' -Message 'Apply-Registry.ps1 must fail closed on missing sibling'
Assert-False ($registryOrchestrator.Contains('Set-RegExeValue.ps1')) 'Apply-Registry.ps1 must not call Set-RegExeValue.ps1 directly'
Assert-False ($registryOrchestrator.Contains('Registry.ps1')) 'Apply-Registry.ps1 must not reference retired Registry.ps1'

$lastIdx = -1
foreach ($task in $registryTasks) {
    $at = $registryOrchestrator.IndexOf($task, [StringComparison]::Ordinal)
    Assert-True ($at -gt $lastIdx) "Apply-Registry.ps1 missing or out-of-order task: $task"
    $lastIdx = $at

    $taskBody = Get-Content -LiteralPath (Join-Path $liveDir "registry\$task") -Raw -Encoding utf8
    foreach ($banned in @('function Set-RegValue', 'Set-RegDword', 'Set-RegString', 'Set-RegExpand', 'System32\reg.exe', '. $regExe')) {
        Assert-False ($taskBody.Contains($banned)) "$task must not contain '$banned'"
    }
    Assert-Contains -Text $taskBody -Needle '& $regExe ' -Message "$task must invoke Set-RegExeValue.ps1"
    Assert-Contains -Text $taskBody -Needle '-DryRun:$DryRun' -Message "$task must forward -DryRun"
}

foreach ($regFile in @(Get-ChildItem -LiteralPath (Join-Path $liveDir 'registry') -Filter '*.ps1' -File)) {
    $regBody = Get-Content -LiteralPath $regFile.FullName -Raw -Encoding utf8
    foreach ($word in $registryForbidden) {
        Assert-False ($regBody.Contains($word)) "$($regFile.Name) must not contain forbidden token '$word'"
    }
}

# --- Set-RegExeValue.ps1 parameter & writer contract ---
$writerPath = Join-Path $liveDir 'registry\Set-RegExeValue.ps1'
$writerBody = Get-Content -LiteralPath $writerPath -Raw -Encoding utf8
$writerErrors = $null
$writerAst = [System.Management.Automation.Language.Parser]::ParseFile($writerPath, [ref]$null, [ref]$writerErrors)
$writerParams = @($writerAst.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
foreach ($need in @('Path', 'Name', 'Type', 'Data', 'DryRun')) {
    Assert-True ($writerParams -contains $need) "Set-RegExeValue.ps1 missing -$need parameter"
}
Assert-Contains -Text $writerBody -Needle 'System32\reg.exe' -Message 'Set-RegExeValue.ps1 must invoke System32\reg.exe'
Assert-Contains -Text $writerBody -Needle "`$ErrorActionPreference = 'Continue'" -Message 'Set-RegExeValue.ps1 must keep PS 5.1 Continue around native stderr'
Assert-Contains -Text $writerBody -Needle 'Access is denied' -Message 'Set-RegExeValue.ps1 must handle Access is denied'
Assert-Contains -Text $writerBody -Needle 'left unchanged:' -Message 'Set-RegExeValue.ps1 must report access-denied keys as left unchanged'
Assert-Contains -Text $writerBody -Needle 'dry-run: $Path $Name = $Data' -Message 'Set-RegExeValue.ps1 dry-run output contract'
Assert-Contains -Text $writerBody -Needle '^(HKLM|HKCU):' -Message 'Set-RegExeValue.ps1 must restrict to HKLM/HKCU'
Assert-Contains -Text $writerBody -Needle '& $reg add ' -Message 'Set-RegExeValue.ps1 must use reg add'
Assert-False ($writerBody.Contains('function ')) 'Set-RegExeValue.ps1 must stay function-free'

# --- Remove-InboxApps.ps1 PS 5.1 / DISM compatibility contract ---
$inboxBody = Get-Content -LiteralPath (Join-Path $liveDir 'Remove-InboxApps.ps1') -Raw -Encoding utf8
Assert-Contains -Text $inboxBody -Needle 'Deprovisioned' -Message 'Remove-InboxApps.ps1 must stamp Deprovisioned marks'
Assert-Contains -Text $inboxBody -Needle 'Clipchamp.Clipchamp_yxz26nhyzhsrt' -Message 'Remove-InboxApps.ps1 must map Clipchamp fallback PFN'
Assert-Contains -Text $inboxBody -Needle 'UseWindowsPowerShell' -Message 'Remove-InboxApps.ps1 must load Appx via Windows PowerShell compatibility on PS 7'
Assert-Contains -Text $inboxBody -Needle 'dism.exe /Online /Get-ProvisionedAppxPackages /English' -Message 'Remove-InboxApps.ps1 must list provisioned packages via dism.exe'
Assert-Contains -Text $inboxBody -Needle '/Remove-ProvisionedAppxPackage' -Message 'Remove-InboxApps.ps1 must remove provisioned packages via dism.exe'
Assert-False ($inboxBody.Contains('Get-AppxProvisionedPackage')) 'Remove-InboxApps.ps1 must not call Get-AppxProvisionedPackage'
Assert-False ($inboxBody.Contains('Remove-AppxProvisionedPackage')) 'Remove-InboxApps.ps1 must not call Remove-AppxProvisionedPackage'
Assert-False ($inboxBody.Contains('Generic.List')) 'Remove-InboxApps.ps1 must avoid Generic.List'

# --- Install-SurfaceDrivers.ps1 contract + SurfaceDriverCatalog parity ---
$driverScriptPath = Join-Path $liveDir 'Install-SurfaceDrivers.ps1'
$driverScript = Get-Content -LiteralPath $driverScriptPath -Raw -Encoding utf8
Assert-Contains -Text $driverScript -Needle 'msiexec.exe' -Message 'Install-SurfaceDrivers.ps1 must run msiexec.exe'
Assert-Contains -Text $driverScript -Needle '1638' -Message 'Install-SurfaceDrivers.ps1 must treat exit 1638 as already installed'
Assert-Contains -Text $driverScript -Needle '1641' -Message 'Install-SurfaceDrivers.ps1 must treat exit 1641 as reboot-required success'
Assert-Contains -Text $driverScript -Needle '3010' -Message 'Install-SurfaceDrivers.ps1 must treat exit 3010 as reboot-required success'
Assert-Contains -Text $driverScript -Needle 'Get-AuthenticodeSignature' -Message 'Install-SurfaceDrivers.ps1 must verify Authenticode signature'

$driverErrors = $null
$driverAst = [System.Management.Automation.Language.Parser]::ParseFile($driverScriptPath, [ref]$null, [ref]$driverErrors)
$catalogAssign = $driverAst.Find({
        param($node)
        $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
        $node.Left.Extent.Text -eq '$catalog'
    }, $true)
Assert-True ($null -ne $catalogAssign) 'Install-SurfaceDrivers.ps1 must define $catalog hashtable'
$liveCatalog = $catalogAssign.Right.Expression.SafeGetValue()

$catalogCs = Read-RepoText -RelativePath 'src\WinMint.Orchestrator\Packages\SurfaceDriverCatalog.cs' -RepoRoot $repo
$csDevices = @{}
$deviceMatches = [regex]::Matches(
    $catalogCs,
    'new SurfaceDriverDevice\(\s*"(?<id>[^"]+)",\s*"(?<arch>[^"]+)",\s*"(?<centerId>[^"]+)",\s*"(?<url>[^"]+)",\s*@"(?<pattern>[^"]+)",\s*(?<minBuild>\d+)\s*\)',
    [System.Text.RegularExpressions.RegexOptions]::Singleline)
Assert-True ($deviceMatches.Count -ge 1) 'SurfaceDriverCatalog.cs must declare at least one SurfaceDriverDevice'
foreach ($m in $deviceMatches) {
    $csDevices[$m.Groups['id'].Value] = @{
        Architecture = $m.Groups['arch'].Value
        DetailsUrl   = $m.Groups['url'].Value
        FilePattern  = $m.Groups['pattern'].Value
        MinimumBuild = [int]$m.Groups['minBuild'].Value
    }
}

Assert-True ($liveCatalog.Count -eq $csDevices.Count) `
    "Install-SurfaceDrivers.ps1 catalog count ($($liveCatalog.Count)) must match SurfaceDriverCatalog.cs ($($csDevices.Count))"
foreach ($deviceId in $csDevices.Keys) {
    Assert-True ($liveCatalog.ContainsKey($deviceId)) "Install-SurfaceDrivers.ps1 missing catalog device '$deviceId'"
    $expected = $csDevices[$deviceId]
    $actual = $liveCatalog[$deviceId]
    Assert-True ([string]$actual.Architecture -ceq $expected.Architecture) "Device '$deviceId' Architecture drift"
    Assert-True ([string]$actual.DetailsUrl -ceq $expected.DetailsUrl) "Device '$deviceId' DetailsUrl drift"
    Assert-True ([string]$actual.FilePattern -ceq $expected.FilePattern) "Device '$deviceId' FilePattern drift"
    Assert-True ([int]$actual.MinimumBuild -eq $expected.MinimumBuild) "Device '$deviceId' MinimumBuild drift"
}

# --- Uninstall-OneDrive.ps1 contract + ProductPosture & Erase-OfflineOneDrive key parity ---
$oneDriveBody = Get-Content -LiteralPath (Join-Path $liveDir 'Uninstall-OneDrive.ps1') -Raw -Encoding utf8
foreach ($needle in @(
        'OneDriveSetup.exe'
        '/uninstall'
        'takeown.exe'
        'RunOnce'
        'Microsoft.OneDrive'
        'OneDriveTemp'
        'OneSyncSvc'
        'SyncRootManager'
        'Move-OneDriveChildren'
        'PreventNetworkTrafficPreUserSignIn'
        'DisableFileSyncNGSC'
        '%USERPROFILE%\Desktop'
        '-1978335212'
        '$root.Name -ne ''OneDriveTemp'''
        '^\.[0-9A-Fa-f]{8}-'
        '2>&1'
    )) {
    Assert-Contains -Text $oneDriveBody -Needle $needle -Message "Uninstall-OneDrive.ps1 missing '$needle'"
}
foreach ($banned in @('Generic.List', 'PSScriptRoot', 'left user folder', 'Remove-AppxPackage')) {
    Assert-False ($oneDriveBody.Contains($banned)) "Uninstall-OneDrive.ps1 must not contain '$banned'"
}

# Parity with ProductPosture.Policies.cs OneDriveDisable policy values.
$postureCs = Read-RepoText -RelativePath 'src\WinMint.Orchestrator\Planning\ProductPosture.Policies.cs' -RepoRoot $repo
$odBlockMatch = [regex]::Match($postureCs, 'OneDriveDisable\s*=\s*\[(?<body>.*?)\];', [System.Text.RegularExpressions.RegexOptions]::Singleline)
Assert-True $odBlockMatch.Success 'ProductPosture.cs missing OneDriveDisable block'
$odPolicyMatches = [regex]::Matches($odBlockMatch.Groups['body'].Value, 'Soft\(@?"(?<key>[^"]+)",\s*"(?<name>[^"]+)",\s*"(?<val>[^"]+)",\s*"onedrive"\)')
Assert-True ($odPolicyMatches.Count -ge 4) 'ProductPosture.cs OneDriveDisable must declare policy values'
foreach ($pm in $odPolicyMatches) {
    $policyName = $pm.Groups['name'].Value
    Assert-Contains -Text $oneDriveBody -Needle $policyName `
        -Message "Uninstall-OneDrive.ps1 missing ProductPosture OneDrive policy '$policyName'"
}

# Parity with ProductPosture.cs User Shell Folders entries.
$usfMatches = [regex]::Matches($postureCs, 'UserExpand\(usf,\s*"(?<name>[^"]+)",\s*@"(?<val>[^"]+)"\)')
Assert-True ($usfMatches.Count -ge 12) 'ProductPosture.cs must declare Known Folder User Shell Folders rows'
foreach ($um in $usfMatches) {
    $folderName = $um.Groups['name'].Value
    $folderVal = $um.Groups['val'].Value
    Assert-Contains -Text $oneDriveBody -Needle "Set-ProfileFolder '$folderName' '$folderVal'" `
        -Message "Uninstall-OneDrive.ps1 missing User Shell Folder parity row '$folderName' -> '$folderVal'"
}

# Parity with servicing/Erase-OfflineOneDrive.ps1 setup binaries & Run/RunOnce hives.
$offlineOd = Read-RepoText -RelativePath 'servicing\Erase-OfflineOneDrive.ps1' -RepoRoot $repo
foreach ($sharedNeedle in @(
        'System32\OneDriveSetup.exe'
        'SysWOW64\OneDriveSetup.exe'
        'CurrentVersion\Run'
        'CurrentVersion\RunOnce'
        'WOW6432Node\Microsoft\Windows\CurrentVersion\Run'
        'WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce'
        'Users\Default\NTUSER.DAT'
    )) {
    Assert-Contains -Text $oneDriveBody -Needle $sharedNeedle -Message "Uninstall-OneDrive.ps1 missing shared OneDrive target '$sharedNeedle'"
    Assert-Contains -Text $offlineOd -Needle $sharedNeedle -Message "Erase-OfflineOneDrive.ps1 missing shared OneDrive target '$sharedNeedle'"
}

Write-Output 'Test-LivePostureScripts ok'
exit 0
