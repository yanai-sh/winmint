#requires -Version 7.6
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishScript = Join-Path $repo 'tools\release\Publish-WinMintRelease.ps1'
$inventoryScript = Join-Path $repo 'tools\release\Get-WinMintReleaseInventory.ps1'

function Get-ForeachStringList {
    param(
        [Parameter(Mandatory)] [System.Management.Automation.Language.Ast] $Ast,
        [Parameter(Mandatory)] [string] $VariableName
    )
    $loop = @($Ast.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.ForEachStatementAst] -and
                $node.Variable.VariablePath.UserPath -ceq $VariableName
            }, $true))
    if ($loop.Count -ne 1) {
        throw "Publish-WinMintRelease.ps1 must define exactly one foreach (`$$VariableName); found $($loop.Count)"
    }
    $items = [System.Collections.Generic.List[string]]::new()
    foreach ($lit in $loop[0].Condition.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.StringConstantExpressionAst]
            }, $true)) {
        $items.Add($lit.Value)
    }
    if ($items.Count -eq 0) {
        throw "Publish-WinMintRelease.ps1 foreach (`$$VariableName) had no literal entries"
    }
    return @($items)
}

function Resolve-AstPathExpression {
    param(
        [Parameter(Mandatory)] [System.Management.Automation.Language.Ast] $Node,
        [Parameter(Mandatory)] [string] $ScriptDir,
        [Parameter(Mandatory)] [string] $StageRoot
    )
    if ($Node -is [System.Management.Automation.Language.ParenExpressionAst]) {
        $pipe = $Node.Pipeline
        if ($pipe -is [System.Management.Automation.Language.PipelineAst] -and $pipe.PipelineElements.Count -eq 1) {
            return Resolve-AstPathExpression -Node $pipe.PipelineElements[0] -ScriptDir $ScriptDir -StageRoot $StageRoot
        }
        return $null
    }
    if ($Node -is [System.Management.Automation.Language.CommandExpressionAst]) {
        return Resolve-AstPathExpression -Node $Node.Expression -ScriptDir $ScriptDir -StageRoot $StageRoot
    }
    if ($Node -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
        return $Node.Value
    }
    if ($Node -is [System.Management.Automation.Language.VariableExpressionAst]) {
        $name = $Node.VariablePath.UserPath
        if ($name -in @('PSScriptRoot', 'scriptRoot')) { return $ScriptDir }
        if ($name -in @('repoRoot', 'repo')) { return $StageRoot }
        return $null
    }
    if ($Node -is [System.Management.Automation.Language.CommandAst]) {
        $cmdName = $Node.GetCommandName()
        if ($cmdName -ieq 'Join-Path' -and $Node.CommandElements.Count -ge 3) {
            $parts = [System.Collections.Generic.List[string]]::new()
            for ($i = 1; $i -lt $Node.CommandElements.Count; $i++) {
                $el = $Node.CommandElements[$i]
                if ($el -is [System.Management.Automation.Language.CommandParameterAst]) { continue }
                $resolved = Resolve-AstPathExpression -Node $el -ScriptDir $ScriptDir -StageRoot $StageRoot
                if ($null -eq $resolved) { return $null }
                $parts.Add($resolved)
            }
            if ($parts.Count -lt 2) { return $null }
            $acc = $parts[0]
            for ($j = 1; $j -lt $parts.Count; $j++) {
                $acc = Join-Path $acc $parts[$j]
            }
            return $acc
        }
    }
    return $null
}

$pubTokens = $null
$pubErrors = $null
$pubAst = [System.Management.Automation.Language.Parser]::ParseFile($publishScript, [ref]$pubTokens, [ref]$pubErrors)
if ($pubErrors.Count -gt 0) {
    throw "Publish-WinMintRelease.ps1 parse errors: $($pubErrors -join '; ')"
}

$toolRootScripts = Get-ForeachStringList -Ast $pubAst -VariableName 'toolRootScript'
$hostScripts = Get-ForeachStringList -Ast $pubAst -VariableName 'hostScript'

