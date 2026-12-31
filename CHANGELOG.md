# Changelog

## 1.8.0 (2026-12-31)

- In **Sources → Albums** or **Artists**, search Navidrome and select one or more results. Every sync checks for new songs and releases. Artist selections include guest appearances credited by Navidrome.
- **Count removals** is on by default. Turn it off for any album or artist to keep earlier selections. A song stays synced while another source needs it.
- Review imports that lose their last source in the **Purge bin**. View by song, album or artist, then save your choices as individual songs or confirm removal from Apple Music. Scheduled runs never delete library songs. Pre-existing matches and Navidrome originals stay in place.

## 1.7.3 (2026-12-29)

- Fixed a source lookup failure when a FLAC filename has an outdated track or disc number. Music-Sync now uses the embedded number when it matches Navidrome and the file size matches. Choose **Review → Check matches again**, then **Sync now** to retry the playlist.

## 1.7.2 (2026-12-26)

- Music-Sync skips the Linux recovery folder `lost+found` at the source root when searching across artist folders. This prevents a network error on Samba shares. Retry affected songs with **Review → Check matches again**.

## 1.7.1 (2026-12-26)

- Music-Sync can now find FLAC originals when Navidrome generates names with colons or lists a track under a different artist folder, including compilations. Music-Sync checks the artist folder first and only searches other folders if it finds no match. Multiple matches still require review. Use **Review → Check matches again** to retry.

## 1.7.0 (2026-12-24)

- In **Schedule**, turn on **Game Mode** and select **Save schedule** to delay automatic syncs until Windows detects that your PC is idle. The overview and tray show “when idle” beside the scheduled time.
- **Sync now** still starts immediately. If you return during a sync, it continues to completion. Game Mode is off by default.

## 1.6.1 (2026-12-24)

- Changing the order in Navidrome no longer removes and re-adds songs. Sync keeps the Apple Music order, appends missing songs and accounts for repeated tracks.
- For small updates, sync checks that additions arrived before removing entries. It skips removals if any source songs are unverified.
- When 10 or more entries need removal, sync rebuilds the playlist in one operation. It verifies the replacement before deleting the old playlist. Library songs stay in place. If you sync selected playlists in Apple Devices, select the replacement there.

## 1.6.0 (2026-12-23)

- Choose multiple Navidrome playlists in Sources. Each playlist can maintain its own Apple Music playlist with an optional custom name.
- Search Navidrome and save individual songs without a playlist. The next scheduled or manual sync checks all selections together and imports each song ID once.
- Browse local Apple Music files in Library, including songs added outside Music-Sync. See when a file was last present and which songs are missing. Removing the last source keeps the file and stops automatic restoration.
- A playlist that fails to load keeps its previous contents while other sources sync. Check History for details. Existing playlist settings, links and import history carry over.

## 1.5.2 (2026-12-23)

- Playlist sync now checks Apple Music even when all songs are already in your library and the Navidrome order is unchanged.
- If you deleted the linked playlist, the next sync recreates it using the Navidrome name and verified songs. A different playlist with the same name still blocks the import. Select the replacement in Apple Devices if you sync selected playlists.
- Fixed intermittent failures on back-to-back syncs and stale track counts after removing songs from large playlists.

## 1.5.1 (2026-12-22)

- Playlist sync now opens Apple Music in a normal window so the Library menu is available. Song-only imports still start minimized.
- Fixed verification of numbered tracks and large playlists. Music-Sync loads off-screen entries before comparing them and stops if it cannot read a row.
- The managed playlist now uses the Navidrome name without a Music-Sync prefix or random suffix. The next sync renames an existing linked playlist in place. If another playlist has that name, Music-Sync reports a conflict and leaves it alone.

## 1.5.0 (2026-12-22)

- Enable experimental playlist sync under **Settings → Folders → Apple Music**. It defaults to off. Manual and scheduled syncs can maintain a dedicated Apple Music playlist in Navidrome order, including repeated tracks. Removals keep your library songs.
- Only verified tracks are included. Missing songs join in their original positions once verified. Unchanged playlists skip the import.
- This uses Windows UI Automation with idle Apple Music in English on an unlocked desktop. The window may appear, the playback queue changes, and music can play briefly before Music-Sync pauses it. Check History for incomplete updates before syncing in Apple Devices.

## 1.4.1 (2026-12-16)

