# WinMint terms

| Term | Meaning |
| --- | --- |
| Live posture | Maintenance scripts for an already installed Windows PC. |
| Source ISO | Official Microsoft Windows install media supplied by the operator. |
| Output ISO | Optical build artifact used for Hyper-V/DVD validation. |
| Prepared media | Cached extraction of the Source ISO. Each Apply services a staged copy. |
| USB media | Receipt-bound boot and payload trees published by ImageServicing and written by the guarded USB writer. |
| Host Apply | Offline build and assertion of its evidence on the build host. |
| Smoke | Hyper-V run that validates the Output ISO and FirstLogon. |
| Gate B | Host acceptance of a Release image with strict package settings and verified package intent. |
| Primary | Controlled Secure Boot installation on the primary Surface Laptop 7, with guest evidence tied to the exact USB build. |
| Install file | Deliberate maintainer permission for WinPE to modify the target Windows installation. Boot probes take precedence. |
| Machine setup | Supervisor mode invoked by SetupComplete before the user's session. |
| FirstLogon | Supervisor tenure as Winlogon Shell, ending with handoff to Explorer. |
| DMA | EU Digital Markets Act. The setup-region latch and the user's visible region are separate settings. |
| Debloat | Removals the Profile explicitly requests. |
| Posture | Product-owned settings applied by default. |
| Lane | Host image-quality override used by CLI and acceptance tools. |
| Station outcome | Wizard seed for software and debloat choices. |
| Evidence | Facts recorded for assertions about a run. |
| Digest | Hash of an artifact. |
| Catalog proof | Record of how package architecture support was checked. |

See the [decision records](docs/decisions/) for rationale and the [maintainer guide](docs/maintainer.md) for commands.
