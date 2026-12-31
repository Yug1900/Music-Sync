<h1 align="center">Music-Sync</h1>

<p align="center">
  Bring your Navidrome playlists, songs, albums and artists into Apple Music on Windows.<br>
  Finish the transfer to your iPod in Apple Devices.
</p>

<p align="center">
  <strong><a href="https://github.com/Yug1900/Music-Sync/releases/latest/download/Music-Sync-Setup.exe">Download for Windows x64 ↓</a></strong>
  &nbsp; · &nbsp; <a href="#windows-desktop">Quick start</a>
  &nbsp; · &nbsp; <a href="native/README.md">Windows guide</a>
  &nbsp; · &nbsp; <a href="CHANGELOG.md">Changelog</a>
</p>

![Overview design showing a library scan and recent imports](docs/wpf/overview.png)

[Desktop design previews](docs/wpf/README.md) use sample data.

Music-Sync compares your Navidrome selections with your local library and gets missing FLACs from a folder, SMB share or Navidrome. It converts them to **16-bit / 44.1 kHz ALAC** and verifies each local Apple Music copy before cleaning up temporary files.

**Sources** lets you choose playlists and search for individual songs, albums and artists. **Sync now** and scheduled runs pick up new releases and credited guest appearances. Turn off **Count removals** for any album or artist to keep earlier selections.

