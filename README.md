<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/readme/dark.svg">
    <img src="assets/brand/readme/light.svg" alt="WinMint" width="720">
  </picture>
</div>

WinMint is a maintainer-only Windows ARM64 worktree.

## Live posture

Install Windows from stock Microsoft media and run Windows Update. Then run [Live posture](post-install/Apply-LivePosture.ps1) in an elevated Windows PowerShell 5.1 or PowerShell 7 session.

```powershell
powershell -NoProfile -File .\post-install\Apply-LivePosture.ps1 -DryRun
powershell -NoProfile -File .\post-install\Apply-LivePosture.ps1
```

Use `-Drivers` to include the Surface Laptop 7 ARM64 driver MSI. Sign out after applying the changes. Set up the user environment with [dotfiles](https://github.com/yanai-sh/dotfiles), then install WSL.

## Build and install development

Image builds use an official Microsoft Source ISO supplied by the operator. Keep the Output ISO in Hyper-V/DVD validation. The current Output ISO is unsafe as physical install media.

Product-owned USB media is a separate maintainer development path. It needs a controlled Secure Boot installation with evidence before broader use. [Maintainer recipes](docs/maintainer.md) · [USB media decision](docs/decisions/ADR-019-product-owned-usb-media.md)

[Agent guide](AGENTS.md) · [Security](SECURITY.md) · [Privacy](PRIVACY.md) · [License](LICENSE)
