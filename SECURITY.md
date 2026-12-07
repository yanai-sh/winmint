# Security policy

Report an unfixed vulnerability privately to **yanai@yanai.sh**. Include the affected commit or release and reproduction details. Redact credentials from reproduction steps and evidence.

## Artifacts and machine changes

WinMint is maintainer-only. [Live posture](README.md#live-posture) changes an already installed Windows PC. Offline servicing reads the official Source ISO and modifies a staged copy. Keep the Output ISO in the Hyper-V/DVD lab. The guarded USB writer can erase the removable disk selected on the host. On the target PC, an authorized WinPE install can replace the Windows partition and modify boot files.

Builds carry the local-account credentials required for unattended setup. Protect the Profile, password file, build workspace, and generated ISO and USB artifacts as sensitive. The guest Supervisor restores the normal shell and attempts to remove its temporary runtime after successful FirstLogon. Diagnostic evidence may remain.

## Releases

GitHub release archives are unsigned. The download path checks the archive against its companion SHA-256 file. This check detects a mismatch between those files. Trust in the publisher comes from how the release and checksum were obtained. Windows Secure Boot validates boot components separately.

If a release or workflow is compromised, suspend publishing, withdraw affected downloads, publish a security advisory when operators need to act, and review or rotate the affected GitHub credentials before resuming.
