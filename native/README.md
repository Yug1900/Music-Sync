# Music-Sync for Windows

The WPF app uses the same local Apple Music workflow as the original desktop app. The installer includes the .NET runtime, FFmpeg and ffprobe. Installation works offline and leaves Windows PATH unchanged. The native app never invokes the project’s PowerShell or Python code.

## Install on Windows

Quit the tray app and let any workers finish. Download and run [Music-Sync-Setup.exe](https://github.com/Yug1900/Music-Sync/releases/latest/download/Music-Sync-Setup.exe) to install for the current account. The installer puts the application in `%LOCALAPPDATA%\Programs\Music-Sync`, adds a Start menu entry and offers a desktop shortcut. Neither shortcut starts a sync. Run the installer again to upgrade in place.

Windows **Settings → Apps → Installed apps → Music-Sync → Uninstall** removes the program, its installer shortcuts and matching scheduled tasks and sign-in shortcuts targeting the installed copy. Your settings, saved credentials, journal and reports remain in place. The app does not move a portable installation or change its launch targets automatically.

### Automatic updates

Install version 1.2.0 or newer once to enable automatic updates. Open **Help → Updates** for the current version, a manual check or the option to disable automatic updates. Disabling updates applies to the Windows account. The installed desktop app contacts GitHub anonymously on startup and once a day while running. If a check fails, it retries after an hour. Portable builds and worker processes skip these checks.

Only newer stable releases tagged `vMAJOR.MINOR.PATCH` are eligible. Music-Sync verifies the signature over the version and SHA-256 digest, checks the download and checks it again immediately before running Setup. The signing key is independent of GitHub access. New versions install when the app is hidden in the tray, syncs have finished and there are no unsaved settings or schedule edits. The app reopens with the same configuration. You can also restart from Help. If installation is interrupted, run the latest installer manually.

### Audio tools

Music-Sync uses the bundled FFmpeg and ffprobe by default, including for scheduled runs. A custom path in **Settings → Advanced → Audio tools** takes priority. Click **Use default tools** and save to switch back. If a bundled executable is missing, the default name falls back to PATH.

The installed `ffmpeg` folder contains the separate command-line tools, shared libraries, notices, license texts, FFmpeg source and build recipes. See [FFmpeg-NOTICE.txt](FFmpeg-NOTICE.txt) for version and build details.

## Set up the app

1. Open Music-Sync from Start. If you use the portable version instead, keep the executable in a stable location for scheduled runs.
2. The app uses `%LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json` by default. To launch with a different file, pass `--config "C:\path\to\settings.json"`. The first run opens Settings. Older script-based settings require manual entry. The app never executes a settings script.
3. In **Settings → Server**, enter the server and account. **Load playlists** checks the connection and opens the playlist dropdown. You can also type the exact name. **Connection options** contains the supported password token mode, HTTP opt-in and timeout. In **Folders**, choose the drive or folder containing your originals. Use **Server path mapping** if a prefix needs to be removed. **Find folders** checks your chosen media folder or the default Apple Music location under Music for an existing automatic import folder. For other layouts, use **Browse**. Tools, storage, processing, matching and the current settings file are under **Advanced**. In Apple Music, enable **Copy files to Media folder when adding to library** and confirm that choice here. Check setup and save. The JSON password is protected by Windows file permissions and remains readable to your account.
4. Start with **Preview**. It reads the playlist, compares local managed files and checks missing originals. It writes a report and desktop status while leaving the journal and audio untouched. **Review → Check matches again** saves matches without submitting files. Review ambiguous recordings, skip uncertain ones and use **History** to inspect reports.
5. **Sync now** prepares eligible FLACs and submits verified ALACs. The first live handoff requires typing `IMPORT` unless this journal already proves Apple Music’s copy behavior. An unattended worker never supplies that approval. A confirmed managed copy is the success criterion. The last step is still a manual sync in Apple Devices.
6. If a handoff is pending, start with **Check matches again**. For an intact pending file, **Prepare manual copy** reveals a separate copy to drag into Apple Music. Recheck afterwards. Only use **Restore deleted submission** and type `RESTORE` when certain the library copy was deleted. Changing files or discarding the journal can cause duplicates.

If Navidrome returns a relative, tag-based path instead of the physical filename, Music-Sync can look under the corresponding artist folder. It requires the server's byte count and one FLAC matching the title, artist, album, duration and available numbering. Missing or ambiguous matches stay blocked. **Review → Check matches again** retries failed source mappings without importing.

## Scheduling and upgrades

Scheduled runs and **Sync now** check changed files as Apple Music imports them. Verification finishes once every submitted track has a unique managed match. **Settings → Advanced → Maximum import wait** sets the fallback limit (240 seconds by default). **Verify now** still requests a final check immediately. If any imports remain pending, Music-Sync keeps the recovery files and leaves Apple Music open. After a successful sync it requests a normal close only for the Apple Music instance it launched.

The tray shows a gray waveform when ready, a blue arrow during a run, a green check after success, an amber exclamation mark for attention, or a red cross after failure. Hover for progress or right-click for status and the schedule.

The worker runs under the signed-in user. Schedules use Windows Task Scheduler, an interval of 1–744 hours, and local time. **Start in the tray at sign-in** is independent of the schedule. Closing keeps an available tray icon. Quit leaves independent workers running. Interactive first-import approval and previews finish within the desktop process.

A different Git checkout still shares the user’s data. Before switching a live profile, pause its old task, close the old tray app, wait for outstanding work, and back up the protected JSON, state and recovery files. Compare previews against the old version. Use the explicit switch buttons in **Schedule** to adopt an existing task or sign-in shortcut from the Python app or another copy of Music-Sync.exe. The app backs up their definitions under that configuration’s desktop status folder. Resume the task only after checking the target executable and first run. For rollback, close the new app and restore the old launch targets. Keep the latest journal with all handoff evidence.

The Python desktop app and PowerShell CLI are discontinued. Their source remains available for reference. Local Windows tests cover generated media, loopback Navidrome and a simulated managed-folder consumer. A real import, locked-session operation and switching a live schedule still need verification on the destination machine.

## Build and test

Use the .NET 10 SDK on Windows. The first bundled publish downloads pinned archives and verifies their SHA-256 hashes. From the repository root run

```text
dotnet build native/MusicSync.slnx -c Release
dotnet publish native/Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:BundleFFmpeg=true -o dist
dotnet msbuild native/FFmpeg.proj -p:ToolsDir=Tests/bin/Release/net10.0-windows/ffmpeg
dotnet run --project native/Tests -c Release --no-build
```

Build the installer with Inno Setup 6.7.3 on Windows after publishing. Run `ISCC.exe native\Music-Sync.iss` from the repository root. The output is `dist\Music-Sync-Setup.exe`. For a portable copy, keep `dist\Music-Sync.exe` and `dist\ffmpeg` together. The desktop and scheduled worker share one executable and the same state lock. Use isolated configuration, journal, reports, workspace, local test audio and dummy Apple folders for development.

## Publish a signed update

Bump the desktop version, build the installer and test it. From the repository root on the release machine run

```text
dotnet run --file native/SignRelease.cs -- dist/Music-Sync-Setup.exe
```

The signing utility uses the existing Windows user ECDSA key named `Music-Sync Update Signing 1`. It checks the public key against the pinned release key. Keep the private key outside the repository and release assets. Losing that key requires a manual upgrade to establish a new trusted key.

Create a draft GitHub release with a tag matching the printed version, prefixed by `v`. Upload both `Music-Sync-Setup.exe` and `Music-Sync-Setup.exe.sig` without renaming them. Verify the uploaded installer digest against the signing output, then publish as the latest stable release. The signature is for Music-Sync’s updater and does not provide Windows Authenticode signing.
