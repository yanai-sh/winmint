# ADR-005 — Debloat is an explicit remove-list

The Profile names what to remove. Host presets and Wizard defaults can expand to remove-lists before writing the Profile. Servicing performs removal offline, with a narrow FirstLogon safety net for provisioned AppX. Product-owned posture remains separate from authored removals.

Reject keep-list inversion, serializing preset names, and per-user ContentDeliveryManager tweaks as the primary removal mechanism. Explicit removal preserves components the author did not select and lets offline assertions distinguish removal from suppressing recommendations.
