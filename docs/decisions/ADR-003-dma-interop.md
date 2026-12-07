# ADR-003 — Preserve the setup-region latch

Use Ireland for the DMA setup-region latch when selected. Keep that sticky region separate from the user's visible region, which FirstLogon restores and verifies. Generate OOBE answers independently.

Reject relying on the user-visible Geo setting or the presence of an OOBE answer to prove the latch. SetupComplete can encounter an access denial while Windows owns the setting. Allow the Shell phase to repair it and base the final verdict on the verified snapshot before jobs proceed.
