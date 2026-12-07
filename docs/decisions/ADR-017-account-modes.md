# ADR-017 — Supply local account credentials before building

Build unattended media with a locally supplied username and password so Windows can sign in and hand off directly to the Provisioning Supervisor. Generated media is credential-bearing. [Handling guidance](../../SECURITY.md#artifacts-and-machine-changes)

Reject a portable build that improvises local account creation through interactive OOBE or console escapes. Those paths did not provide a reliable handoff under the tested Windows setup flows.
