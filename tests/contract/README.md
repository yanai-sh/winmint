# Contract tests

Use these PowerShell tests for platform boundaries that can be exercised with fixtures or injected OS commands, including DISM, WinPE, media layout, and release tooling. In-process .NET tests live in [WinMint.Tests](../WinMint.Tests/).

The [check gate](../../tools/host/Invoke-CheckGate.ps1) discovers `Test-*.ps1` in this directory. Hardware and Hyper-V acceptance use the [maintainer recipes](../../docs/maintainer.md).
