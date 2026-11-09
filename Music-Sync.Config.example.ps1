# Copy with: ./Music-Sync.ps1 Setup
# Or choose Start in ./Music-Sync.ps1 to create and fill required settings.
# Edit the COPY in $env:LOCALAPPDATA/Music-Sync/Music-Sync.Config.ps1.
# This is executable PowerShell: only load configuration you trust.
# Do not put real credentials in this example or commit your local copy.
@{
    Navidrome = @{
        Url = ''                  # Example: 'https://music.example.net'
        Username = ''             # Dedicated, non-admin Navidrome account
        Password = ''             # Readable; Setup restricts the file ACL
        AuthMode = 'TokenPassword' # Subsonic MD5(password + fresh salt); verified by ping
        AllowHttp = $false        # Explicit opt-in only for a trusted local network
        TimeoutSeconds = 30
    }
    PlaylistName = ''              # Example: 'iPod'; exact, case-sensitive match
    Source = @{
        Root = ''                 # Example: 'M:\Music', NOT an assumed mapping
        ApiPathPrefix = ''        # Example: '/music/' for '/music/Artist/Album/01.flac'
                                  # Empty means API paths are relative to Root.
    }
    AppleMusic = @{
        ImportFolder = ''         # Candidate: "$env:USERPROFILE\Music\Apple Music\Media\Automatically Add to Apple Music"
        MediaFolder = ''          # Candidate: "$env:USERPROFILE\Music\Apple Music\Media"
        CopySettingConfirmed = $false # Set true only after checking Settings > Files > Copy files...
        LaunchTarget = ''         # Example: 'shell:AppsFolder\<installed-package-family>!App'
                                  # Setup prints installed Apple Music launch candidates when available.
        ProcessName = 'AppleMusic' # Process basename, without .exe
        WaitSeconds = 240         # Required range: 180–300, one wait for the batch
    }
    Tools = @{
        FFmpeg = 'ffmpeg.exe'      # Or full path, e.g. 'C:\Tools\ffmpeg\bin\ffmpeg.exe'
        FFprobe = 'ffprobe.exe'
    }
    Matching = @{
        DurationToleranceSeconds = 2.0
        UnicodeNormalization = 'FormC'
        IgnoreCase = $true
        CollapseWhitespace = $true
        # Playlist names always match exactly; these options apply to track tags.
    }
    Paths = @{
        StateFile = "$env:LOCALAPPDATA\Music-Sync\state\state.json" # Manifest + recovery journal
        Workspace = "$env:LOCALAPPDATA\Music-Sync\work"
        Reports = "$env:LOCALAPPDATA\Music-Sync\reports"
        Shortcut = [IO.Path]::Combine([Environment]::GetFolderPath('Desktop'), 'Music Sync.lnk')
    }
    Processing = @{
        CopyWorkers = 1            # One ordered SMB reader; currently only 1 is supported
        TranscodeWorkers = 2       # 1–8; completed copies can transcode while the next copy runs
        ReserveGiB = 2
        ReportRetentionDays = 30   # Does not apply to state, journal or recovery files
    }
}
