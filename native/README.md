# Music-Sync for Windows

[Install](#install-on-windows) · [First import](#set-up-the-app) · [Fix an import](#import-recovery) · [Schedule](#scheduling-and-upgrades) · [Build](#build-and-test)

## Install on Windows

1. Quit any running copy and let its workers finish.
2. Run [Music-Sync-Setup.exe](https://github.com/Yug1900/Music-Sync/releases/latest/download/Music-Sync-Setup.exe) for your Windows account.
3. Open **Music-Sync** from Start. The first launch opens **Settings**.

The installer bundles .NET, FFmpeg and ffprobe. For a portable copy, keep `Music-Sync.exe` and the `ffmpeg` folder together at a stable path.

> [!IMPORTANT]
> Moving from Python or another installation? Pause the old task first. [Switch installations safely](#switch-installations).

## Set up the app

Back up your library and sync state. Start with one small playlist.

| Where | What to do |
| --- | --- |
| **Apple Music → Settings → Files** | Note the Media folder. Enable **Copy files to Media folder when adding to library**. |
| **Music-Sync → Settings → Server** | Enter the server URL and a dedicated non-admin login. Choose **Test connection**. |
| **Folders** | Under **Download mode**, choose **SMB or local folder** (default) or **Navidrome (Subsonic)**. Use **Find folders** or **Browse** to select the Media folder and its existing automatic import folder. |
| **Settings** | Confirm Apple Music’s copy setting, select **Check setup**, then save. |
| **Sources** | Choose **Add playlist**, or open **Individual Songs**, **Albums** or **Artists** and choose **Search Navidrome**. Select one or more results and choose **Add**. |

Navidrome mode hides the source folder and path prefix. Switch back to SMB to see your saved values. Direct downloads require download permission and a file size for each FLAC. With sources selected, **Check setup** reads the start of one FLAC. **Preview** checks metadata without downloading music. **Sync now** downloads and validates missing tracks. If large downloads time out, increase **Server → Connection options → Request timeout**.

Keep the settings file private. Windows permissions restrict access, but your account can read the password in plain text.

<details>
<summary>My server and Windows use different paths</summary>

If `/music/Artist/Song.flac` opens as `M:\Music\Artist\Song.flac`, choose `M:\Music` as the root and remove `/music/` under **Server path mapping**. Leave the prefix empty for `Artist/Song.flac`.

For tag-based paths, Music-Sync looks for one FLAC matching the server byte count, title, artist, album, duration and available numbering. Fix missing or ambiguous paths, then choose **Review → Check matches again**.

</details>

### First import

1. **Preview** compares local files and writes a report to **History**. Your audio and sync journal stay unchanged.
2. **Review** uncertain matches. Confirm only the same recording. Skip anything you’re unsure about.
3. Select **Sync now**. Type `IMPORT` when prompted. Scheduled runs cannot approve the first import.
4. Wait for a verified copy in Apple Music’s Media folder. In **Apple Devices**, check space and selections, then press **Sync** manually.

### Sources and Library

- **Add** saves the selection. The next **Sync now** or scheduled run checks all sources together. Individual songs, albums and artists work without a playlist and never create a mirror playlist.
- **Albums** follows the selected Navidrome album ID. **Artists** checks the artist’s albums, including new releases, and songs credited to that artist in Navidrome search. Guest appearances require artist ID credits. A name in the song title alone does not count.
- **Count removals** starts on for each album or artist. Turn it off when adding a selection or use **Edit** later. With it off, earlier songs stay selected by ID even if they leave the album or artist. Turning it back on uses the current membership at the next successful check. A failed or incomplete album or artist request keeps the previous membership for retry.
- When several sources share one Navidrome song ID, Music-Sync uses one import record. A matching local song can satisfy every selection. Review uncertain matches before importing. Different IDs for the same recording can still produce duplicates.
- A failed playlist request leaves its previous membership and Apple Music playlist intact. The other sources continue. See **History** for each source and retry after checking **Sources**. Removing an entry from one playlist keeps it synced while another source includes it.
- **Library** shows supported files found under the Apple Music Media folder, excluding the automatic import folder. Choose **Refresh library** to check matches without importing. **Unlinked** means no saved Navidrome match. It does not prove who added the song.
- A complete scan records first and last sightings and marks absent files **Missing**. An incomplete scan leaves the previous history intact. Cloud-only songs, files elsewhere and changes to Apple Music database entries alone are invisible to this scan.
- Removing the last source for a song stops automatic restoration. Missing songs that are still selected can be imported again after matching and verification checks.

### Purge bin

When a song loses its last source, sync or **Check sources again** puts the verified Music-Sync import in the **Purge bin**. This includes removing a source yourself. The file stays in Apple Music. Preview only reports what would happen. Pre-existing library matches stay out of the bin. If a selection needs the song again, the next check takes it out of the bin.

1. Choose **Song**, **Album** or **Artist** under **View by**. Select one or more rows. Groups include only songs in the bin. A guest track can appear under multiple artists and counts once when selected.
2. **Save as individual songs** adds the selected IDs to **Sources → Individual Songs**. If a song has disappeared from Navidrome, the local copy remains but restoring it requires the original ID to be available again.
3. To remove imports, open Apple Music in English on an unlocked desktop, leave it idle and choose **Remove from Apple Music**. Check the songs and paths, then type `REMOVE`. Removal affects library playlists and can carry over to synced devices. Navidrome originals stay in place.

Music-Sync rechecks all sources and the local copies before removal. Unavailable sources, ambiguous matches, a changed file or a returning selection block removal. A temporary playlist can replace the playback queue and briefly play audio. Music-Sync asks Apple Music to move files to the Recycle Bin when prompted. If the operation stops, inspect Apple Music for unfinished prompts or a temporary **Music-Sync purge** playlist before trying again. Remaining imports stay in the bin.

### Optional playlist sync

In **Sources → Playlists**, choose **Edit** and enable **Auto-add playlist to Apple Music** for each playlist you want to mirror. New playlists default to library only. If your launch target is blank, use **Settings → Advanced → Apple Music startup and verification → Find Apple Music**. Both manual and scheduled syncs can update playlists. Preview and rechecking matches leave them alone.

- Leave **Apple Music name** blank to follow the Navidrome name or enter a custom name. The app adjusts names for Windows and limits them to 80 characters. A name change updates the existing link. If a name is taken, choose another name in Sources. The conflicting playlist stays untouched. Keep personal extras in their own playlist.
- New playlists start in Navidrome order. Later syncs keep the Apple Music order and append missing songs in source order, including repeats. A reorder alone changes nothing. If any entries are unverified, sync defers removals. Library songs stay in place.
- For 10 or more removals, Music-Sync imports the full updated playlist under a temporary name, verifies it, deletes the old playlist and restores the name. If you sync selected playlists in Apple Devices, select the replacement. An explicitly empty source clears the entries or, for 10 or more removals, deletes the playlist until songs return.
- The Windows automation needs an unlocked desktop, idle Apple Music in English, and the regular playlist view. Apple Music can come to the foreground. Import replaces the playback queue and can be audible briefly before Music-Sync pauses it.
- Each sync checks the playlist in Apple Music. Matching entries need no import. If you delete the playlist, Music-Sync recreates it on the next sync with available songs. Select the replacement in Apple Devices if you sync selected playlists. Avoid renaming the managed playlist. A failed update can leave a partial playlist. Check **History** and let the next sync retry before syncing your iPod. Turning this option off leaves the playlist and library in place.

## Import recovery

Start with **Review → Check matches again**. This saves matches without submitting music.

| If you see… | Next step |
| --- | --- |
| Apple Music is still importing | Wait for verification or select **Verify now**. The default limit is 240 seconds under **Settings → Advanced → Maximum import wait**. |
| A pending file is intact | Select **Prepare manual copy**. Drag only that copy into Apple Music, then check matches again. |
| A submission is missing | Check your library first. Use **Restore deleted submission** and type `RESTORE` only if you’re certain the library copy was deleted. |
| You’re unsure | Leave the track pending. Keep the journal and recovery files to avoid duplicate imports. |

Music-Sync leaves Apple Music open for unresolved imports. After success, it closes Apple Music only if it launched it.

## Scheduling and upgrades

Upgrades keep your previous playlist, Auto-add choice, library matches, pending imports, exclusions and Apple Music links. If the old name is ambiguous, choose the correct playlist in **Sources**. When upgrading the journal and converting old source settings, Music-Sync keeps the previous files with a `.v1.bak` suffix. Keep these private. Library history uses `.library.json` next to the journal. Keep the same configuration path to retain your schedule.

In **Schedule**, choose one local start time for all sources and an interval of **1–744 hours**. Save the schedule after your first verified import.

To avoid interruptions while playing, check **Game Mode** and select **Save schedule**. If your PC is busy at the scheduled time, Windows Task Scheduler waits until it detects that the PC is idle, even with Music-Sync closed. The overview and tray show the next scheduled time, which can advance while a sync is waiting. **Sync now** still starts immediately. A sync in progress continues if you return. Game Mode is off by default.

- **Close** hides the window in the tray. Hover over the icon for progress.
- **Quit** ends the tray session. Independent workers continue, and Windows runs scheduled imports while you’re signed in.
- **Start in the tray at sign-in** controls the icon separately from the schedule.

### Switch installations

<details>
<summary>Move a schedule from Python or another copy</summary>

Even separate checkouts share your Windows account’s data.

1. Pause the old task, close the tray app and wait for workers to finish.
2. Back up the settings, journal and recovery files. Compare **Preview** results in both versions.
3. In **Schedule**, switch the existing task and sign-in shortcut to the new executable. Check the target and first run before resuming.
4. To roll back, close the new app and restore the old launch targets from the desktop status folder. **Keep the latest journal** so recent imports stay recorded.

</details>

### Automatic updates

Installed versions 1.2.0 and later check GitHub on startup and daily. Signed stable releases install while the app is idle in the tray with no unsaved edits. Use **Help → Updates** to check now or disable updates.

Portable builds and workers skip update checks. If an update stops midway, rerun the installer.

<details>
<summary>Settings, audio tools and uninstall</summary>

| Task | Location |
| --- | --- |
| Open the default settings file | `%LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json` |
| Select another file | `Music-Sync.exe --config "C:\path\to\settings.json"`. Enter old script settings manually. |
| Reset FFmpeg and ffprobe | **Settings → Advanced → Audio tools → Use default tools**, then save. Custom paths take priority. Missing bundled tools fall back to PATH. See [FFmpeg notices](FFmpeg-NOTICE.txt). |
| Find the installed app | `%LOCALAPPDATA%\Programs\Music-Sync` |
| Uninstall | **Windows Settings → Apps → Installed apps → Music-Sync → Uninstall**. Matching tasks and shortcuts are removed. Settings, credentials, journal and reports remain. |

</details>

## Build and test

<details>
<summary>Build commands, tests and packaging</summary>

Use Windows and the **.NET 10 SDK**. Keep test settings, journal, reports, workspace, audio and dummy Apple folders separate from live data.

Run from the repository root. The first bundled publish downloads pinned archives and verifies SHA-256 hashes.

```text
dotnet build native/MusicSync.slnx -c Release
dotnet publish native/Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:BundleFFmpeg=true -o dist
dotnet msbuild native/FFmpeg.proj -p:ToolsDir=Tests/bin/Release/net10.0-windows/ffmpeg
dotnet run --project native/Tests -c Release --no-build
```

For the installer, run `ISCC.exe native\Music-Sync.iss` with **Inno Setup 6.7.3** after publishing. The output is `dist\Music-Sync-Setup.exe`.

Tests use generated audio, a loopback server and simulated imports. Check real imports, locked sessions and schedule migration on the target machine.

</details>

## Publish a signed update

<details>
<summary>Release checklist and signing key</summary>

1. Bump the desktop version. Build and test the installer.
2. On the release machine, run the signing command from the repository root.

```text
dotnet run --file native/SignRelease.cs -- dist/Music-Sync-Setup.exe
```

3. Draft a GitHub release tagged with the printed version, prefixed with `v`.
4. Upload `Music-Sync-Setup.exe` and `Music-Sync-Setup.exe.sig` unchanged. Verify the uploaded installer digest against the signing output, then publish as the latest stable release.

The updater verifies the version and SHA-256 digest using the signature. Windows Authenticode signing is separate.

> [!WARNING]
> Protect the release user’s ECDSA key `Music-Sync Update Signing 1`. Keep it out of Git and release assets. Losing it requires a manual upgrade to establish a new key.

</details>
