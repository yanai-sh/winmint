# ADR-018 — Stock Windows until USB install is proven

Develop on a stock Microsoft Windows installation. Run Windows Update and Live posture, then apply the user's dotfiles and install WSL. WinMint owns host OS maintenance in this workflow. Dotfiles owns the user's shell, tools, and setup. Leave WSL configuration to the user environment.

Reject growing Live posture into a second FirstLogon or copying its scripts into dotfiles. Dotfiles automation can consume the scripts from a pinned WinMint ref. Keep the offline compiler for Hyper-V/DVD validation and develop physical install media separately. [ADR-019](ADR-019-product-owned-usb-media.md)

Broader use requires an evidenced Secure Boot USB install on the supported machine and a maintainer readiness decision.