- Music-Sync starts Apple Music minimized for imports. If Apple Music is already open, its window stays as you left it.

## 1.4.0 (2026-12-13)

### Download FLACs directly from Navidrome

- Choose **Navidrome (Subsonic)** under **Settings → Folders → Download mode** to sync without mounting an SMB share. **SMB or local folder** stays selected by default. Switching back restores your folder and path prefix.
- In Navidrome mode, **Check setup** tests download access on one track. **Preview** checks playlist metadata without downloading audio. Sync downloads missing FLACs and verifies their size before conversion.
- Direct downloads require a server account with download permission and a reported file size for each FLAC. If a transfer times out, increase **Settings → Server → Connection options → Request timeout**.

## Project support (2026-12-13)

The Python desktop app and PowerShell CLI are discontinued. [Move to the supported Windows app](README.md#windows-desktop) to continue receiving updates.

## 1.3.0 (2026-12-13)

### Faster Apple Music imports

- Scheduled syncs and **Sync now** check for managed copies as they arrive. Verification finishes as soon as all submitted songs match. You can see how many songs have matched while Apple Music works.
- The existing wait setting is now a maximum, with a default of four minutes. **Verify now** still runs a final check immediately.
- After a successful sync, Music-Sync asks Apple Music to close only if it launched the app. Apple Music stays open if it was already running or if any tracks need attention.

## 1.2.1 (2026-12-12)

### Smoother navigation and sync notifications

- Starting a sync from the tray no longer repeats the previous run’s notification while the worker starts.
- Mouse-wheel scrolling now animates the page without recalculating its layout on every frame.
- Pages slide and fade into place as you navigate. The waveform and cover art animate occasionally while the window is active and idle. Turning off Windows animations or enabling high contrast disables these decorative effects.

## 1.2.0 (2026-12-12)

### Automatic updates for Windows

- Install **Music-Sync-Setup.exe** once to enable automatic updates. Version 1.1.0 and earlier cannot update themselves. Quit the previous tray app and wait for any sync to finish before upgrading.
- The installed app checks GitHub for stable releases on startup and daily while running. It downloads updates in the background, waits until the window is hidden in the tray and syncs have finished, then installs and reopens with the same settings file.
- Unsaved settings, schedule edits and other running Music-Sync instances defer installation. Portable copies and scheduled workers do not start updates.
- Open **Help → Updates** to check now, install a pending update or turn automatic updates off.
- The updater verifies a separate ECDSA signature and the installer’s SHA-256 checksum. The `.sig` asset is for automatic updates. Manual installation only requires the `.exe`. Windows may still warn about an unknown publisher because the installer has no Authenticode certificate.

## 1.1.0 (2026-12-12)

### Windows desktop

- Install Music-Sync for your Windows account and open it from Start. The offline x64 installer includes .NET, FFmpeg and ffprobe, along with the FFmpeg license, source and build recipes. It leaves Windows PATH unchanged.
- Set up Navidrome, load playlists and find Apple Music folders in Settings. Advanced options allow custom audio tools.
- Follow progress by song in the new C# and WPF app. The tray icon shows whether Music-Sync is ready, running, finished, needs attention or failed. Hover for progress and the next run.
- Schedule syncs at intervals of 1–744 hours while signed in. Starting the tray app at sign-in is optional.

### Matching and imports

- Preview changes, review uncertain matches, exclude failed tracks and inspect past runs. Recheck pending imports before retrying a handoff.
- Resolve Navidrome virtual paths when one original FLAC matches the reported size and metadata. Ambiguous matches stay blocked. **Review → Check matches again** retries failed mappings without importing.
- Convert to 16-bit, 44.1 kHz ALAC, preserve artwork and metadata, and verify Apple Music’s managed copy before confirming an import. The first handoff requires approval unless the journal already records a verified copy.

### Installing or upgrading

Quit the previous tray app and wait for active syncs to finish. Run **Music-Sync-Setup.exe**, then open **Music-Sync** from Start. The installer is unsigned and Windows may show a warning.

Existing JSON settings and sync history stay in place. If you used a Python or portable build, pause its schedule first and use **Schedule** to switch existing tasks and sign-in shortcuts. PowerShell settings require manual entry. Run **Preview** before resuming syncs.

Apple Music for Windows is still required. Use Apple Devices for the final manual iPod sync.
