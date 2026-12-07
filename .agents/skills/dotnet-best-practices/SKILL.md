---
name: dotnet-best-practices
description: Edit WinMint C# code or change its project boundaries, dependencies, or build settings.
---

# WinMint .NET

Find the owning project in [AGENTS.md](../../../AGENTS.md). Read [Directory.Build.props](../../../Directory.Build.props), [global.json](../../../global.json), and the relevant project file for enforced settings.

- Keep orchestration in Orchestrator, wire contracts in Contracts, and platform-specific UI in the front ends. Keep the solution flat until a new project has an independent responsibility.
- Check the AOT and dependency boundaries before adding a package. [ADR-004](../../../docs/decisions/ADR-004-stack-and-guest-control-plane.md)
- Use source-generated JSON for AOT wire contracts. Follow the target project's existing CsWin32 or `LibraryImport` path for native APIs.
- Follow the caller's result or status model for expected validation failures. Keep cancellation on I/O and process waits. Preserve the UI context where Avalonia requires it.
- Verify changes with the matching .NET tests and the root check gate.
