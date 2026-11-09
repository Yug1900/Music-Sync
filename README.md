# Music-Sync

Prepare one named Navidrome playlist for Apple Music on Windows and a manually synced iPod. Original FLACs are copied from your mapped SMB library, converted to 16-bit/44.1 kHz ALAC, submitted as a batch, and confirmed against managed-media files before cleanup.

## Requirements

- Windows and **PowerShell 7.0 or later** (`pwsh.exe`). The entry script rejects Windows PowerShell 5.1 before doing any work.
- FFmpeg and ffprobe on PATH, or configured executable paths. No converter script or external PowerShell module is required beyond PowerShell 7's bundled ThreadJob module.
- Apple Music for Windows, with **Copy files to Media folder when adding to library** enabled.
- An accessible mapped SMB library (such as `M:`), and a dedicated Navidrome account supporting Subsonic token/password authentication.

The implementation uses .NET APIs available in PowerShell 7.0. Development tests currently run on PowerShell 7.6; CI runs the GitHub Windows runner's PowerShell 7.

## Interactive menu

Run this in PowerShell 7:

```powershell
./Music-Sync.ps1
```

Choose **S — Start** to run the timeline from beginning to end:

**Configuration → Preview & matching → Review → Convert & import → Verify.**

Start creates a missing JSON configuration file and guides you through seven preparation steps, explaining what to do before each prompt. This includes creating and testing a dedicated Navidrome account, preparing its playlist, mapping the SMB library, and checking Apple Music's settings. It reuses existing settings and asks only for missing values. The password prompt is hidden; discovered Apple Music locations are offered for you to confirm. Examples stay in the JSON `_help` section. The same playlist snapshot is used throughout preview, reconciliation, review and import.

The menu adapts on every redraw: **Create config** appears only when the file is missing; **Edit config** appears only when it exists. **Advanced actions** reveals individual steps and shortcut installation after a config exists. Opening the menu itself performs no workflow work. Actions return to the menu when finished, including after an error. Changing the configuration path affects the current menu session only.

**Edit config** opens settings inside the terminal. **E — Essentials** contains the server/account, playlist, source mapping and Apple Music folders. **A — Advanced** contains tools, timeouts, workers, matching rules, storage and retention. Select a numbered setting to see its explanation and enter a value. Blank keeps the existing value; `/clear` clears optional fields such as the API prefix; `/cancel` returns without changing that field. Password values are always hidden. Edits are staged across tabs: **S** saves and returns, **D** discards, and **0** offers to save/discard/stay when there are pending edits. No text editor or browser is launched. Values are checked for type/range as you edit; Start validates connectivity and folder access later.

During Start, uncertain candidate matches prompt for review, and the first live import requires typing `IMPORT` after a preview report has been written. Other stages advance automatically. Unresolved tracks without reviewable candidates remain reported and blocked while safe tracks proceed. On later runs, confirmed managed-copy behavior removes the first-import prompt. Apple Devices sync remains manual.

You can also run `./Music-Sync.ps1 Start` directly. `./Music-Sync.ps1 Help` shows the workflow guide, and `./Music-Sync.ps1 -?` shows PowerShell parameter help. Newly installed desktop shortcuts run `Start`; reinstall an older shortcut to update its target. Direct commands below remain available for individual steps.

## Verbose diagnostics

Use **V** in the menu to toggle diagnostics for the current session, or launch with PowerShell's standard `-Verbose` switch:

```powershell
./Music-Sync.ps1 -Verbose
./Music-Sync.ps1 DryRun -Verbose
./Music-Sync.ps1 Start -Verbose
```

Verbose mode shows elapsed times, configuration/tool checks, API outcomes, managed-media scans, match decisions, actual Navidrome paths and resolved SMB paths, copy verification, conversion profiles, recovery stages and import handoffs. It does not enable a live import by itself. Passwords, usernames, authentication tokens, request bodies and server error bodies are omitted or redacted. To save the diagnostic stream, use `./Music-Sync.ps1 DryRun -Verbose 4> diagnostics.log`.

Normal summaries group repeated failures and show at most five track examples. Complete text and JSON reports retain every unresolved track in either mode, including its API/source path and configured mapping. Verbose mode also expands all track results on screen. Diagnostics can contain library metadata and local paths; inspect saved output before sharing it.

## Setup

Run from PowerShell 7 in this folder:

```powershell
./Music-Sync.ps1 Start   # Guided setup followed by the workflow
```

For manual configuration instead:

```powershell
./Music-Sync.ps1 Setup
notepad "$env:LOCALAPPDATA\Music-Sync\Music-Sync.Config.json"
```

