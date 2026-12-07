# Privacy

WinMint has no telemetry service or crash-upload endpoint. Network access depends on the operation.

| Operation | Network activity |
| --- | --- |
| Live posture | The optional Surface driver step resolves and downloads a Microsoft MSI. |
| Offline build | Same-train quality updates and selected Surface drivers can use the Microsoft Catalog and download servers. Windows images come from the operator. |
| Bootstrap | GitHub supplies release metadata, toolkit archives, checksums, and PowerShell when needed. The optional Worker serves the bootstrap from GitHub. |
| FirstLogon | The guest can probe Microsoft connectivity and use WinGet, Scoop, GitHub, WSL, and package vendor servers for downloads. |
| Maintainer USB probe | The optional PiKVM probe sends a test image to the operator's PiKVM. |

Build artifacts, logs, and cached Windows media are stored locally. Guest evidence may remain under `%ProgramData%\WinMint\`. Review any evidence before sharing it.
