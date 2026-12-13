# Legacy PowerShell setup

> **Discontinued.** For the supported Windows app, follow the [setup guide](native/README.md#set-up-the-app). If you already use Python or PowerShell, [migrate your existing configuration](README.md#moving-from-python-or-powershell). The instructions below are historical.

Run `./Music-Sync.ps1` in PowerShell 7 and choose **S — Start**. The wizard explains each missing setting before asking for it. You can leave the terminal open while following these steps in Navidrome, File Explorer and Apple Music. Existing values are reused; you do not repeat completed steps.

## 1. Open Navidrome

Open your server in a browser and confirm you can reach its login page. Enter the server's base address when prompted, including any configured subfolder. For example, `https://music.example.net` is a server address; a playlist page or public share link is not.

## 2. Create and test a dedicated user

1. Sign in with your Navidrome administrator account.
2. Open **Users** in the administration area. The exact navigation labels depend on the installed version.
3. Create a normal account, for example `ipod-sync`, and give it a password. Leave administrator access disabled.
4. If your installation has library access choices, grant this user access to the library containing the intended tracks. Navidrome supports per-user library access. [Navidrome library access documentation](https://www.navidrome.org/docs/usage/features/multi-library/).
5. Sign out and sign in as the new user. Confirm that the password works and that the account can browse the required music.
6. Enter this account's username and password in Music-Sync. Use the dedicated account's password, rather than your Windows password, Apple password, or an administrator credential.

Password entry is hidden. It is stored as readable JSON in an account-restricted local file, as required by this workflow. The wizard never prints it or adds it to reports. This implementation uses Navidrome's Subsonic token/password login; a web-only SSO login is not a substitute.

## 3. Prepare the playlist

Stay signed in as the sync account. Create the intended playlist under that account and add your tracks, or confirm that your existing target playlist is visible and accessible to it. A private playlist owned by another account may not be available.

Enter the exact playlist name, including case and spaces. Make sure only one accessible playlist uses that name. The workflow stops if the name is missing or ambiguous.

## 4. Map and identify the FLAC library

Open **File Explorer > This PC** and open your `M:` music drive. If it is not mapped, use **Map network drive**, select `M:`, and enter your real SMB share address, for example `\\NAS\Music`. Use Windows to enter the share credentials and reconnect options. [Microsoft's network-drive instructions](https://support.microsoft.com/en-gb/windows/experience/connectivity-networking/file-sharing-over-a-network-in-windows).

Open a known FLAC file to verify access. Copy the library folder's address into the root prompt, for example `M:\Music`. Select a folder containing your music, rather than a single file. The SMB login and Navidrome sync account are separate.

Navidrome can return synthesized paths based on tags instead of actual filenames. In the Navidrome administration area, open **Players**, find the entry with client **Music-Sync** and your dedicated sync user, and enable **Report real path**. The entry is created after the first API run, so you may need to run a dry run once to register it. Navidrome 0.64.2 selects between actual and synthesized paths using this player setting. [Navidrome path implementation](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/server/subsonic/helpers.go), [player editor](https://raw.githubusercontent.com/navidrome/navidrome/v0.64.2/ui/src/player/PlayerEdit.jsx).

Then run `./Music-Sync.ps1 DryRun -Verbose` and inspect the actual returned path. Real paths may be absolute server/container paths, so configure the matching server-library prefix (for example `/music/`) while keeping the Windows source root at the corresponding SMB folder. Do not infer a filename rewrite from artist/album tags. The app refreshes unprocessed failed entries from the next snapshot; confirmed imports and completed recovery artifacts retain their evidence.

The next prompt asks how those real paths relate to the Windows root:

| Navidrome track path | Prefix to enter | With root `M:\Music`, resolves to |
| --- | --- | --- |
| `Artist/Album/01.flac` | Leave empty | `M:\Music\Artist\Album\01.flac` |
| `/music/Artist/Album/01.flac` | `/music/` | `M:\Music\Artist\Album\01.flac` |

Use an actual API track path or check your server's library mapping. Do not infer it from these examples. Start checks the resolved source files before importing.

If the report says **API path does not match configured prefix**, run `./Music-Sync.ps1 DryRun -Verbose` or enable **V** in the menu. Compare the logged API path with `Source.ApiPathPrefix`. A path such as `Artist/Album/01.flac` is already relative and requires an empty prefix when the source root is its library root. A server path starting with `/music/` needs that prefix removed. Edit the configuration, then repeat the dry run. The workflow never guesses or rewrites your mapping automatically.

## 5. Find the managed-media folder

Open **Apple Music > Settings > Files** and locate the active Media folder. Copy that path into the wizard. If the wizard suggests a discovered folder, compare it with the setting before accepting it. [Apple's Files settings documentation](https://support.apple.com/en-ca/guide/music-windows/mus0f5accea/windows).

## 6. Find the automatic-import folder

Open that Media folder in File Explorer. Locate its existing **Automatically Add to Apple Music** subfolder; some installations use **Automatically Add to Music**. Enter its full path. Use the existing folder Apple Music watches instead of creating an arbitrary directory.

Music-Sync tries to discover how to launch Apple Music. If it cannot, open Apple Music yourself before the import stage. If FFmpeg or ffprobe is missing, the wizard explains how to locate their executable files; it does not install them automatically.

## 7. Enable copying, then continue

In **Apple Music > Settings > Files**, enable **Copy files to Media folder when adding to library**. Answer `y` in the wizard after verifying it. If you answer no, the entered settings are saved and Start stops; run it again after changing the setting. [Apple's copying setting](https://support.apple.com/en-ca/guide/music-windows/mus0f5accea/windows).

The workflow continues through preview and reconciliation automatically. It prompts for uncertain candidate matches when needed, then asks you to type `IMPORT` before the first live import. Read the preview report before approving. After verified preparation, check capacity and selection in Apple Devices and press its **Sync** button manually.

## Editing JSON later

The default config is `%LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json`. Choose **Edit config** to change it within the application. The **Essentials** tab covers the connection, credentials, playlist, source mapping and media folders; the **Advanced** tab contains all remaining options. Select a field by number, read its explanation and enter a value. Use `/clear` to empty the API prefix, or leave an input blank to keep its value. Password input is hidden. **S** saves pending edits from both tabs; **D** discards them. You can still edit JSON manually if desired. Examples remain in its `_help` object; that object is ignored by the workflow. Keep real credentials out of the committed example file.

JSON values use double quotes and `true`/`false`. Windows backslashes must be doubled in the file, for example `"Root": "M:\\Music"`. The wizard escapes these characters for you. `%LOCALAPPDATA%` and similar environment variables expand in path fields only. Password strings are always treated literally.

Older template-style `.ps1` configs are migrated as data when Start/Setup creates the corresponding JSON file. The original is preserved and never executed. If a custom script cannot be migrated safely, copy its setting values into JSON manually.
