# Legacy PowerShell setup

> [!NOTE]
> Python and PowerShell support has ended. Use the [Windows guide](native/README.md) for new installations.

[Server](#navidrome) · [Paths](#map-the-flac-library) · [Import](#apple-music) · [Settings](#editing-json-later)

Use **PowerShell 7**, FFmpeg and ffprobe under your regular Windows account. From the project folder, run `./Music-Sync.ps1` and choose **S — Start**. The wizard reuses saved values.

## Navidrome

| Prompt | Enter |
| --- | --- |
| Server | The base URL, including any subfolder, such as `https://music.example.net`. |
| Account | A dedicated non-admin user with a password and [library access](https://www.navidrome.org/docs/usage/features/multi-library/). Web-only SSO won’t work. |
| Playlist | One unique name, matching case and spaces. Sign in as the sync user to check visibility. |

Windows file permissions protect the JSON file. The password remains readable to your account. Keep it out of Git.

## Map the FLAC library

1. [Map the SMB share](https://support.microsoft.com/en-gb/windows/experience/connectivity-networking/file-sharing-over-a-network-in-windows) in File Explorer using your Windows share credentials.
2. Open a known FLAC. Enter its library root in the wizard, for example `M:\Music`.
3. Match the prefix to a real Navidrome path.

| Navidrome returns | Prefix | Windows opens |
| --- | --- | --- |
| `Artist/Album/01.flac` | Empty | `M:\Music\Artist\Album\01.flac` |
| `/music/Artist/Album/01.flac` | `/music/` | `M:\Music\Artist\Album\01.flac` |

<details>
<summary>Wrong filename or prefix mismatch?</summary>

1. Run `./Music-Sync.ps1 DryRun -Verbose` to register the player and inspect the API path.
2. Under **Navidrome → Players**, find **Music-Sync** for the sync account. Enable **Report real path** to get physical filenames.
3. Repeat the dry run. Compare the returned path with File Explorer.
4. Under **Edit config → Essentials**, correct `Source.ApiPathPrefix`. Use `/clear` for a relative path. Repeat the dry run to verify.

[Navidrome 0.64.2 path handling](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/server/subsonic/helpers.go) · [Player settings](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/ui/src/player/PlayerEdit.jsx)

</details>

## Apple Music

1. Open [Settings → Files](https://support.apple.com/en-ca/guide/music-windows/mus0f5accea/windows). Copy the active Media folder path into the wizard.
2. Select its existing **Automatically Add to Apple Music** or **Automatically Add to Music** subfolder.
3. Enable **Copy files to Media folder when adding to library**. Confirm with `y` in the wizard.
4. Review the preview report and uncertain matches. Type `IMPORT` to approve the first live import or press Enter to stop.
5. After verification, check capacity and music selections in **Apple Devices**. Press **Sync** manually.

If automatic launch fails, open Apple Music yourself.

<details>
<summary>Apple Music hasn’t picked up the files</summary>

1. Wait for the manual import prompt. Drag only the listed files from the workspace’s `manual-import` folder into Apple Music.
2. Type `DONE` to verify or press Enter to leave the files pending.
3. Resume with **Start**. Keep the journal and recovery files. Importing directly from the watched folder can prevent verification.

</details>

## Editing JSON later

Choose **Edit config**. Use **Essentials** for accounts, playlists and folders, or **Advanced** for tools and processing.

| Keep value | Clear optional field | Save both tabs | Discard |
| --- | --- | --- | --- |
| Enter | `/clear` | **S** | **D** |

<details>
<summary>File location, JSON syntax and migration</summary>

- The default file is `%LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json`.
- Follow the [example](Music-Sync.Config.example.json). Use double quotes, `true` or `false`, and escaped paths like `"Root": "M:\\Music"`.
- Environment variables expand only in paths. Passwords stay literal.
- **Start** and **Setup** migrate supported template-style `.ps1` settings without executing or replacing the original. Enter custom values manually.

</details>