Setup creates an account-restricted, **editable JSON configuration file**. It never overwrites an existing configuration. Every option has notes or examples in the `_help` section of [Music-Sync.Config.example.json](Music-Sync.Config.example.json). Do not add credentials to the committed example. Configuration is parsed as data, never executed. Use JSON `true`/`false`, double-quoted strings, and escaped backslashes such as `"M:\\Music"`. Windows environment variables in path fields, such as `%LOCALAPPDATA%`, are expanded; credential strings remain literal.

See the [step-by-step setup guide](SETUP.md) for what to prepare at each prompt. The same instructions appear in the terminal as Start asks for missing settings.

Earlier versions used `.ps1` for editable settings and examples. Start/Setup can migrate a sibling `Music-Sync.Config.ps1` into `Music-Sync.Config.json` without executing it, preserving the original. Migration accepts literal template settings and the previous default path expressions. Custom scripts containing other logic are rejected; copy their values manually into JSON. An explicitly supplied `.ps1` path is redirected to its `.json` counterpart by the entry script. Reinstall older shortcuts to update their stored path.

Fill in:

1. Navidrome URL, dedicated username/password, and exact playlist name. Playlist names are case-sensitive and receive no Unicode normalization.
2. The source root and path prefix mapping. For API path `/music/Artist/Album/01.flac`, setting `Root = 'M:\Music'` and `ApiPathPrefix = '/music/'` resolves to `M:\Music\Artist\Album\01.flac`. With an empty prefix, API paths must already be relative to the source root. Absolute paths, traversal, and reparse points are rejected.
3. Active Apple Music import/media directories. On the development machine, candidates were `C:\Users\euper\Music\Apple Music\Media` and its `Automatically Add to Apple Music` subfolder. Verify your active settings; these paths are not hardcoded.
4. Check Apple Music **Settings > Files > Copy files to Media folder when adding to library**, then confirm it in the wizard or set `"CopySettingConfirmed": true`. Setup discovers an installed application launch target when possible; otherwise open Apple Music before a run.

The configured source, managed media, workspace, reports, and state directories must be separate trees. The import directory must be beneath the media root. Run under your regular account so mapped drives and Apple Music are available.

## Reconcile and inspect safely

```powershell
./Music-Sync.ps1 DryRun
./Music-Sync.ps1 Reconcile
./Music-Sync.ps1 Review
```

`DryRun` contacts Navidrome, scans managed media, probes eligible sources, and writes reports. It does not create/modify the manifest, copy/transcode sources, submit music, launch Apple Music, or clean artifacts. Its reconciliation results are hypothetical. `Reconcile` persists unambiguous existing matches without importing. `Review` presents uncertain candidates in the terminal, saves explicit selections, and leaves skipped cases unresolved.

Track matching uses artist, album and title; Unicode NFC; trimmed/collapsed whitespace; case-insensitive tags; and a configurable two-second duration tolerance. Conflicting numeric filename prefixes, track numbers, or disc numbers reject a candidate. Apple-renamed text filenames are supporting evidence, not an exact-name requirement. Missing identifying metadata or multiple plausible candidates require review. Managed media containing unreadable audio files or reparse points blocks reconciliation/import until inspected; an incomplete index cannot prove a track is missing.

Ordered artist lists rendered with semicolons by Navidrome and commas by MP4 are normalized consistently. Filename numbering understands both `16 - Song` and `1-16 Song` (disc 1, track 16). When title, duration and numbering agree but artist or album differs, the track is blocked for terminal review instead of automatically imported. Review shows the candidate's artist, album, duration and path; choose it only if it is the same recording. A same-title cover or truncated file outside the duration tolerance is not a match.

Only tracks in the current playlist are eligible for new work. Existing pending submissions are checked even if they have left the playlist. Repeated playlist entries are processed once per Navidrome ID.

## First live import and one-click operation

Start writes a preview report and asks you to type `IMPORT` before the first live import. For individual commands, review the dry-run report before explicitly approving:

```powershell
./Music-Sync.ps1 Sync -ApproveFirstImport
```

This command places real files into Apple Music. It checks your recorded copy-setting confirmation and validates managed-copy behavior when a submitted track is found in the distinct managed-media tree. Until that succeeds, cleanup of import leftovers is disabled and the explicit approval switch remains required. The program does not read or modify undocumented Apple Music preference databases.

After a successful first import:

```powershell
./Music-Sync.ps1 Setup -InstallShortcut
```

