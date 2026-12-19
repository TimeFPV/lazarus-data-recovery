# Changelog

## v0.5 — First public preview
- Whole-device disk-to-disk cloning with offline source and destination requirements, independent identity and geometry checks, typed overwrite confirmation, and optional read-back verification.
- Larger GPT destinations relocate and validate the backup layout; MBR partitions retain their original size.
- Direct clone stops on source read errors or target failure without silently filling missing data.
- Separate disk-to-disk and image-file modes.
- Existing source-read-only file recovery, folder browser, disk audits, and resumable raw image creation.

## v0.4
- Lazarus branding, Explorer, DeepScan, Pulse and Resurrection.
- Resumable image creation with explicit unavailable ranges and map-aware reads.

## v0.3
- Explorer-style folder browsing and whole-folder recovery.
- File audit and full source surface reads.
