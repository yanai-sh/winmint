# WinMint agent guide

WinMint is a maintainer-only Windows ARM64 worktree. Use Live posture on stock Windows. Keep the Output ISO in Hyper-V/DVD validation. USB install development requires a controlled maintainer run and separate install evidence. [Operator workflow](README.md) · [Maintainer recipes](docs/maintainer.md)

CLI and Wizard collect intent through HostCompile. Run offline ImageServicing through elevated `pwsh -File`. The guest Provisioning Supervisor owns Machine setup and FirstLogon. Keep guest PowerShell delegation limited to inbox package-tool wrappers. Use an operator-supplied official Microsoft Source ISO. Keep Windows media and credentials out of Git and release artifacts.

| When | Start here |
| --- | --- |
| Live maintenance | [post-install](post-install/) |
| Profile, plan, host review, or Apply | [Orchestrator](src/WinMint.Orchestrator/) · [Contracts](src/WinMint.Contracts/) · [servicing](servicing/) |
| FirstLogon | [Provisioning](src/WinMint.Provisioning/) |
| WinPE or USB | [WinPE launcher](payload/winpe/LaunchApply.cmd) · [WinPeApply](src/WinMint.WinPeApply/) · [maintainer recipes](docs/maintainer.md#usb-media) |
| Host watch dashboard | [Watch](src/WinMint.Watch/) · [Watch-Host](tools/host/Watch-Host.ps1) |
| Package choices | [catalog](config/packages.json) · [proof](config/packages.proof.json) |
| C# project or dependency changes | [.NET conventions](.agents/skills/dotnet-best-practices/SKILL.md) |
| Verify Microsoft platform behavior | [Microsoft docs lookup](.agents/skills/microsoft-docs/SKILL.md) |
| Terminology or decision rationale | [CONTEXT.md](CONTEXT.md) · [ADRs](docs/decisions/) |
| Issues, labels, or Wayfinder | [Issue tracker](docs/agents/issue-tracker.md) |
| Manual stock Windows x64 DMA test | [dma_x64 subagent and operator guide](docs/agents/dma-x64.md) |

Use code, config, and tests for current behavior. Use ADRs for the choice and its rationale. Domain skills that look for `GLOSSARY.md` or `docs/adr/` should use `CONTEXT.md` and `docs/decisions/` here.

Run `just check` before handing back a change. Start scoped issue implementation with `ready-for-agent`. Open a PR or commit when asked.
