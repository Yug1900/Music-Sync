<h1 align="center">Music-Sync</h1>

<p align="center">
  Bring your Navidrome playlist into Apple Music on Windows.<br>
  Finish the transfer to your iPod in Apple Devices.
</p>

<p align="center">
  <strong><a href="https://github.com/Yug1900/Music-Sync/releases/latest/download/Music-Sync-Setup.exe">Download for Windows x64 ↓</a></strong>
  &nbsp; · &nbsp; <a href="#windows-desktop">Quick start</a>
  &nbsp; · &nbsp; <a href="native/README.md">Windows guide</a>
  &nbsp; · &nbsp; <a href="CHANGELOG.md">Changelog</a>
</p>

![Music-Sync scanning the local Apple Music library for songs from the iPod favorites playlist, with recent sync results below](docs/wpf/overview.png)

Music-Sync compares one Navidrome playlist with your local Apple Music library. For missing songs, it copies the original FLACs from your SMB share and converts them to **16-bit / 44.1 kHz ALAC** in a temporary workspace. It verifies each copy in Apple Music’s Media folder before marking the song complete and cleaning up temporary files.

**Imports are append-only.** Removing a song from the playlist leaves it in Apple Music. Changing the source FLAC leaves the confirmed copy untouched.

## Windows desktop

Run **Music-Sync-Setup.exe**, then open **Music-Sync** from Start. The installer includes .NET, FFmpeg and ffprobe. You don’t need Python or PowerShell.

