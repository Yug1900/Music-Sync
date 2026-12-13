# Windows desktop design

[Current Windows guide](../../native/README.md) · [Review](#review) · [Schedule](#schedule) · [Engineering notes](#engineering-notes)

These static designs use sample data from the original WPF proposal. The installed app may look different.

## Overview

![Playlist scan with elapsed time, progress and recent syncs](overview.png)

- Show the current stage, elapsed time and next run in one place.
- Separate the library scan count from the playlist total.
- Offer **Verify now** during the import countdown.

## Review

![Open Water and Open Water Deluxe compared side by side](review.png)

The title matches, but the album differs. Show the difference in text and color. Let the user confirm the recording or skip it while other songs continue.

## Schedule

![Light theme showing a 12-hour schedule and the next run at 9 PM](schedule.png)

Show the next local run, interval and start time. Keep **Pause schedule** separate from **Start in the tray at sign-in**.

## Engineering notes

<details>
<summary>Screen and accessibility checklist</summary>

- **Setup** checks credentials, playlist, source paths, both Apple folders, copy settings and audio tools before the first import.
- **Review** separates uncertain matches, pending imports, failures and exclusions. Recheck chosen matches before saving. Never retry an uncertain submission automatically.
- **History** shows per-track results, retained files and diagnostics. Duplicate checks are offline and report-only.
- **Settings** covers [configuration fields](../../Music-Sync.Config.example.json), masked credentials, external edits and unsaved changes.
- **Layout** stacks comparisons on small screens and virtualizes long lists. Test keyboard focus, screen readers, both themes, high contrast, reduced motion, 100–200% scaling and long Unicode names.

</details>

<details>
<summary>Apple Music behavior to preserve</summary>

Compare the [original engine](../../src/MusicSync.psm1) and [fixtures](../../tests/Run-Tests.ps1) by track, journal entry and retained file.

| Step | Required behavior |
| --- | --- |
| Establish a baseline | Capture one playlist snapshot, deduplicate by Navidrome ID and watch for changes **before** scanning. Exclude the automatic import tree. An incomplete scan blocks decisions based on absence. Recheck historical pending submissions even after playlist removal. |
| Match existing songs | Preserve NFC, whitespace, case, ordered artist separators, title, album, duration tolerance (default 2 s), disc/track and numeric filename checks. Missing identity, conflicts and multiple plausible matches need review. Test Apple-renamed files. |
| Prepare | Preserve the guided first-import preview and explicit `IMPORT` confirmation. Unattended work requires both the copy setting and previously proven managed-copy behavior before importing. Check paths, free space and source integrity. Overlap one verified copy worker with bounded converters. Finish preparation before any handoff. |
| Convert | Preserve FFmpeg arguments for 16/24-bit mono/stereo FLAC to 16-bit 44.1 kHz ALAC, including triangular dither for 24-bit input. Verify full decode, duration, profile, channels, tags, artwork and freeform metadata. Reuse only validated artifacts. |
| Submit | Detect or launch the configured Apple Music process and allow up to 20 seconds for it to appear. Stage on the destination volume outside managed media, verify SHA-256, persist `SubmissionInProgress`, move without overwrite into Automatically Add, then persist `Submitted`. Keep relative names, disc folders and numbered collision suffixes. A failed launch leaves outputs unsubmitted. |
| Verify | Wait once per submitted batch (default 240 s). Reprobe changes against the baseline, including moves and removed directories. On overflow or incomplete verification, retain files and require a fresh scan. Confirm one unique managed match, or for a handoff without a unique metadata match, one exact submitted ALAC hash. Multiple identical copies need review. Disappearance from the watched folder proves nothing. |
| Recover | A delayed or uncertain handoff is never automatically repeated. For intact unconsumed submissions, offer named manual copies, **Open folder**, **Check again** and **Leave pending**. Require explicit `RESTORE` for eligible missing unresolved submissions with retained validated output. A previously confirmed destination missing from a complete scan follows the existing separate restoration rules. Preserve interrupted legacy renames and exclusions. |
| Clean up | Persist confirmation before deleting owned workspace files. Remove a watched-folder leftover only with proven copy behavior, safe path and matching hash. Preserve unresolved or changed evidence indefinitely. Never remove managed songs or source files. |

</details>

<details>
<summary>Original WPF migration plan</summary>

The proposal used `codex/python-desktop` at `5046d0f` as its baseline. See the current [build instructions](../../native/README.md#build-and-test).

| Milestone | Acceptance check |
| --- | --- |
| Preview | Compare both engines on identical snapshots. Leave audio, import folders and state unchanged. |
| Recovery | Round-trip old journals. Test locks, corrupt state, bad metadata, low space and interrupted conversions. |
| Import | Simulate crashes, collisions, delayed pickup and watcher overflow. Repeated runs must avoid duplicate submissions. |
| Windows | Test tray relaunch, task overlap, pause, missed runs, inaccessible shares and locked sessions. |
| Release | Test on a clean machine without Python or PowerShell. Compare a real preview before switching. |

Keep test data and task names isolated. Follow the [migration checklist](../../native/README.md#switch-installations) and verify only one schedule is active. Roll back launch targets while retaining the latest compatible journal.

</details>
