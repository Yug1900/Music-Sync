# Music-Sync

Prepare music from one Navidrome playlist for Apple Music on Windows, then sync your iPod manually in Apple Devices.

Music-Sync finds tracks that are not already confirmed in your local Apple Music library, copies their original FLACs from an SMB share, converts them to **16-bit / 44.1 kHz ALAC**, and submits them to Apple Music. It verifies managed-media copies before recording success or removing temporary files.

```text
Navidrome playlist → original FLACs over SMB → temporary conversion workspace
                  → Apple Music managed library → manual Apple Devices sync → iPod
```

The project grew out of a Tidal → SoulSync → Navidrome setup for an iPod touch. Tidal and SoulSync remain upstream: Music-Sync reads Navidrome, without managing those services.

**This is an on-demand, append-only workflow.** Playlist removals do not delete music, source changes do not replace confirmed tracks, and the script does not press Sync, check iPod capacity, or change Apple Devices selections. Apple Music still needs its local managed library; the disposable workspace avoids keeping an additional permanent conversion mirror.

This project was developed with AI assistance. Read the [AI disclaimer](#ai-disclaimer) before using it with your library.

## Requirements

- **Windows with PowerShell 7.0 or later** (`pwsh.exe`). Windows PowerShell 5.1 is rejected before any workflow work begins.
- **FFmpeg and ffprobe**, available on `PATH` or configured with full executable paths.
- **Apple Music for Windows**, with **Copy files to Media folder when adding to library** enabled, and its existing automatic-import folder.
- **Apple Devices** and a working manual iPod sync setup for the final transfer.
- An accessible **SMB FLAC library**, such as a mapped `M:` drive.
- A dedicated, non-admin **Navidrome account** with password authentication and access to the intended playlist and library.

Run under your regular Windows account so Apple Music and mapped drives are available. No external converter script or extra PowerShell module is required; processing uses PowerShell 7's bundled ThreadJob module. Development tests have used PowerShell 7.6; Windows CI uses the runner's PowerShell 7.

## Quick start

Open PowerShell 7 in the project folder and run:

```powershell
./Music-Sync.ps1
```

Choose **S — Start**. The guided setup creates a protected JSON configuration and explains each missing setting:

1. Open Navidrome and enter its server base URL.
2. Create and test a dedicated Navidrome user.
3. Make the target playlist accessible to that user and enter its exact name.
4. Map the SMB library and configure how Navidrome paths map to it.
5. Confirm Apple Music's active managed-media folder.
6. Select its existing **Automatically Add to Apple Music** or **Automatically Add to Music** folder.
7. Enable Apple's copy-to-media setting and confirm it in the wizard. See [Apple's Files settings guide](https://support.apple.com/en-ca/guide/music-windows/mus0f5accea/windows).

Follow [SETUP.md](SETUP.md) for detailed instructions, including Navidrome's **Report real path** setting. Tools are not installed automatically. Setup reuses saved values, hides password input, and offers discovered Apple Music paths for confirmation.

Start then continues through:

**Configuration → Preview & matching → Review → Convert & import → Verify**

Review uncertain matches when prompted. Before the first live import, read the saved preview report and type **`IMPORT`** to proceed, or press Enter to stop. Once an actual submitted track has established managed-copy behavior, later runs do not require that first-import approval.

After preparation, open Apple Devices, check the music selection and available capacity, and **press Sync manually**.

Opening the menu does not start the workflow. Actions return to the menu when finished, including after an error. Create/Edit config and advanced options appear according to whether a configuration exists. **H** opens the guide; **V** toggles diagnostics for the session.

## Configuration

The default configuration is:

```text
%LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json
```

Choose **2 — Edit config** to change settings in the terminal:

| Tab | Settings |
| --- | --- |
| **E — Essentials** | Navidrome account, playlist, source mapping, Apple Music folders |
| **A — Advanced** | Executable paths, timeouts, workers, matching, storage, retention |

Select a numbered field to see its explanation and edit it. Blank keeps its value, `/clear` empties an optional field, and `/cancel` leaves that field unchanged. **S** saves staged edits from both tabs; **D** discards them. **0** offers save/discard/stay when changes are pending. Passwords remain hidden. Field types and ranges are checked while editing; Start checks connectivity and folder access.

For manual configuration, `./Music-Sync.ps1 Setup` creates the local file without overwriting an existing one. The [example configuration](Music-Sync.Config.example.json) documents every option in its ignored `_help` object. JSON uses double quotes, `true` / `false`, and escaped Windows backslashes, such as `"Root": "M:\\Music"`. Environment variables expand in path fields only; credentials stay literal.

### Map the source paths correctly

`Source.Root` is the Windows folder corresponding to the server library root. `Source.ApiPathPrefix` removes the server-only prefix from each API path:

| API track path | `Source.Root` | `Source.ApiPathPrefix` | Resolved FLAC |
| --- | --- | --- | --- |
| `Artist/Album/01.flac` | `M:\Music` | Empty | `M:\Music\Artist\Album\01.flac` |
| `/music/Artist/Album/01.flac` | `M:\Music` | `/music/` | `M:\Music\Artist\Album\01.flac` |

Use actual API paths and your real share layout. Playlist names are exact and case-sensitive, with no Unicode normalization; zero or multiple matching names stops the run. Source paths must resolve beneath the configured root. Path escapes and reparse points are rejected.

Source, managed media, workspace, reports, and the state directory must be separate, non-overlapping trees. The automatic-import folder must be beneath the managed-media root. Default workspace, reports, and state paths are under `%LOCALAPPDATA%\Music-Sync`.

### Defaults and older configurations

| Setting | Default |
| --- | --- |
| Output | ALAC in `.m4a`, 16-bit / 44.1 kHz |
| Import wait | 240 seconds once per batch; configurable from 180–300 |
| Duration matching tolerance | 2 seconds |
| Copy / transcode workers | 1 / 2; transcode workers support 1–8 |
| Additional free-space reserve | 2 GiB |
| Normal report retention | 30 days |

Earlier versions used editable `.ps1` configurations. Start/Setup can migrate a sibling template-style file to JSON **without executing it**, preserving the original. Literal settings and previous default path expressions are supported; custom script logic must be transferred manually. An explicitly supplied `.ps1` config path is redirected to its `.json` counterpart. Reinstall older shortcuts to update their saved command and config path.

## Commands and desktop shortcut

Run commands from PowerShell 7:

| Command | Behavior |
| --- | --- |
| `./Music-Sync.ps1` | Open the interactive menu. |
| `./Music-Sync.ps1 Start` | Complete setup, preview, review, import, and verification. |
| `./Music-Sync.ps1 Setup` | Create/secure configuration without running a sync. |
| `./Music-Sync.ps1 DryRun` | Contact Navidrome, scan media, probe sources, and write reports without changing the manifest or submitting audio. |
| `./Music-Sync.ps1 Reconcile` | Save unambiguous matches to existing managed-media files without importing. |
| `./Music-Sync.ps1 Review` | Review uncertain candidates in the terminal and persist explicit selections. |
| `./Music-Sync.ps1 Sync` | Run the direct live workflow using existing settings. |
| `./Music-Sync.ps1 CheckDuplicates` | Run the separate, report-only duplicate scan. |
| `./Music-Sync.ps1 Help` | Show the workflow guide. |
| `./Music-Sync.ps1 -?` | Show PowerShell parameter help. |

`DryRun` does not copy/transcode sources, launch Apple Music, clean artifacts, or create/modify the manifest. Its reconciliation results are hypothetical. `Reconcile` and `Review` write state. `Start` and `Sync` submit real music.

For the first live import using the direct command, review a dry run, then explicitly approve:

```powershell
./Music-Sync.ps1 Sync -ApproveFirstImport
```

After a successful first import, install the desktop shortcut if desired:

```powershell
./Music-Sync.ps1 Setup -InstallShortcut
```

The shortcut runs **Start** and pauses at the final summary. It requires a validated standalone PowerShell 7 installation and refuses to depend on the Codex bundled runtime.

Use `-ConfigPath 'C:\path\Music-Sync.Config.json'` with a command to select another protected configuration. Menu option **9** changes the path for that menu session. `-Pause` waits for Enter after a direct command.

## Existing music and import verification

Each run captures the playlist once and uses that snapshot throughout matching, review, and import. Repeated playlist entries are processed once per Navidrome ID. Only tracks in the current playlist are eligible for new work; earlier pending submissions are still checked even if they have left it.

The managed-media scan excludes the import folder. Matching uses artist, album, title, and duration, with Unicode NFC normalization, whitespace cleanup, and case-insensitive tags by default. Ordered artist lists separated by semicolons or commas are normalized consistently. Conflicting available track/disc numbers or numeric filename prefixes reject a candidate; both `16 - Song` and `1-16 Song` numbering are understood. Apple-renamed text filenames do not have to match exactly.

Missing identifying metadata, multiple plausible files, or matching titles/durations with different artist/album tags require review. Review shows candidate metadata and paths; accept a candidate only if it is the same recording. Skipped or unresolved cases remain blocked while safe tracks proceed. Unreadable audio or reparse points make a managed-media index incomplete and block reconciliation/import.

For a submitted track, positive confirmation requires exactly one plausible managed-media match. A unique SHA-256 match to the validated submitted ALAC can also establish its managed copy when API artist/album labels differ. Multiple identical managed copies remain ambiguous. **A file disappearing from the import folder is not proof of import.**

This is filesystem verification of local managed media, not an inspection of Apple Music's internal database or a verification of iPod contents. Cloud-only tracks and files stored outside the configured media folder cannot be matched by this scan.

## Check Apple Music for duplicates

Choose **D — Check for duplicates**, or run:

```powershell
./Music-Sync.ps1 CheckDuplicates
```

This action runs **separately from Start**. It scans local audio in the configured managed-media folder, excludes the automatic-import folder, and writes potential duplicates to `MusicSync-Duplicates-*.txt` and `.json` under `Paths.Reports`.

It needs protected configuration, media/import paths, a reports directory, ffprobe, and matching settings. It does not need Navidrome credentials/connectivity, the source drive, a playlist, FFmpeg, or import approval. The import folder need not exist, but its configured path must be beneath managed media so it can be excluded.

Candidates share normalized artist/album/title, fall within the duration tolerance, and have no conflicting available track/disc numbering. Different formats and Apple-renamed copies can match. Reports include file paths, metadata, durations, and matching pairs. Groups connect those pairs, so a duration chain can group files that do not all match one another.

These are candidates for manual review in Apple Music, not proof of identical audio. Unreadable files, skipped reparse points, or missing identifying metadata mark the result **INCOMPLETE**. Cloud-only songs and files elsewhere are outside the scan's scope.

The scan does not launch Apple Music, import/delete music, or read/change sync state. Duplicate reports do not expire automatically.

## Read the run summary

| Counter | Meaning |
| --- | --- |
| `AlreadyConfirmed` | Current-playlist tracks recorded as confirmed before this run's reconciliation. |
| `Reconciled` | Tracks newly confirmed against managed media during this run; these can include old submissions. |
| `Selected` | Tracks selected for processing, or eligible tracks in a dry run. Selection does not mean import success. |
| `CopiesCompleted` / `CopiesReused` | FLACs copied into the workspace or reused from verified recovery artifacts. |
| `TranscodesCompleted` / `TranscodesReused` | ALAC outputs created or reused. |
| `TranscodesFailed` / `TranscodesSkipped` | Tracks rejected during conversion/validation or skipped for unsupported input. |
| `Submitted` | Files handed to Apple Music's import folder during this run. |
| `ImportsConfirmed` | Submitted tracks whose managed copies were confirmed, including delayed imports from earlier runs. |
| `LeftoversDeleted` | Confirmed, owned import-folder leftovers removed during cleanup. |

For example, **`Selected: 1`, `TranscodesFailed: 1`, `Submitted: 0` means no new file was handed to Apple Music**. `ImportsConfirmed` can still be positive if an earlier submission was found. The counters describe stages and can overlap; they are not independent totals to add together.

Text and JSON run reports retain every unresolved track and its reason. Normal terminal output groups repeated failures and shows at most five examples; verbose mode expands the track details.

## Diagnostics and troubleshooting

Toggle **V** in the menu, or use:

```powershell
./Music-Sync.ps1 DryRun -Verbose
./Music-Sync.ps1 Start -Verbose
./Music-Sync.ps1 DryRun -Verbose 4> diagnostics.log
```

Verbose output adds timings, API outcomes, API-to-SMB paths, match decisions, copy/conversion checks, recovery stages, and import handoffs. It does not grant import approval. Credentials and authentication fields are omitted or redacted; music metadata and local paths may remain, so inspect logs before sharing them.

### Source unavailable or prefix mismatch

Compare the logged API path with the actual FLAC in File Explorer. Navidrome can return a synthesized path instead of the real filename. In Navidrome's Players settings, enable **Report real path** for client **Music-Sync** under the dedicated account, then map the returned server prefix to your Windows root. The player may appear only after the first API run. This behavior was verified against [Navidrome 0.64.2's path implementation](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/server/subsonic/helpers.go).

