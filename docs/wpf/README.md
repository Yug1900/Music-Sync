# Music-Sync for Windows

Proposed C# and WPF rewrite, based on `codex/python-desktop` at `5046d0f`. Develop on `codex/wpf-desktop`. The previews below are static designs with sample data. The first runnable milestone will be a **read-only preview of a sync**.

Keep one job simple. Prepare one exact Navidrome playlist from the SMB originals, verify local Apple Music copies, then let the user finish in Apple Devices. Never delete music because a playlist changed, replace a verified recording because the source changed, edit Apple's database, or claim the iPod has synced.

## What using it should feel like

![Overview while scanning](overview.png)

Open directly on the playlist. When idle, show **Sync now**, **Preview**, last result and next run. During a run, the same area shows the current stage, count and elapsed time. Show the song and embedded artwork when available, with an illustrated fallback. Use a time estimate only for stages with enough measured progress. Keep scan totals separate from playlist totals. Show a countdown and **Verify now** during the batch wait.

- **First run** offers existing settings or a resumable setup. Test Navidrome, select the exact playlist, verify a real source path, locate FFmpeg and ffprobe, check both Apple folders and explain the copy setting. Show a preview before first import. A valid configuration bypasses setup on subsequent launches.
- **Review** groups uncertain matches, pending handoffs, failures and exclusions. Show competing files with paths, tags, numbering and duration. Highlight differences in text as well as color. Recheck a chosen match before saving. Skipping leaves the track pending while other eligible songs continue. Offer exclusion only for failed tracks without outstanding submissions, with individual and bulk restore.
- **Schedule** shows the next local run from Windows, interval in whole hours (1–744), start time, pause/resume and a separate sign-in toggle. Show paused, unavailable and unscheduled distinctly. Closing hides to the tray if available. Reopening raises the same window. Quit leaves an independent sync and scheduled task intact. Show progress or next run on hover, plus completion and attention notifications.
- **History** reads redacted run reports, with verified, failed, review, pending and excluded counts. Open a run for per-track issues, retained files, safe next actions and diagnostics. Keep the standalone report-only duplicate scan here, usable offline without Navidrome, FFmpeg or a sync journal. Never offer automatic duplicate deletion.
- **Settings and Help** cover every [configuration field](../../Music-Sync.Config.example.json), including advanced matching, paths, worker limits, storage and retention. Include configuration switching, shortcut creation, verbose diagnostics, tool discovery, connection checks and copy-setting guidance. Mask secrets, support keep/clear, detect external edits and handle unsaved changes. Provide graphical equivalents of preview, save matches only, guided sync and hands-off sync. No terminal prompts.

[Compare uncertain matches](review.png) · [Edit the schedule in light mode](schedule.png)

Use one set of WPF resources for typography, focus, controls and spacing. Follow Windows light/dark preference with an override, charcoal surfaces and a green accent. Keep native window controls, keyboard navigation and screen reader labels. Collapse the navigation at narrow widths, stack comparison columns when necessary, and virtualize large lists. Check both themes, high contrast, reduced motion, 100–200% scaling, long Unicode names and empty/error states. Never make a generic Retry button resubmit an uncertain handoff.

## Apple Music behavior to preserve

Use [the working engine](../../src/MusicSync.psm1) and [its fixtures](../../tests/Run-Tests.ps1) as the reference. Compare decisions per track, journal evidence and files retained or removed. A matching summary count alone is insufficient.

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

## Small implementation, staged delivery

Use a .NET 10 Windows solution with a WPF executable, a UI-independent sync library and tests. The same executable handles normal launch, `--tray` and `--worker --config`. Use ordinary WPF bindings, asynchronous I/O and bounded workers. Reuse [Mp4Metadata.cs](../../src/Mp4Metadata.cs) and [MediaChangeTracker.cs](../../src/MediaChangeTracker.cs) directly. Keep FFmpeg and ffprobe as external tools with hidden consoles. Ship a self-contained Windows build without PowerShell or Python. No resident service, new database or web frontend.

1. **Prove read-only parity.** Install the .NET 10 SDK for development. Capture synthetic expected results from the current suites. Build the themed shell, setup and preview using protected JSON, salted Subsonic POST requests, HTTPS by default, redirect rejection, path containment and parallel probing. Compare the same fixture snapshots, candidates, reasons and counts in both engines. Preview must leave state, audio and import folders unchanged.
2. **Prove recovery and conversion.** Port schema-v1 journal loading, server binding, exclusive state lock, atomic saves with backup and retry, reports, exclusions, review and ALAC preparation. Round-trip legacy fixtures including pending submissions. A corrupt primary or missing primary with backup must stop safely. Test interruptions, invalid metadata, partial output, low space and inaccessible shares in disposable folders.
3. **Prove import behavior.** Use a simulated Apple folder consumer first. Cover failed launch, name collision, pre/post-move crash, late pickup, partial batch, changed tags, duplicate hashes, watcher overflow, manual recovery and cleanup. Restart and repeat every uncertain case. Require zero duplicate submissions and the same retained evidence as the baseline. Only then try a small explicitly approved real batch, followed by a second run with zero new submissions.
4. **Finish Windows integration.** Use Task Scheduler COM directly, a native notification-area icon and per-user shortcuts. Keep [schedule identity](../../desktop/schedule.py), [startup opt-in](../../desktop/startup.py), [worker and window locks](../../desktop/runtime.py), status files and stale-run recovery compatible. Use typed progress in process and atomic status updates across processes. Interactive decisions stay in the GUI. Background runs return **Needs attention** for user decisions. Test overlap, tray relaunch, actual timed execution while signed in, pause/resume, missed runs, unavailable SMB and locked sessions.
5. **Validate and switch over.** Run Windows CI, visual checks and a clean-machine test without Python or PowerShell dependencies. Compare a real read-only preview before adopting live data. Measure startup, idle memory and scan time against the current version. Update installation and recovery instructions. Remove old runtime dependencies from the release only after parity passes.

## Switching safely

A separate Git checkout still shares Windows user data. Use isolated configuration, state, media, reports and task names for development. Keep the live schedule and shortcuts untouched until the user chooses to switch. Preserve ACL checks and redaction. Legacy script configuration must never execute. Support the existing literal-only subset or guide the user through manual entry if unsupported.

At cutover, close the old UI, wait for workers, pause the old task and back up protected settings, journal, task definition and shortcuts. Validate the new executable at a stable path, retarget the existing task and shortcuts in place, and retain the previous enabled/paused choices. Verify there is only one scheduler. On rollback, restore the prior launch targets with the **latest compatible journal**. Never restore stale pre-import state over new handoffs.

Keep routine fixture work, form coverage and documentation on lower-cost agents. Keep matching, journal transitions, deletion rules, final design review and real-library validation under one owner.