$stageRoot = Join-Path ([IO.Path]::GetTempPath()) ('winmint-closure-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
try {
    New-Item -ItemType Directory -Force -Path `
        (Join-Path $stageRoot 'bin\cli'), `
        (Join-Path $stageRoot 'bin\wizard'), `
        (Join-Path $stageRoot 'artifacts\provisioning'), `
        (Join-Path $stageRoot 'artifacts\winpe-apply'), `
        (Join-Path $stageRoot 'tools\apply'), `
        (Join-Path $stageRoot 'tools\host') | Out-Null

    Set-Content -LiteralPath (Join-Path $stageRoot 'bin\cli\WinMint.Cli.exe') -Value 'cli' -Encoding ascii
    Set-Content -LiteralPath (Join-Path $stageRoot 'bin\wizard\WinMint.Wizard.exe') -Value 'wiz' -Encoding ascii
    Set-Content -LiteralPath (Join-Path $stageRoot 'artifacts\provisioning\WinMint.Provisioning.exe') -Value 'prov' -Encoding ascii
    Set-Content -LiteralPath (Join-Path $stageRoot 'artifacts\winpe-apply\WinMintApply.exe') -Value 'winpe' -Encoding ascii

    Copy-Item -LiteralPath (Join-Path $repo 'Justfile') -Destination $stageRoot
    foreach ($dirName in @('config', 'servicing', 'payload', 'post-install', 'samples')) {
        Copy-Item -LiteralPath (Join-Path $repo $dirName) -Destination (Join-Path $stageRoot $dirName) -Recurse
    }
    Copy-Item -Path (Join-Path $repo 'tools\apply\*.ps1') -Destination (Join-Path $stageRoot 'tools\apply')
    foreach ($name in $toolRootScripts) {
        Copy-Item -LiteralPath (Join-Path $repo (Join-Path 'tools' $name)) `
            -Destination (Join-Path $stageRoot (Join-Path 'tools' $name))
    }
    foreach ($name in $hostScripts) {
        Copy-Item -LiteralPath (Join-Path $repo (Join-Path 'tools\host' $name)) `
            -Destination (Join-Path $stageRoot (Join-Path 'tools\host' $name))
    }

    # Inventory must accept every staged script and asset (keeps Publish and Inventory allowlists in sync).
    $inventory = & $inventoryScript -StageRoot $stageRoot -Tag 'v1.0.0' -Phase Unsigned
    if (@($inventory.files).Count -eq 0) {
        throw 'Release inventory returned no files for simulated stage'
    }

    $stageFull = [IO.Path]::GetFullPath($stageRoot).TrimEnd('\') + '\'
    $stagedScripts = @(Get-ChildItem -LiteralPath $stageRoot -Recurse -File -Filter '*.ps1' | Sort-Object FullName)
    if ($stagedScripts.Count -eq 0) {
        throw 'Simulated release stage contained no .ps1 scripts'
    }

    $checkedDotSources = 0
    foreach ($scriptFile in $stagedScripts) {
        $tokens = $null
        $parseErrors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptFile.FullName, [ref]$tokens, [ref]$parseErrors)
        if ($parseErrors.Count -gt 0) {
            throw "Parse error in staged script $($scriptFile.FullName): $($parseErrors -join '; ')"
        }

        $dotCommands = @($ast.FindAll({
                    param($node)
                    $node -is [System.Management.Automation.Language.CommandAst] -and
                    $node.InvocationOperator -eq [System.Management.Automation.Language.TokenKind]::Dot
                }, $true))
        foreach ($cmd in $dotCommands) {
            $relScript = $scriptFile.FullName.Substring($stageFull.Length)
            $targetNode = $cmd.CommandElements[0]
            $resolved = Resolve-AstPathExpression -Node $targetNode -ScriptDir $scriptFile.DirectoryName -StageRoot $stageRoot
            if ([string]::IsNullOrWhiteSpace($resolved)) {
                throw "Unresolvable dot-source in staged script ${relScript}: $($cmd.Extent.Text)"
            }
            if (-not [IO.Path]::IsPathRooted($resolved)) {
                $resolved = Join-Path $scriptFile.DirectoryName $resolved
            }
            $targetFull = [IO.Path]::GetFullPath($resolved)
            if (-not $targetFull.StartsWith($stageFull, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Dot-source escapes release stage root in ${relScript}: $($cmd.Extent.Text) -> $targetFull"
            }
            if (-not (Test-Path -LiteralPath $targetFull -PathType Leaf)) {
                $missingRel = $targetFull.Substring($stageFull.Length)
                throw "Missing dot-sourced script in release stage: $relScript dot-sources $missingRel ($($cmd.Extent.Text))"
            }
            $checkedDotSources++
        }
    }

    if ($checkedDotSources -lt 20) {
        throw "Expected to verify >=20 dot-source edges across staged release scripts; got $checkedDotSources"
    }
}
finally {
    Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output "Test-ReleaseClosure ok ($checkedDotSources dot-source edges verified across $($stagedScripts.Count) staged scripts)"
