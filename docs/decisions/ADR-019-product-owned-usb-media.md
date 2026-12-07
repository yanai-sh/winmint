# ADR-019 — Product-owned USB install media

Publish USB media directly from serviced staged media. Use a FAT32 EFI boot partition and an NTFS payload partition so firmware can load WinPE and WinPE can access the full install image. Bind media content to a versioned receipt. The guarded writer requires explicit removable-disk identity, rechecks it before erasure, and verifies the written content.

Reject raw-writing the optical Output ISO and remastering it with ISO-mode flashers. The optical boot image can start without exposing the install payload, and remastering changes the boot path. Keep the Output ISO for Hyper-V/DVD validation. Use the content receipt to compare builds because partition GUIDs and filesystem metadata can differ even when the payload matches.

Use static validation, ARM64 UEFI Secure Boot under QEMU, and a non-destructive probe on the physical machine as separate checks. A controlled full install on the supported device provides the installation evidence. [Maintainer recipes](../maintainer.md#usb-media)
