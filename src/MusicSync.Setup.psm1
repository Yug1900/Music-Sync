#Requires -Version 7.0
Set-StrictMode -Version 3.0
. (Join-Path $PSScriptRoot 'MusicSync.Console.ps1')
$ErrorActionPreference = 'Stop'

function Read-SetupInput([string] $Prompt, [switch] $Secret) {
    if ($Secret) {
        if ([Console]::IsInputRedirected) { throw 'Enter the password in an interactive terminal, or edit your protected configuration JSON.' }
        $secure = Read-Host $Prompt -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }
    } elseif ([Console]::IsInputRedirected) {
        Write-Host ($Prompt + ': ') -NoNewline
        [Console]::ReadLine()
    } else { Read-Host $Prompt }
}

function Read-SetupValue([string] $Label, [string] $Example = '', [string] $Suggestion = '', [switch] $Optional, [switch] $Secret) {
    if ($Example) { Write-Host "    Example: $Example" -ForegroundColor DarkGray }
    $prompt = $Label
    if ($Suggestion) { $prompt += " [$Suggestion]" }
    while ($true) {
        $value = Read-SetupInput $prompt -Secret:$Secret
        if ($null -eq $value) { throw 'Setup cancelled: input closed. Configuration can be completed on the next Start.' }
        if (-not $Secret) { $value = $value.Trim() }
        if (-not $value -and $Suggestion) { return $Suggestion }
        if ($value -or $Optional) { return $value }
        Write-Host 'A value is required. Ctrl+C cancels setup.' -ForegroundColor Yellow
    }
}

function Set-ConfigurationTextValue([string] $Text, [string] $Key, $Value) {
    try { $table = ConvertFrom-Json -InputObject $Text -AsHashtable }
    catch { throw 'Configuration JSON syntax must be repaired in the editor before guided setup.' }
    $config = $table
    $segments = $Key.Split('.')
    for ($i = 0; $i -lt $segments.Count; $i++) {
        $segment = $segments[$i]
        if ($table -isnot [Collections.IDictionary] -or -not $table.Contains($segment)) { throw "Guided setup cannot locate configuration key $Key. Use Edit config." }
        if ($i -lt $segments.Count - 1) { $table = $table[$segment] }
        else { $table[$segment] = $Value }
    }
    $config | ConvertTo-Json -Depth 40
}

function Save-SetupChanges([string] $ConfigPath, [hashtable] $Changes) {
    if (-not $Changes.Count) { return }
    Assert-PrivateAcl $ConfigPath
    $text = Get-Content -LiteralPath $ConfigPath -Raw
    foreach ($key in $Changes.Keys) { $text = Set-ConfigurationTextValue $text $key $Changes[$key] }
    Write-PrivateJson $ConfigPath ($text | ConvertFrom-Json -AsHashtable)
}

