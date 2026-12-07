# ADR-020 — Deliberate permission for WinPE installation

Require a maintainer-supplied install file on the USB payload before selecting or modifying the target Windows installation. Keep boot probes ahead of installation. Keep target identification and any reinstall or recovery conditions independent of that permission.

Reject treating the only discovered internal disk or a reinstall request as authorization. Media preparation and boot-probe tooling must not supply the install file for the operator. The file authorizes destructive work and does not record an installation result.
