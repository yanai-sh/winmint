# ADR-010 — Prove package architecture in the catalog

Prove architecture when curating the package catalog. Require the planner to reject unknown or unsupported package selections. Keep the Wizard's package choices bound to the same catalog.

Reject live Wizard search and release-time guesses based on package names or URLs. Checking proof at catalog time keeps planning deterministic and catches unsupported ARM64 packages before FirstLogon.