The shortcut runs the guided Start workflow, opens progress in PowerShell and pauses at the final summary. It targets a validated standalone PowerShell 7 installation and refuses to depend on the Codex bundled runtime. You can still run `./Music-Sync.ps1 Sync` for the original direct workflow. Use `-ConfigPath 'C:\path\Music-Sync.Config.json'` for a different protected configuration.

When preparation is complete, open Apple Devices, check its selection/capacity, and **press Sync manually**. The program does not check iPod capacity or change Apple Devices selections.

## Integrity, recovery, and limits

- One SMB copy worker overlaps with up to two transcode workers by default. All copy/transcode work finishes before the submission phase. Filesystem handoffs are individually journaled; the batch is not an atomic multi-file transaction.
- SHA-256 verifies each copied FLAC against the bytes read from SMB. Completed outputs undergo full decode, codec/profile, duration, metadata, and artwork checks before their hashes are saved. Hashes verify recovery artifacts, not FLAC-to-ALAC library identity.
- Only reliably identified 16/24-bit FLAC is accepted. Outputs use no dithering for 16-bit input and triangular dithering for 24-bit input. Mono/stereo are supported; other channel layouts are reported without silently downmixing. Metadata that cannot be represented/preserved in M4A causes a reported conversion failure rather than silent loss.
- Valid completed stages are reused after interruption. Partial files are never submitted. The manifest/journal is atomically replaced with a `.bak` backup; a missing/corrupt primary never silently becomes an empty manifest.
- Unique run filenames and no-overwrite handoffs avoid import collisions. Submission uses a sibling `.Music-Sync-staging` directory outside the managed-media root on the destination volume, so cross-volume copies never expose partial files to Apple Music. Interrupted staging files may require manual inspection; they are never treated as imported.
- A run waits once for 180–300 seconds (240 by default). Positive confirmation requires exactly one plausible managed-media match. An import folder file disappearing is not confirmation.
- Confirmed tracks are append-only. Source updates, playlist removals, or missing confirmed destination files never trigger automatic regeneration/deletion.
- Unconfirmed/ambiguous imports stay in place and are checked on later runs. A handoff interrupted at an uncertain point is never automatically repeated. Review those cases in Apple Music and preserve the journal; do not delete state to force a retry.
- Text and JSON reports are under the configured reports directory. Only named reports older than the configured retention expire. Recovery artifacts never expire automatically. State/report files include library metadata and paths, but never credentials.
- Credentials are posted as salted Subsonic tokens, not added to URLs; HTTPS is required unless explicitly opted out. Redirects are rejected. Setup/runtime verify account-restricted configuration ACLs. Proxy authentication schemes other than this Subsonic mechanism are not implemented and fail safely.

Changing the server or Apple Music destination paths requires explicit state migration/reconciliation. Keep the old state, backup and recovery artifacts. Do not repoint a confirmed manifest at a different library.

## Tests

```powershell
./tests/Run-Tests.ps1
./tests/Test-Menu.ps1
./tests/Test-Setup.ps1
./tests/Test-Diagnostics.ps1
./tests/Test-Settings.ps1
```

The dependency-free test harness generates real short FLACs and ALACs with FFmpeg under ignored `.test-work` folders. It covers conversion/artwork, matching, hashes, journal persistence, locks, interrupted handoffs, simulated imports, partial/delayed imports, repeat-run duplicate prevention, failed-worker isolation, configuration guards, the Subsonic request contract, and the guided single-snapshot timeline. Menu/setup tests cover dynamic choices, dispatch, approval cancellation, numbered guidance, setup resumption, protected atomic JSON updates, literal credentials, preserved examples, and legacy migration without script execution. Tests never touch the configured real library, start Apple Music, or contact your server. Pass `-KeepArtifacts` to the audio test harness to inspect fixtures.

Real SMB mappings, installed-server behavior, Apple Music launching/import consumption, standalone shortcut execution, and manual iPod sync still require local setup and a separately approved live test.

## Specification and references

The original [specification](navidrome-apple-music-ipod-sync-spec.md) is retained unchanged as requirements history. Approved implementation choices are recorded in this README and the example configuration: PowerShell 7, editable JSON settings, console review/text reports, SHA-256 artifact checks, four-minute wait, two-second matching tolerance, and the documented defaults.

- [Navidrome Subsonic API compatibility](https://www.navidrome.org/docs/developers/subsonic-api/)
- [Subsonic API authentication](https://www.subsonic.org/pages/api.jsp)
- [Apple Music Windows Files settings](https://support.apple.com/en-ca/guide/music-windows/mus0f5accea/windows)
- [FFmpeg audio resampling](https://ffmpeg.org/ffmpeg-filters.html#aresample-1)
