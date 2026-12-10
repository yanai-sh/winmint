#requires -Version 7.6
Set-StrictMode -Version Latest

# Shared offline registry hive load/unload + retry-with-reg.exe-fallback helpers
# for elevated servicing kernels. Zero dependencies on tools/host/**.

function Test-WinMintTransientRegDenied {
    param([string] $Message)
    return $Message -match 'Access is denied|unauthorized|UnauthorizedAccess|denied'
}

function Invoke-WinMintOfflineHiveLoad {
    param(
        [Parameter(Mandatory)] [string] $HiveKey,
        [Parameter(Mandatory)] [string] $HivePath,
        [string] $Label = '',
        [switch] $PreUnload
    )
    if (-not (Test-Path -LiteralPath $HivePath -PathType Leaf)) {
        throw "hive missing: $HivePath"
    }
    if ($PreUnload) {
        # Killed prior Apply can leave this load key mounted; unload before reload.
        & reg.exe unload $HiveKey 2>$null | Out-Null
    }
    Write-Output "REG LOAD $HiveKey"
    & reg.exe load $HiveKey $HivePath
    if ($LASTEXITCODE -ne 0) {
        $tag = if ([string]::IsNullOrWhiteSpace($Label)) { $HiveKey } else { $Label }
        throw "reg load failed ($tag): $LASTEXITCODE"
    }
}

function Invoke-WinMintOfflineHiveUnload {
    param(
        [Parameter(Mandatory)] [string] $HiveKey,
        [string] $Label = ''
    )
    [gc]::Collect()
    [gc]::WaitForPendingFinalizers()
    Start-Sleep -Milliseconds 500
    & reg.exe unload $HiveKey
    if ($LASTEXITCODE -ne 0) {
        $tag = if ([string]::IsNullOrWhiteSpace($Label)) { $HiveKey } else { $Label }
        throw "reg unload failed ($tag): $LASTEXITCODE"
    }
}

function Invoke-WinMintOfflineHiveValueWrite {
    param(
        [Parameter(Mandatory)] [string] $HiveMountName,
        [Parameter(Mandatory)] [string] $SubKey,
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $Type,
        [Parameter(Mandatory)] [string] $Data
    )
    $root = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($HiveMountName, $true)
    if ($null -eq $root) { throw "cannot open HKLM\$HiveMountName writable" }
    try {
        $key = $root.CreateSubKey($SubKey, $true)
        if ($null -eq $key) { throw "CreateSubKey returned null: $SubKey" }
        try {
            $kind = switch ($Type.ToUpperInvariant()) {
                'REG_DWORD' { [Microsoft.Win32.RegistryValueKind]::DWord }
                'REG_SZ' { [Microsoft.Win32.RegistryValueKind]::String }
                'REG_EXPAND_SZ' { [Microsoft.Win32.RegistryValueKind]::ExpandString }
                'REG_QWORD' { [Microsoft.Win32.RegistryValueKind]::QWord }
                default { throw "unsupported reg type '$Type'" }
            }
            $isString = ($kind -eq [Microsoft.Win32.RegistryValueKind]::String -or
                $kind -eq [Microsoft.Win32.RegistryValueKind]::ExpandString)
            $value = if ($isString) {
                [string]$Data
            }
            elseif ($kind -eq [Microsoft.Win32.RegistryValueKind]::QWord) {
                [int64]$Data
            }
            else {
                [int]$Data
            }
            $key.SetValue($Name, $value, $kind)
            if ($isString) {
                $got = $key.GetValue(
                    $Name,
                    $null,
                    [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                if ([string]$got -ne [string]$Data) {
                    throw "readback mismatch got=$got want=$Data"
                }
            }
            elseif ($kind -eq [Microsoft.Win32.RegistryValueKind]::QWord) {
                $got = $key.GetValue($Name)
                if ([int64]$got -ne [int64]$Data) {
                    throw "readback mismatch got=$got want=$Data"
                }
            }
            else {
                $got = $key.GetValue($Name)
                if ([int]$got -ne [int]$Data) {
                    throw "readback mismatch got=$got want=$Data"
                }
            }
        }
        finally {
            $key.Dispose()
        }
    }
    finally {
        $root.Dispose()
    }
}

function Invoke-WinMintOfflineRegExeAdd {
    param(
        [Parameter(Mandatory)] [string] $HiveKey,
        [Parameter(Mandatory)] [string] $SubKey,
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $Type,
        [Parameter(Mandatory)] [string] $Data
    )
    $regType = switch ($Type.ToUpperInvariant()) {
        'REG_DWORD' { 'REG_DWORD' }
        'REG_SZ' { 'REG_SZ' }
        'REG_EXPAND_SZ' { 'REG_EXPAND_SZ' }
        'REG_QWORD' { 'REG_QWORD' }
        default { throw "unsupported reg type '$Type'" }
    }
    $path = "$HiveKey\$SubKey"
    & reg.exe add $path /v $Name /t $regType /d $Data /f | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "reg.exe add exit $LASTEXITCODE for $path\$Name"
    }
}

function Invoke-WinMintOfflineRegAdd {
    param(
        [Parameter(Mandatory)] [string] $HiveKey,
        [Parameter(Mandatory)] [string] $SubKey,
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $Type,
        [Parameter(Mandatory)] [string] $Data,
        [string] $Context = '',
        [int] $MaxAttempts = 8
    )
    $mountName = $HiveKey -replace '^HKLM\\', ''
    for ($i = 1; $i -le $MaxAttempts; $i++) {
        try {
            Invoke-WinMintOfflineHiveValueWrite -HiveMountName $mountName -SubKey $SubKey -Name $Name -Type $Type -Data $Data
            Write-Output 'The operation completed successfully.'
            return
        }
        catch {
            $msg = $_.Exception.Message
            Write-Output "reg write retry $i/$MaxAttempts $($Context): $msg"
            if ($i -eq $MaxAttempts -and (Test-WinMintTransientRegDenied $msg)) {
                Write-Output "reg.exe fallback $($Context)"
                Invoke-WinMintOfflineRegExeAdd -HiveKey $HiveKey -SubKey $SubKey -Name $Name -Type $Type -Data $Data
                Write-Output 'The operation completed successfully (reg.exe).'
                return
            }
            if (-not (Test-WinMintTransientRegDenied $msg) -or $i -eq $MaxAttempts) {
                throw "reg add failed: $Context — $msg"
            }
            [gc]::Collect()
            [gc]::WaitForPendingFinalizers()
            Start-Sleep -Milliseconds (300 * $i)
        }
    }
}