> [!IMPORTANT]
> Back up your music and sync state, then start with a small playlist. Read the [AI disclaimer](#ai-disclaimer) before your first import.

1. **Choose a playlist.** In **Settings → Server**, enter your Navidrome URL and a dedicated, non-admin account. Select **Load playlists** and choose your playlist.
2. **Connect the folders.** In Apple Music, enable **Copy files to Media folder when adding to library**. In Music-Sync’s **Folders** settings, select your shared FLAC folder and use **Find folders** to locate Apple Music’s Media and automatic import folders. Check and save your settings.
3. **Preview the changes.** Select **Preview** to see what’s missing without changing your music. Open **Review** to compare uncertain matches. Skip any recording you’re unsure about.
4. **Import the songs.** Select **Sync now** and type `IMPORT` when prompted to approve the first import. If songs remain pending, try **Review → Check matches again** before importing anything manually.
5. **Sync your iPod manually.** Open **Apple Devices**, check your music selection and available space, then press **Sync**.

## Review and schedule

| Review matches | Schedule imports |
| --- | --- |
| ![Review highlighting a deluxe edition with a different album name](docs/wpf/review.png) | ![Schedule set to run every 12 hours starting at 9 AM](docs/wpf/schedule.png) |
| Compare album editions, track numbers and durations before confirming a match. | Pick a start time and interval. Scheduled imports run while you’re signed in, even if you quit the app. |

Both scheduled runs and **Sync now** finish verification as soon as every submitted song has a unique match. Music-Sync closes Apple Music only if it opened the app and the run succeeded. If anything needs attention, Apple Music stays open.

## Guides and support

- [Setup and import recovery](native/README.md#set-up-the-app) covers path mapping, pending songs and manual imports.
- [Scheduling and migration](native/README.md#scheduling-and-upgrades) explains how to switch from an older installation.
- [Automatic updates](native/README.md#automatic-updates) are available in installed versions 1.2.0 and later. The app checks for signed releases at startup and daily, then updates when idle in the tray. Manage checks under **Help → Updates**.
- [Build and test](native/README.md#build-and-test) covers development and packaging. For portable use, keep the `ffmpeg` folder beside the executable.

Music-Sync began with a Tidal → SoulSync → Navidrome setup for an iPod touch. It reads from Navidrome and leaves Tidal and SoulSync to manage the upstream library.

<details>
<summary>Archived instructions for the discontinued Python and PowerShell apps</summary>

## Legacy requirements

- **Windows with PowerShell 7.0 or later** (`pwsh.exe`). Windows PowerShell 5.1 is rejected before any workflow work begins.
- **FFmpeg and ffprobe**, available on `PATH` or configured with full executable paths.
- **Apple Music for Windows**, with **Copy files to Media folder when adding to library** enabled, and its existing automatic-import folder.
- **Apple Devices** and a working manual iPod sync setup for the final transfer.
- An accessible **SMB FLAC library**, such as a mapped `M:` drive.
- A dedicated, non-admin **Navidrome account** with password authentication and access to the intended playlist and library.

Run under your regular Windows account so Apple Music and mapped drives are available. No external converter script or extra PowerShell module is required; processing uses PowerShell 7's bundled ThreadJob module. Development tests have used PowerShell 7.6.

## Legacy Python desktop app

The Python window shows your playlist, current sync stage, last result, and automatic schedule. It uses the same PowerShell 7 engine, protected configuration, and sync state as the terminal. Install Windows Python 3.10 or later with Tk support alongside the requirements above. From this checkout, run:

```powershell
py -3 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\pythonw.exe .\Music-Sync.pyw
```

Open **Settings** to configure the playlist or edit an existing configuration. Complete the first live import in the guided workflow to verify Apple Music's copy behavior. If a sync needs a decision, open the guided workflow from the desktop to review matches or recover a pending import. To use another configuration, append `--config "C:\path\to\config.json"` to the launch command.

**Sync now** runs in the background. The window shows the active stage and song counts as the worker scans the managed library. Closing the window keeps the icon in the Windows notification area. Hover over it for current progress or the next scheduled run. **Quit** removes the icon and lets an active worker finish.

Under **Automatic sync**, enter an interval of 1–744 whole hours and a local start time. Saving the schedule lets Windows run the worker while you are signed in, even after you quit the desktop app. **Pause schedule** stops future runs. To bring the icon back automatically after signing in, enable the start-in-tray option. Opening the launcher again brings the resident window forward. Keep the checkout and its virtual environment in place while either option is enabled. The final iPod transfer remains manual in Apple Devices.

## Legacy quick start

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

If automatic import stalls, Start or Sync prepares readable copies under `Paths.Workspace/manual-import`, outside Apple Music's Media folder. Drag only the listed files from there into Apple Music, then type **`DONE`** in Music-Sync. Apple Music must copy them into its configured Media folder. Verification checks changed files against the run's existing index; it does not repeat the full library scan. Press Enter to leave the files pending. See [Apple's file-import guide](https://support.apple.com/en-gb/guide/music-windows/mus3081/windows).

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
| Import wait | Up to 240 seconds per batch on Windows desktop, fixed in legacy PowerShell. Configurable from 180–300 seconds |
| Duration matching tolerance | 2 seconds |
| Copy / transcode workers | 1 / 2; transcode workers support 1–8 |
| Media scan workers | 4; adjustable from 1–8 in Edit config → Advanced |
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

## Existing music and import verification

Each run captures the playlist once and uses that snapshot throughout matching, review, and import. Repeated playlist entries are processed once per Navidrome ID. Only tracks in the current playlist are eligible for new work; earlier pending submissions are still checked even if they have left it. Previously confirmed tracks in the playlist are checked against the complete managed-media scan. If a destination file has disappeared, another matching file is reconciled first; otherwise the track becomes eligible for restoration. Ambiguous matches and remaining import-folder files block automatic restoration.

The managed-media scan excludes the import folder. Matching uses artist, album, title, and duration, with Unicode NFC normalization, whitespace cleanup, and case-insensitive tags by default. Ordered artist lists separated by semicolons or commas are normalized consistently. Conflicting available track/disc numbers or numeric filename prefixes reject a candidate; both `16 - Song` and `1-16 Song` numbering are understood. Apple-renamed text filenames do not have to match exactly.

Media probing runs across `Processing.ScanWorkers` workers (default 4, including older configurations without this setting). Folder traversal still excludes the import tree and reparse points. Failed probes or missing worker results make the index incomplete and block import decisions. Use one worker if parallel reads overload a slow drive.

Missing identifying metadata, multiple plausible files, or matching titles/durations with different artist/album tags require review. Review shows candidate metadata and paths; accept a candidate only if it is the same recording. Skipped or unresolved cases remain blocked while safe tracks proceed. Unreadable audio or reparse points make a managed-media index incomplete and block reconciliation/import.

For a submitted track, positive confirmation requires exactly one plausible managed-media match. A unique SHA-256 match to the validated submitted ALAC can also establish its managed copy when API artist/album labels differ. Multiple identical managed copies remain ambiguous. **A file disappearing from the import folder is not proof of import.**

Submitted ALACs use the source filename with an `.m4a` extension and preserve folders relative to `Source.Root`, including artist, album, and disc folders. For example, `Artist/Album/Disc 2/01 - Song.flac` becomes `Artist/Album/Disc 2/01 - Song.m4a` inside the import folder. Existing names are never overwritten; collisions get a readable suffix such as ` (2)`. The manual fallback prepares named copies outside managed media, including for submissions from older runs. Apple Music controls the final organization of its managed copies.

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

## Exclude failed tracks

Choose **E — Excluded tracks** in the main menu to view the saved skip list. The submenu lets you add failed tracks, restore selected tracks, or restore all tracks. Select songs by their displayed numbers, separated by commas or spaces (for example `1,3`); **A** selects all and Enter goes back. Changes save immediately.

At the end of an interactive Start or Sync run, you can also select failed tracks to exclude before the final summary. Excluded tracks are skipped during future previews, copying, conversion and submission, until you restore them. Their failure reasons and recovery files remain available. Restoring a track makes it eligible for the next run; it does not start an import immediately.

Exclusions are saved by Navidrome track ID in the configured state file and apply across playlists using that state. They do not delete songs or files. Outstanding imports retain their verification/recovery flow and cannot be added to this skip list. DryRun remains read-only; only failures saved by Start or Sync are available in the submenu.

## Read the run summary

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

Check `AlreadyConfirmed` as well as `Reconciled`; earlier confirmations with existing destination files are skipped rather than counted as new matches. Confirm the active media root and inspect a track's real file location in Apple Music. Different album editions or artist credits may need terminal review. Files elsewhere and cloud-only tracks are not covered by the configured folder scan.

### Songs deleted from Apple Music

If you also deleted their managed-media files, run `DryRun` to preview restoration. Tracks still in the Navidrome playlist appear under `MissingConfirmed` and, if no other match or pending import exists and their sources are available, `Selected`. Run Start to restore them. The preview leaves saved state unchanged; there is no need to delete the manifest. Removing only Apple Music's library entry while keeping the file cannot be detected by the filesystem scan.

### Decoded duration differs from the source header

The FLAC's declared duration and fully decoded audio disagree. A matching copy hash only proves that the SMB copy matches the source bytes; it cannot prove the source is complete. Play and seek through the original, inspect or replace it with a complete file, then rerun. The rejected copy is retained for inspection and recopied on retry. Do not delete state to bypass validation.

### Import still pending or workspace retained

The batch waits once, four minutes by default. Press **Enter** during this wait to skip the remaining time and verify imports immediately. If intact submitted files remain without a managed match, Start and Sync pause for manual import and show their names and folders. Import only the listed files in Apple Music, wait for them to appear, and type `DONE` to verify. If verification still finds them pending, you can check again or press Enter to stop. Resuming with Start or Sync offers those existing submissions without another automatic-import wait or resubmission. Missing, changed, or ambiguous files remain unresolved for investigation. Retained workspace files are recovery evidence, not a reason to erase the journal.

Manual imports must come from the displayed workspace folder, outside Media. Importing directly from the automatic-import folder can leave Apple Music referencing files inside the excluded folder, so the managed-copy scan cannot confirm them. Import verification watches managed-media changes and probes only changed files and newly moved directories, reusing the initial index. If change tracking overflows, verification stops and asks for a fresh Start rather than reporting success from incomplete evidence.

If you deleted previously unconfirmed songs and their submission files are gone, Start/Sync offers `RESTORE` for current-playlist tracks with intact retained outputs and no matching candidates. This explicit choice preserves the old submission in the journal and permits a new handoff. Enter leaves them unresolved. Uncertain handoffs are never silently retried.

### Album tile has no artwork

Check an imported song's Properties → Artwork in Apple Music. If the cover appears there, it survived import even if the album tile is blank. Conversions embed JPEG artwork at quality 2, matching `alac-library-tools`; tests verify that additional metadata preserves the cover bytes. Album thumbnails are managed by Apple Music and are not validated by the filesystem scan.

### Not enough disk space

Storage checks include source copies, the actual 16-bit/44.1 kHz target, metadata/artwork overhead, destination copies, and the configured reserve. Needs are combined when workspace and destination share a volume; separate destination volumes are checked too. Change **Edit config → Advanced → Temporary workspace** if needed, keeping the directory trees separate.

## Integrity, recovery, and privacy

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

The test suites do not contact your Navidrome server, launch Apple Music, or touch your configured real library. Windows CI now runs only the native build and tests. Automated fixtures do not establish compatibility with every SMB mapping, server configuration, Apple Music version, shortcut installation, or device; those integrations need validation on the target machine.

Project references:

- [SETUP.md](SETUP.md) — step-by-step preparation and configuration.
- [Music-Sync.Config.example.json](Music-Sync.Config.example.json) — settings, examples, and defaults.
- [Original specification](navidrome-apple-music-ipod-sync-spec.md) — preserved requirements history; its pre-implementation status and older configuration wording are historical. This README and current code describe the implemented behavior.
- [Navidrome Subsonic API documentation](https://www.navidrome.org/docs/developers/subsonic-api/), [Subsonic authentication](https://www.subsonic.org/pages/api.jsp), and [FFmpeg resampling documentation](https://ffmpeg.org/ffmpeg-filters.html#aresample-1).

</details>

## AI disclaimer

Music-Sync was developed with substantial assistance from **OpenAI Codex and ChatGPT**, including code, tests, debugging, and documentation. AI-assisted work can contain errors, incorrect assumptions, or missed edge cases. Passing tests and successful imports on one setup do not guarantee correct behavior on another.

Review the code and configuration, keep backups of your music and sync state, and begin with a small playlist and a dry run before approving real imports. Use the project at your own risk; it is provided as-is, without a guarantee against data loss, duplicate imports, or compatibility problems. AI assistance describes how the project was built: the workflow does not require an AI service at runtime.