function Show-SetupInstruction([string] $Step) {
    $guides = @{
        Server = @'
  Step 1 of 7 - Open your Navidrome server
    Open Navidrome in your browser and check that the login page works.
    Copy the server base address, including any configured subfolder.
    Use that address below, not a playlist link or a public sharing link.
'@
        Account = @'
  Step 2 of 7 - Create a dedicated sync account
    1. Sign in to Navidrome with your administrator account.
    2. Open Users in the administration area (labels vary by version).
       Create a normal user, for example ipod-sync, with its own password.
       Leave administrator access OFF. Grant access to the music library
       containing the tracks you want to sync, if library access is listed.
    3. Sign out, then sign in as this new user to check the password and
       confirm that it can browse the required music.
    Enter the NEW account below, not your administrator or Windows account.
'@
        Playlist = @'
  Step 3 of 7 - Prepare the playlist for that account
    While signed in as the sync user, create your iPod playlist and add tracks,
    or check that the existing target playlist is visible to this user.
    A private playlist owned by another account may not be accessible.
    Copy its exact name, including capitals and spaces. Keep that name unique.
'@
        Source = @'
  Step 4 of 7 - Find the original FLAC library in Windows
    Open File Explorer > This PC and open your M: music drive.
    If it is missing, use Map network drive, choose M:, and enter your SMB
    share address (for example \\NAS\Music). Authenticate through Windows.
    Open a known FLAC to confirm access. Copy the library folder address,
    for example M:\Music. Enter a folder, not an individual audio file.
    This Windows share login is separate from the Navidrome sync account.
'@
        Mapping = @'
    In Navidrome's administration area, open Players and find the entry for
    client Music-Sync and your dedicated sync user (it appears after an API run).
    Enable Report real path for that player. Without it, Navidrome can return
    tag-based display paths that do not match your actual files.
    Now describe how Navidrome paths relate to that Windows folder:
      Artist/Album/01.flac        -> leave the prefix empty
      /music/Artist/Album/01.flac -> enter /music/
    Both examples map to <your root>\Artist\Album\01.flac.
    Use an actual server track path or check your server's library mapping;
    do not guess. Start will verify the mapped files before importing.
'@
        Media = @'
  Step 5 of 7 - Locate Apple Music's managed-media folder
    Open Apple Music > Settings > Files. Find the Media folder location.
    Copy that active folder path below. If a path is suggested, compare it
    with Apple Music's setting before pressing Enter to accept it.
'@
        Import = @'
  Step 6 of 7 - Locate the automatic-import folder
    Open the Media folder from the previous step in File Explorer.
    Find its existing Automatically Add to Apple Music folder and copy
    that full path below. The older name may be Automatically Add to Music.
    Select the folder Apple Music already uses; do not invent a new one.
'@
        Copy = @'
  Step 7 of 7 - Enable managed copying in Apple Music
    In Apple Music > Settings > Files, turn ON:
      Copy files to Media folder when adding to library
    Confirm only after checking the setting. This lets Music-Sync verify
    the durable media copy before cleaning up confirmed import leftovers.
    Apple Devices' final Sync button will still be pressed manually.
'@
    }
    $lines = $guides[$Step].Trim() -split '\r?\n'
    if ($Step -eq 'Mapping') {
        Write-SyncSection 'Map your library paths'
        foreach ($line in $lines) { Write-SyncText $line.Trim() }
    } else {
        Write-SyncSection $lines[0].Trim()
        foreach ($line in $lines | Select-Object -Skip 1) { Write-SyncText $line.Trim() }
    }
}