The [Purge bin](native/README.md#purge-bin) lists Music-Sync imports that no source needs anymore. Group them by song, album or artist. Save them as individual songs or explicitly confirm their removal from Apple Music. Sync never deletes library songs automatically.

**Library** shows local songs, including files added outside Music-Sync. It keeps a record of missing files. The scan covers the configured Apple Music Media folder and cannot see cloud-only tracks.

The Windows app can also [mirror selected playlists in Apple Music](native/README.md#optional-playlist-sync). This experimental option is off by default. Apple Music may appear and play briefly during updates.

## Windows desktop

> [!IMPORTANT]
> Back up your music and sync state. Start with a small playlist and read the [AI disclaimer](#ai-disclaimer).

1. Run **Music-Sync-Setup.exe** and open **Music-Sync** from Start.
2. In **Settings**, [connect Navidrome, choose a source and set up Apple Music](native/README.md#set-up-the-app).
3. In **Sources**, add playlists, songs, albums or artists. Select **Preview** and review uncertain matches.
4. Choose **Sync now**. Type `IMPORT` when prompted to approve the first import.
5. After verification, check space and selections in **Apple Devices** and press **Sync**.

## Review and schedule

| Review matches | Schedule imports |
| --- | --- |
| ![Review highlighting a deluxe edition with a different album name](docs/wpf/review.png) | ![Schedule set to run every 12 hours starting at 9 AM](docs/wpf/schedule.png) |
| Compare album editions, track numbers and durations before confirming a match. | Pick a start time and interval. Enable **Game Mode** to delay scheduled syncs until your PC is idle. The schedule works while you’re signed in, even if you quit the app. |

## Guides and support

| I want to… | Guide |
| --- | --- |
| Fix a pending song | [Import recovery](native/README.md#import-recovery) |
| Automate imports or switch installations | [Scheduling and migration](native/README.md#scheduling-and-upgrades) |
| Update the app | [Automatic updates](native/README.md#automatic-updates) |
| Build from source | [Build and test](native/README.md#build-and-test) · [Release signing](native/README.md#publish-a-signed-update) |

<details>
<summary>Discontinued Python and PowerShell apps</summary>

[Legacy setup](SETUP.md) · [Example configuration](Music-Sync.Config.example.json)

Originally built for a Tidal → SoulSync → Navidrome setup, Music-Sync reads only from Navidrome and your local or shared files.

## Legacy requirements

- PowerShell 7+, FFmpeg and ffprobe on PATH or configured by full path.
- A dedicated Navidrome login, one playlist and an accessible SMB share of FLAC originals.
- Apple Music with managed copies enabled, plus Apple Devices for manual iPod sync.

## Legacy Python desktop app

Install Python 3.10+ with Tk. Run these commands from the checkout.

```powershell
py -3 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\pythonw.exe .\Music-Sync.pyw
```

- **Settings** selects your playlist. Append `--config "C:\path\to\config.json"` at launch for another configuration.
- **Sync now** runs in the background. Use the guided workflow for first approval, uncertain matches and recovery.
- **Automatic sync** runs every 1–744 hours while signed in. Keep the checkout and virtual environment in place.
- **Close** hides the window. **Quit** leaves active workers running. Choose **Pause schedule** to stop future runs.

## Legacy quick start

Run `./Music-Sync.ps1` in PowerShell 7. Choose **S — Start** and follow the [setup wizard](SETUP.md). **H** opens help and **V** toggles diagnostics.

<details>
<summary>Configuration</summary>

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
| Import wait | Up to 240 seconds per batch on Windows desktop, fixed in legacy PowerShell. Configurable from 180–300 seconds |
| Duration matching tolerance | 2 seconds |
| Copy / transcode workers | 1 / 2; transcode workers support 1–8 |
| Media scan workers | 4; adjustable from 1–8 in Edit config → Advanced |
| Additional free-space reserve | 2 GiB |
| Normal report retention | 30 days |

Earlier versions used editable `.ps1` configurations. Start/Setup can migrate a sibling template-style file to JSON **without executing it**, preserving the original. Literal settings and previous default path expressions are supported; custom script logic must be transferred manually. An explicitly supplied `.ps1` config path is redirected to its `.json` counterpart. Reinstall older shortcuts to update their saved command and config path.

</details>

<details>
<summary>Commands and desktop shortcut</summary>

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
| `./Music-Sync.ps1 Exclusions` | Manage saved track exclusions without connecting to Navidrome or scanning music. |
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

</details>

<details>
<summary>Existing music and import verification</summary>

Each run captures the playlist once and uses that snapshot throughout matching, review, and import. Repeated playlist entries are processed once per Navidrome ID. Only tracks in the current playlist are eligible for new work; earlier pending submissions are still checked even if they have left it. Previously confirmed tracks in the playlist are checked against the complete managed-media scan. If a destination file has disappeared, another matching file is reconciled first; otherwise the track becomes eligible for restoration. Ambiguous matches and remaining import-folder files block automatic restoration.

The managed-media scan excludes the import folder. Matching uses artist, album, title, and duration, with Unicode NFC normalization, whitespace cleanup, and case-insensitive tags by default. Ordered artist lists separated by semicolons or commas are normalized consistently. Conflicting available track/disc numbers or numeric filename prefixes reject a candidate; both `16 - Song` and `1-16 Song` numbering are understood. Apple-renamed text filenames do not have to match exactly.

Media probing runs across `Processing.ScanWorkers` workers (default 4, including older configurations without this setting). Folder traversal still excludes the import tree and reparse points. Failed probes or missing worker results make the index incomplete and block import decisions. Use one worker if parallel reads overload a slow drive.

Missing identifying metadata, multiple plausible files, or matching titles/durations with different artist/album tags require review. Review shows candidate metadata and paths; accept a candidate only if it is the same recording. Skipped or unresolved cases remain blocked while safe tracks proceed. Unreadable audio or reparse points make a managed-media index incomplete and block reconciliation/import.

**Verification requires one managed copy.** A unique SHA-256 match to the submitted ALAC can resolve tag differences. Multiple identical copies still need review.

- A file leaving the import folder proves nothing about where it went.
- The scan covers local managed files. It cannot see cloud-only songs, Apple’s database or the iPod.
- Submissions retain relative folders and use `.m4a`. Name collisions get a suffix such as ` (2)`. Apple Music controls final placement.

</details>

<details>
<summary>Check Apple Music for duplicates</summary>

Choose **D — Check for duplicates**, or run:

```powershell
./Music-Sync.ps1 CheckDuplicates
```

This action runs **separately from Start**. It scans local audio in the configured managed-media folder, excludes the automatic-import folder, and writes potential duplicates to `MusicSync-Duplicates-*.txt` and `.json` under `Paths.Reports`.

It needs protected configuration, media/import paths, a reports directory, ffprobe, and matching settings. It does not need Navidrome credentials/connectivity, the source drive, a playlist, FFmpeg, or import approval. The import folder need not exist, but its configured path must be beneath managed media so it can be excluded.

Candidates share normalized artist/album/title, fall within the duration tolerance, and have no conflicting available track/disc numbering. Different formats and Apple-renamed copies can match. Reports include file paths, metadata, durations, and matching pairs. Groups connect those pairs, so a duration chain can group files that do not all match one another.

These are candidates for manual review in Apple Music, not proof of identical audio. Unreadable files, skipped reparse points, or missing identifying metadata mark the result **INCOMPLETE**. Cloud-only songs and files elsewhere are outside the scan's scope.

The scan does not launch Apple Music, import/delete music, or read/change sync state. Duplicate reports do not expire automatically.

</details>

<details>
<summary>Exclude failed tracks</summary>

Choose **E — Excluded tracks** in the main menu to view the saved skip list. The submenu lets you add failed tracks, restore selected tracks, or restore all tracks. Select songs by their displayed numbers, separated by commas or spaces (for example `1,3`); **A** selects all and Enter goes back. Changes save immediately.

At the end of an interactive Start or Sync run, you can also select failed tracks to exclude before the final summary. Excluded tracks are skipped during future previews, copying, conversion and submission, until you restore them. Their failure reasons and recovery files remain available. Restoring a track makes it eligible for the next run; it does not start an import immediately.

Exclusions are saved by Navidrome track ID in the configured state file and apply across playlists using that state. They do not delete songs or files. Outstanding imports retain their verification/recovery flow and cannot be added to this skip list. DryRun remains read-only; only failures saved by Start or Sync are available in the submenu.

</details>

<details>
<summary>Read the run summary</summary>

The final summary shows **Status** (Success, Failed, Needs attention, or Preview ready) and current-playlist totals for **Success**, **Failed**, **Needs review**, **Pending**, and **Excluded**. Each unique track is counted once; Success means its managed Apple Music copy is confirmed, including music already present. A submitted or converted file alone is still Pending. Excluded tracks are counted separately from failures and pending work. Detailed stage counters and exclusions remain in the saved reports.

Press **Enter to continue** after an interactive action, including failures. Direct Start and Sync commands also pause at the end. Redirected input skips this automatic pause; `-Pause` still requests an explicit pause.

| Counter | Meaning |
| --- | --- |
| `AlreadyConfirmed` | Current-playlist tracks previously confirmed whose destination files remain in the managed-media scan. |
| `MissingConfirmed` | Previously confirmed current-playlist tracks whose recorded destinations are absent; these are checked for other matches before restoration. |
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

</details>

<details>
<summary>Diagnostics and troubleshooting</summary>

Toggle **V** in the menu, or use:

```powershell
./Music-Sync.ps1 DryRun -Verbose
./Music-Sync.ps1 Start -Verbose
./Music-Sync.ps1 DryRun -Verbose 4> diagnostics.log
```

Verbose output adds timings, API outcomes, API-to-SMB paths, match decisions, copy/conversion checks, recovery stages, and import handoffs. It does not grant import approval. Credentials and authentication fields are omitted or redacted; music metadata and local paths may remain, so inspect logs before sharing them.

<details>
<summary>Source unavailable or prefix mismatch</summary>

Compare the logged API path with the actual FLAC in File Explorer. Navidrome can return a synthesized path instead of the real filename. In Navidrome's Players settings, enable **Report real path** for client **Music-Sync** under the dedicated account, then map the returned server prefix to your Windows root. The player may appear only after the first API run. This behavior was verified against [Navidrome 0.64.2's path implementation](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/server/subsonic/helpers.go).

An already-relative API path needs an empty prefix; `/music/...` needs the corresponding `/music/` prefix removed. Use **Edit config → Essentials**, then repeat the verbose dry run. Do not guess a filename rewrite from tags. Failed entries without completed processing artifacts refresh from the next snapshot; confirmed tracks and completed recovery artifacts retain their evidence.

</details>

<details>
<summary>Fewer matches than expected</summary>

Check `AlreadyConfirmed` as well as `Reconciled`; earlier confirmations with existing destination files are skipped rather than counted as new matches. Confirm the active media root and inspect a track's real file location in Apple Music. Different album editions or artist credits may need terminal review. Files elsewhere and cloud-only tracks are not covered by the configured folder scan.

</details>

<details>
<summary>Songs deleted from Apple Music</summary>

If you also deleted their managed-media files, run `DryRun` to preview restoration. Tracks still in the Navidrome playlist appear under `MissingConfirmed` and, if no other match or pending import exists and their sources are available, `Selected`. Run Start to restore them. The preview leaves saved state unchanged; there is no need to delete the manifest. Removing only Apple Music's library entry while keeping the file cannot be detected by the filesystem scan.

</details>

<details>
<summary>Decoded duration differs from the source header</summary>

The FLAC's declared duration and fully decoded audio disagree. A matching copy hash only proves that the SMB copy matches the source bytes; it cannot prove the source is complete. Play and seek through the original, inspect or replace it with a complete file, then rerun. The rejected copy is retained for inspection and recopied on retry. Do not delete state to bypass validation.

</details>

<details>
<summary>Import still pending or workspace retained</summary>

1. Wait up to four minutes per batch or press Enter to verify early.
2. If prompted, drag only the listed copies from `Paths.Workspace/manual-import` into Apple Music. The scan excludes the automatic import folder.
3. Type `DONE` to verify. Press Enter to leave files pending. **Start** or **Sync** resumes without another submission.
4. If the file changed or the match is unclear, keep the journal and recovery files. If change tracking overflowed, start a fresh scan.

Use `RESTORE` only for a deleted, unconfirmed song still on the playlist. It requires an intact retained output and no matching candidates. The journal keeps the original submission.

</details>

<details>
<summary>Album tile has no artwork</summary>

Check an imported song's Properties → Artwork in Apple Music. If the cover appears there, it survived import even if the album tile is blank. Conversions embed JPEG artwork at quality 2, matching `alac-library-tools`; tests verify that additional metadata preserves the cover bytes. Album thumbnails are managed by Apple Music and are not validated by the filesystem scan.

</details>

<details>
<summary>Not enough disk space</summary>

Storage checks include source copies, the actual 16-bit/44.1 kHz target, metadata/artwork overhead, destination copies, and the configured reserve. Needs are combined when workspace and destination share a volume; separate destination volumes are checked too. Change **Edit config → Advanced → Temporary workspace** if needed, keeping the directory trees separate.

</details>

</details>

<details>
<summary>Integrity, recovery, and privacy</summary>

- **Batch processing:** one copy worker overlaps with up to two transcode workers by default. All copying/conversion finishes before successful outputs are submitted. Each handoff is journaled separately; the batch is not an atomic multi-file transaction.
- **Audio validation:** SHA-256 checks copied FLACs and recovery artifacts. Source audio must decode to its declared duration. Outputs undergo full decode, codec/profile, duration, metadata, and artwork checks before acceptance. FLAC and ALAC byte hashes are not used to compare recordings across formats.
- **Conversion rules:** reliably identified 16/24-bit mono or stereo FLAC is supported. Sixteen-bit input uses no dithering; 24-bit input uses triangular dithering. Unsupported/unknown bit depths and other channel layouts are reported without a fallback or silent downmix. ALAC is lossless, but resampling or reducing the source bit depth changes the original high-resolution signal.
- **Metadata:** standard Apple tags and artwork are retained. Additional FLAC text tags, including MusicBrainz IDs, ReplayGain, and custom URLs, are preserved as iTunes freeform fields and validated. Metadata that cannot be preserved causes a reported failure.
- **Recovery:** validated completed stages are reused after interruption. Partial outputs are never submitted. State is atomically replaced with a `.bak` backup and bounded retries for transient reader locks. A missing/corrupt primary state file never silently becomes an empty manifest.
- **Import handoff:** source-relative folders, readable filenames, collision suffixes, and no-overwrite operations preserve existing files. Cross-volume transfers stage on the destination volume in a sibling `.Music-Sync-staging` directory outside managed media before the import-folder handoff. Interrupted staging files may need inspection and are never treated as imported.
- **Cleanup:** only positively confirmed, owned artifacts are eligible. Import leftovers require validated managed-copy behavior. Unconfirmed/ambiguous imports stay available; recovery artifacts never expire automatically. Normal named run reports expire according to retention; duplicate reports remain until removed manually.
- **Credentials:** the JSON password is readable text protected by Windows account ACLs, not encryption. Setup/runtime check those permissions. Use a dedicated account and keep real configuration out of Git. Requests post salted Subsonic authentication tokens rather than placing credentials in URLs. HTTPS is required unless `AllowHttp` is explicitly enabled; redirects are rejected. Other proxy/SSO authentication schemes are not implemented.
- **Local records:** state and reports contain library metadata and paths, with credentials omitted/redacted. Protect them along with your configuration and backups.

Existing confirmed files remain untouched if their source changes or they leave the playlist. Deleted destination files can be restored while their tracks remain in the current playlist, after a complete scan and matching checks. Changing servers or Apple Music destination paths requires explicit state migration/reconciliation. Preserve the old journal, backup, and recovery artifacts; do not repoint a confirmed manifest at another library or delete state to force retries.

</details>

<details>
<summary>Development and tests</summary>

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

The test suites do not contact your Navidrome server, launch Apple Music, or touch your configured real library. Windows CI now runs only the native build and tests. Automated fixtures do not establish compatibility with every SMB mapping, server configuration, Apple Music version, shortcut installation, or device; those integrations need validation on the target machine.

Project references:

- [SETUP.md](SETUP.md) — step-by-step preparation and configuration.
- [Music-Sync.Config.example.json](Music-Sync.Config.example.json) — settings, examples, and defaults.
- [Original specification](navidrome-apple-music-ipod-sync-spec.md) — preserved requirements history; its pre-implementation status and older configuration wording are historical. This README and current code describe the implemented behavior.
- [Navidrome Subsonic API documentation](https://www.navidrome.org/docs/developers/subsonic-api/), [Subsonic authentication](https://www.subsonic.org/pages/api.jsp), and [FFmpeg resampling documentation](https://ffmpeg.org/ffmpeg-filters.html#aresample-1).

</details>

</details>

## AI disclaimer

OpenAI Codex and ChatGPT assisted with code, tests, debugging and documentation. Music-Sync runs without an AI service.

AI-assisted work can contain errors. Review the code and settings, keep backups and preview a small playlist first. Use at your own risk. The project is provided as-is, with no guarantee against data loss, duplicate imports or compatibility problems.
