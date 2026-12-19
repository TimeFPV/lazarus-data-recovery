# Lazarus Data Recovery

<p align="center">
  <img src="LazarusLogo.png" alt="Lazarus disk and pulse logo" width="132">
</p>

<h3 align="center">Not everything lost is gone.</h3>

Lazarus is a portable Windows data-recovery and disk-cloning utility. It is
free for personal, noncommercial use, with no subscription, recovery fee,
advertising, account requirement, or Internet connection.

**Current version: 0.5 (development preview).** The source is publicly
available under the [Lazarus Personal Use License](LICENSE.txt). It is not
an OSI-approved open-source license; commercial use and redistribution are
restricted.

## Download

Visit **Releases** in this repository, download the Windows x64 ZIP, extract
it to a healthy disk, and run `Lazarus.exe`. Approve the administrator prompt
needed for raw storage access. The executable is unsigned.

## Features

| Module | Function |
| --- | --- |
| Lazarus Explorer | Browse recognizable folders, files, breadcrumbs, and search results on a disk or image. |
| Lazarus Resurrection | Recover eligible files and whole folder trees to a separate healthy disk. |
| Lazarus DeepScan | Read the opened source's addressable blocks; show unreadable or slow regions and coverage. |
| Lazarus Pulse | File-readability audits, limited format checks, filesystem flags, available failure prediction. |
| Lazarus Clone | Copy an entire physical disk to a second disk, or create a resumable raw image with a missing-data map. |

Supports NTFS, exFAT, FAT32, FAT16 and FAT12 when sufficiently intact metadata
survives. Works with Windows-exposed physical HDDs, SATA/NVMe SSDs, USB
storage and memory cards. Recovery reads raw sectors rather than relying on a
successful filesystem mount. The source handle is read-only.

## Important safety information

- **Disk-to-disk clone overwrites the selected destination.** Confirm source
  and destination by disk number, serial, exact byte size and model. Use
  spare test drives first. The source and target must be offline and not
  the running system disk. The destination must have sufficient exact
  capacity and the same logical sector size.
- Recover important files before extended scans. Stop if the device clicks,
  repeatedly disconnects or stalls. For irreplaceable data, consider
  professional recovery or a mature failing-media imager.
- Direct clone stops on source/destination errors or verification failures.
  A failed or canceled target is incomplete: do not boot or use it.
  Direct clones preserve disk identifiers. Disconnect the original before
  attempting to boot the clone.
- Cloning a Windows installation requires that it is not the currently
  running OS, and that all necessary boot partitions are on the source.
  Bootability is not guaranteed.
- A successful read is **not proof of intact file contents**. Direct clone
  has not been independently validated against physical disks or actual
  Windows boot in the development test environment.
- Never format or repair the original before recovering data. The app does
  not intentionally modify its source; other Windows software may still write.
- No guarantee of data recovery, disk health, or bootability. Use at your
  own risk. Read [USER-GUIDE.txt](USER-GUIDE.txt) before working on real media.

## Build and test

Requirements: Windows 10/11 x64, .NET Framework 4.8/4.8.1, Windows PowerShell
or PowerShell 7. The built-in .NET Framework x64 C# compiler is used; no
external NuGet packages or network downloads are needed.

From a local checkout:

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1
```

The script builds the executable and synthetic regression tests, generates
the sample disk images and writes `TEST-RESULTS.txt`. All 128 engine and 19
desktop smoke checks passed in the development environment for v0.5.
The disk-to-disk tests write only to in-memory simulated targets; they
never open a physical disk for writing.

## Limitations

Recovery currently handles ordinary, active, recognizable files and
filesystem metadata. Deleted-file carving, ReFS, ext4, HFS+, APFS,
BitLocker/EFS recovery, NTFS compressed files, extension attribute lists,
alternate streams, RAID reconstruction, and live system snapshots are not
supported. For direct cloning, larger targets support conventional MBR
and validated GPT; partitions do not expand automatically. A mapped image
requires its corresponding map. See the user guide for more detail.

## Feedback and security

Please report reproducible problems using the repository's Issues tab.
Include version, Windows version, general drive type, and a sanitized
description. Do not upload private recovery files, disk images, serial
numbers, credentials, or diagnostic paths that reveal personal information.

Lazarus Data Recovery is an independent project and is not affiliated with
the Lazarus Pascal IDE. The name and artwork have not received a formal
trademark clearance review.

## License

Free for personal, noncommercial use. See [LICENSE.txt](LICENSE.txt).
Commercial use, paid recovery services, and commercial redistribution are
not permitted without separate written authorization.