An already-relative API path needs an empty prefix; `/music/...` needs the corresponding `/music/` prefix removed. Use **Edit config → Essentials**, then repeat the verbose dry run. Do not guess a filename rewrite from tags. Failed entries without completed processing artifacts refresh from the next snapshot; confirmed tracks and completed recovery artifacts retain their evidence.

### Fewer matches than expected

Check `AlreadyConfirmed` as well as `Reconciled`; earlier confirmations are skipped rather than counted as new matches. Confirm the active media root and inspect a track's real file location in Apple Music. Different album editions or artist credits may need terminal review. Files elsewhere and cloud-only tracks are not covered by the configured folder scan.

### Decoded duration differs from the source header

The FLAC's declared duration and fully decoded audio disagree. A matching copy hash only proves that the SMB copy matches the source bytes; it cannot prove the source is complete. Play and seek through the original, inspect or replace it with a complete file, then rerun. The rejected copy is retained for inspection and recopied on retry. Do not delete state to bypass validation.

### Import still pending or workspace retained

The batch waits once, four minutes by default. Delayed or ambiguous imports remain unresolved for later checks. Inspect Apple Music and the report, then rerun with the same state. An uncertain handoff is never automatically resubmitted. Retained workspace files are recovery evidence, not a reason to erase the journal.

