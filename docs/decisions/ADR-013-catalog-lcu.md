# ADR-013 — Apply same-train Catalog quality updates offline

When a supported Source ISO is behind its same-train security release, update the staged install image from Microsoft Update Catalog. Apply the combined update and its required checkpoints through DISM. Keep the extracted source unchanged.

Reject preview updates, feature upgrades, pinned KBs as policy, and treating the first Catalog download as package identity. Resolve supported families and package identities in the servicing code. Keep the deterministic check gate independent of the live Catalog.