function Initialize-GuidedConfiguration([string] $ConfigPath, [string] $ScriptPath) {
    $ConfigPath = Get-FullPath $ConfigPath
    Write-SyncStage 1 'Set up your library' 'Connect Navidrome, your source files and Apple Music.'
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
        Initialize-MusicSync -ConfigPath $ConfigPath -ScriptPath $ScriptPath -Quiet
        Write-Host 'Created your protected JSON configuration. Each step below explains what to prepare.'
    }
    $config = Read-Configuration $ConfigPath
    $changes = @{}
    $accountGuideShown = $false
    try {
        foreach ($field in @(
            @{ Key='Navidrome.Url'; Label='Navidrome URL'; Example='https://music.example.net' },
            @{ Key='Navidrome.Username'; Label='Dedicated Navidrome username'; Example='' },
            @{ Key='Navidrome.Password'; Label='Navidrome password (hidden)'; Example='' },
            @{ Key='PlaylistName'; Label='Exact playlist name'; Example='iPod' }
        )) {
            $parts = $field.Key.Split('.')
            $current = $(if ($parts.Count -eq 1) { $config[$parts[0]] } else { $config[$parts[0]][$parts[1]] })
            if ([string]::IsNullOrWhiteSpace($current)) {
                switch ($field.Key) {
                    'Navidrome.Url' { Show-SetupInstruction Server }
                    'Navidrome.Username' { Show-SetupInstruction Account; $accountGuideShown = $true }
                    'Navidrome.Password' {
                        if (-not $accountGuideShown) { Show-SetupInstruction Account; $accountGuideShown = $true }
                        Write-Host 'Use the dedicated account password you just tested. Typing is hidden.'
                        Write-Host 'It is saved locally as readable JSON protected by your Windows account permissions.' -ForegroundColor DarkGray
                    }
                    'PlaylistName' { Show-SetupInstruction Playlist }
                }
                $changes[$field.Key] = Read-SetupValue $field.Label $field.Example -Secret:($field.Key -eq 'Navidrome.Password')
            }
        }
        if ([string]::IsNullOrWhiteSpace($config.Source.Root)) {
            Show-SetupInstruction Source
            $changes['Source.Root'] = Read-SetupValue 'SMB library root' 'M:\Music'
            Show-SetupInstruction Mapping
            $changes['Source.ApiPathPrefix'] = Read-SetupValue 'API path prefix (blank for relative API paths)' '/music/' -Optional
        }
        $media = [string]$config.AppleMusic.MediaFolder
        if (-not $media) {
            Show-SetupInstruction Media
            $candidate = Join-Path $env:USERPROFILE 'Music/Apple Music/Media'
            if (-not (Test-Path -LiteralPath $candidate -PathType Container)) { $candidate = '' }
            $media = Read-SetupValue 'Apple Music managed-media folder' 'Check Apple Music > Settings > Files' $candidate
            $changes['AppleMusic.MediaFolder'] = $media
        }
        if (-not $config.AppleMusic.ImportFolder) {
            Show-SetupInstruction Import
            $candidate = Join-Path $media 'Automatically Add to Apple Music'
            if (-not (Test-Path -LiteralPath $candidate -PathType Container)) { $candidate = '' }
            $changes['AppleMusic.ImportFolder'] = Read-SetupValue 'Apple Music automatic-import folder' '' $candidate
        }
        if (-not $config.AppleMusic.LaunchTarget -and $changes.Count -gt 0) {
            $candidate = ''
            try {
                $apps = @(Get-StartApps | Where-Object Name -eq 'Apple Music')
                if ($apps.Count -eq 1) { $candidate = 'shell:AppsFolder\' + $apps[0].AppID }
            } catch { }
            if ($candidate) {
                $changes['AppleMusic.LaunchTarget'] = $candidate
                Write-Host 'Found Apple Music; it will be opened when needed.'
            } else { Write-Host 'Open Apple Music before importing; its launcher could not be discovered.' -ForegroundColor Yellow }
        }
        foreach ($tool in @('FFmpeg','FFprobe')) {
            if (-not (Get-Command $config.Tools[$tool] -CommandType Application -ErrorAction SilentlyContinue)) {
                Write-Host "Install FFmpeg and ffprobe from an FFmpeg build, then locate $($tool.ToLowerInvariant()).exe in its bin folder."
                Write-Host 'This setup does not install tools automatically. Paste the executable path below.' -ForegroundColor DarkGray
                $changes["Tools.$tool"] = Read-SetupValue "$tool executable path" "C:\Tools\ffmpeg\bin\$($tool.ToLowerInvariant()).exe"
            }
        }
        if (-not $config.AppleMusic.CopySettingConfirmed) {
            Show-SetupInstruction Copy
            $answer = Read-SetupInput 'Is that setting enabled? [y/N]'
            if ($answer -notmatch '^(?i:y|yes)$') {
                Write-Host 'Settings saved. Enable Apple Music copying, then choose Start again.'
                return $false
            }
            $changes['AppleMusic.CopySettingConfirmed'] = $true
        }
    } finally { Save-SetupChanges $ConfigPath $changes }
    Write-Host 'Configuration ready. Continuing automatically.'
    $true
}

Export-ModuleMember -Function Initialize-GuidedConfiguration, Set-ConfigurationTextValue, Save-SetupChanges, Read-SetupInput