### Not enough disk space

Storage checks include source copies, the actual 16-bit/44.1 kHz target, metadata/artwork overhead, destination copies, and the configured reserve. Needs are combined when workspace and destination share a volume; separate destination volumes are checked too. Change **Edit config → Advanced → Temporary workspace** if needed, keeping the directory trees separate.

## Integrity, recovery, and privacy

- **Batch processing:** one copy worker overlaps with up to two transcode workers by default. All copying/conversion finishes before successful outputs are submitted. Each handoff is journaled separately; the batch is not an atomic multi-file transaction.
- **Audio validation:** SHA-256 checks copied FLACs and recovery artifacts. Source audio must decode to its declared duration. Outputs undergo full decode, codec/profile, duration, metadata, and artwork checks before acceptance. FLAC and ALAC byte hashes are not used to compare recordings across formats.
- **Conversion rules:** reliably identified 16/24-bit mono or stereo FLAC is supported. Sixteen-bit input uses no dithering; 24-bit input uses triangular dithering. Unsupported/unknown bit depths and other channel layouts are reported without a fallback or silent downmix. ALAC is lossless, but resampling or reducing the source bit depth changes the original high-resolution signal.
- **Metadata:** standard Apple tags and artwork are retained. Additional FLAC text tags, including MusicBrainz IDs, ReplayGain, and custom URLs, are preserved as iTunes freeform fields and validated. Metadata that cannot be preserved causes a reported failure.
- **Recovery:** validated completed stages are reused after interruption. Partial outputs are never submitted. State is atomically replaced with a `.bak` backup and bounded retries for transient reader locks. A missing/corrupt primary state file never silently becomes an empty manifest.
- **Import handoff:** unique filenames and no-overwrite operations prevent collisions. Cross-volume transfers stage on the destination volume in a sibling `.Music-Sync-staging` directory outside managed media before the import-folder handoff. Interrupted staging files may need inspection and are never treated as imported.
- **Cleanup:** only positively confirmed, owned artifacts are eligible. Import leftovers require validated managed-copy behavior. Unconfirmed/ambiguous imports stay available; recovery artifacts never expire automatically. Normal named run reports expire according to retention; duplicate reports remain until removed manually.
- **Credentials:** the JSON password is readable text protected by Windows account ACLs, not encryption. Setup/runtime check those permissions. Use a dedicated account and keep real configuration out of Git. Requests post salted Subsonic authentication tokens rather than placing credentials in URLs. HTTPS is required unless `AllowHttp` is explicitly enabled; redirects are rejected. Other proxy/SSO authentication schemes are not implemented.
- **Local records:** state and reports contain library metadata and paths, with credentials omitted/redacted. Protect them along with your configuration and backups.

