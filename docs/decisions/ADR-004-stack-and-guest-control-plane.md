# ADR-004 — Guest control plane

Use one native AOT Provisioning Supervisor for Machine setup and FirstLogon. It owns the splash, Explorer handoff, reboot checkpoints, and guest orchestration. It releases the shell on failure and retains diagnostic evidence. After successful handoff it attempts to remove its own temporary runtime and autologon material.

Reject a separate splash process, a file mailbox as control plane, and a guest PowerShell product runtime. Inbox `powershell.exe` can wrap narrow package-tool tasks. Package jobs may delegate to the platform tools. The Supervisor owns their policy, results, and handoff.

Keep first-party runtime dependencies small. Contracts and Orchestrator have no direct package dependencies. Prefer BCL or inbox APIs for AOT components, with build-only interop generators where they help. Keep UI dependencies on host surfaces and test tooling in the build/test graph. Use project-local package references.
