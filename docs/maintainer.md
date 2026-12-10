# Maintainer recipes

Use `just`, PowerShell 7.6+, and the [.NET SDK pinned for this checkout](../global.json). Run `just check` for the local gate. `just --list` and the [Justfile](../Justfile) list recipe arguments. The official Source ISO path for the SL7 is in the [host fixture](../tests/fixtures/maintainer-host.json). Keep credentials in local files and Windows images outside Git.

## Native AOT publishing

`just publish-provisioning` and [Publish-WinMintRelease.ps1](../tools/release/Publish-WinMintRelease.ps1) publish `WinMint.WinPeApply` and `WinMint.Provisioning` through [Invoke-WinMintAotPublish.ps1](../tools/host/Invoke-WinMintAotPublish.ps1). On ARM64 hosts where an older Visual Studio toolchain (for example VS2022 `14.44`) provides the ARM64 libraries and a newer MSVC linker (for example VS18 `14.51+`) is installed side-by-side, the helper initializes `vcvarsall.bat arm64`, prepends the newer `link.exe` directory onto `PATH`, and passes `-p:IlcUseEnvironmentalTools=true` to avoid MSVC `LNK1322` without disabling Cortex-A53 linker hazard checks. After publishing `win-arm64` outputs, it verifies each `.exe` has PE machine `0xAA64`.

## Smoke and Host Apply

- Use `just smoke-maintainer-monitor` for Hyper-V. It requires Hyper-V, an elevated runner, and the credential file referenced by the [SL7 profile](../samples/sl7.profile.json). Use positional arguments for overrides. `just watch-smoke` attaches to an existing run.
- Use `just host-apply` for offline Apply evidence and `just primary-gate` plus `just primary-gate-assert` for Gate B. These recipes exercise the build host. The Output ISO is for Hyper-V/DVD validation.
- Let one operator own an Apply or Smoke run and its workspace. Collect evidence before cleaning up. Smoke writes an assertion summary and a run manifest under `smoke-evidence/`.
- The SL7 wall clock can jump. Prefer Smoke's monotonic elapsed timers over file timestamps. The stall budget can restart when the harness sees progress.
- Use `just maintainer-check` for the ISO and Catalog advisory, `just quality-check` for Catalog alone, or `just packages-check` to reconcile the live package catalog. The [health workflow](../.github/workflows/health.yml) runs both the `quality` (Catalog) and `packages` (live package catalog reconciliation) jobs in CI.

## USB media

Use an Apply that includes USB media. The CLI flag is `--include-usb-media`. Use the [Justfile](../Justfile) for exact arguments and the [USB media ADR](decisions/ADR-019-product-owned-usb-media.md) for the design.

1. Validate the published receipt and media with `usb-static-verify`, then use `usb-partition-prove` and `usb-test-image` for the probe image.
2. Boot the same layout with `usb-qemu-probe` under ARM64 AAVMF and Microsoft Secure Boot keys. Use `usb-pikvm-probe` for a non-destructive firmware probe on the SL7. Power and boot selection are manual.
3. A controlled install requires separate maintainer authorization. The physical writer uses `usb-write-preflight` and `usb-write` for the same verified removable disk. The USB writer erases that stick. WinPE's install file authorizes a separate destructive change to the target Windows installation.
4. Record Gate B and the full install result for the tested commit. Include the USB receipt, Secure Boot result, and observed FirstLogon evidence before claiming Primary. [Original tracker](https://github.com/yanai-sh/winmint/issues/96)
