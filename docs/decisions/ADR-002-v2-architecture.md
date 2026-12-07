# ADR-002 — Host compilation and offline servicing

Keep intent in the unelevated host. CLI and Wizard enter through HostCompile, which uses BuildPlan to produce a servicing plan. Elevate the PowerShell servicing entry point to execute that plan against staged media. Keep an immutable extracted source for reuse where available and export one install image.

Reject an elevated front end, duplicate planners, and editing the source media in place. This puts the privilege boundary at the operation that changes the offline image, and allows staging and export to fail without altering the operator's source. Guest ownership is covered by [ADR-004](ADR-004-stack-and-guest-control-plane.md).