Confirmed tracks remain append-only, even if their source changes, they leave the playlist, or their confirmed destination file disappears. Changing servers or Apple Music destination paths requires explicit state migration/reconciliation. Preserve the old journal, backup, and recovery artifacts; do not repoint a confirmed manifest at another library or delete state to force retries.

## Development and tests

Run the six dependency-free suites with PowerShell 7, FFmpeg, and ffprobe available:

```powershell
./tests/Run-Tests.ps1
./tests/Test-Menu.ps1
./tests/Test-Setup.ps1
./tests/Test-Diagnostics.ps1
./tests/Test-Settings.ps1
./tests/Test-Duplicates.ps1
```

Tests generate short FLAC/ALAC fixtures under ignored `.test-work` directories. Coverage includes conversion and metadata/artwork, source truncation, matching/numbering, hashes, storage estimates, journal locks and recovery, simulated delayed/partial imports, duplicate prevention, worker failures, Subsonic requests, guided setup, protected JSON editing, legacy migration, menu dispatch, diagnostics, and standalone duplicate reports. `Run-Tests.ps1 -KeepArtifacts` retains its fixtures for inspection.

The test suites do not contact your Navidrome server, launch Apple Music, or touch your configured real library. Windows CI runs all six suites. Automated fixtures do not establish compatibility with every SMB mapping, server configuration, Apple Music version, shortcut installation, or device; those integrations need validation on the target machine.

Project references:

- [SETUP.md](SETUP.md) — step-by-step preparation and configuration.
- [Music-Sync.Config.example.json](Music-Sync.Config.example.json) — settings, examples, and defaults.
- [Original specification](navidrome-apple-music-ipod-sync-spec.md) — preserved requirements history; its pre-implementation status and older configuration wording are historical. This README and current code describe the implemented behavior.
- [Navidrome Subsonic API documentation](https://www.navidrome.org/docs/developers/subsonic-api/), [Subsonic authentication](https://www.subsonic.org/pages/api.jsp), and [FFmpeg resampling documentation](https://ffmpeg.org/ffmpeg-filters.html#aresample-1).

## AI disclaimer

Music-Sync was developed with substantial assistance from **OpenAI Codex and ChatGPT**, including code, tests, debugging, and documentation. AI-assisted work can contain errors, incorrect assumptions, or missed edge cases. Passing tests and successful imports on one setup do not guarantee correct behavior on another.

Review the code and configuration, keep backups of your music and sync state, and begin with a small playlist and a dry run before approving real imports. Use the project at your own risk; it is provided as-is, without a guarantee against data loss, duplicate imports, or compatibility problems. AI assistance describes how the project was built: the workflow does not require an AI service at runtime.
