# ADR-001 — Source ISO is user-supplied

Require the operator to provide official Microsoft Windows install media. CI uses fixtures and must never download a Windows image.

Reject bundled golden images, automatic ISO or UUP acquisition, and treating Catalog updates as source media. Operator-supplied media keeps Windows distribution outside WinMint. Same-train quality updates remain a separate servicing operation. [ADR-013](ADR-013-catalog-lcu.md)
