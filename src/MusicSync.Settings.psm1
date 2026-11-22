#Requires -Version 7.0
Set-StrictMode -Version 3.0
. (Join-Path $PSScriptRoot 'MusicSync.Console.ps1')
$ErrorActionPreference = 'Stop'

function Read-SettingsInput([string] $Prompt, [switch] $Secret) {
    Read-SetupInput $Prompt -Secret:$Secret
}

function Get-SettingsFields {
    @(
        @{Key='Navidrome.Url';Label='Server URL';Tab='Essentials';Type='Url';Help='Navidrome base URL, e.g. https://music.example.net. Changing servers requires state migration.'}
        @{Key='Navidrome.Username';Label='Sync username';Tab='Essentials';Type='String';Help='Dedicated non-admin Navidrome user with library and playlist access.'}
        @{Key='Navidrome.Password';Label='Sync password';Tab='Essentials';Type='Password';Help='Dedicated account password. Input is hidden; blank keeps the saved password.'}
        @{Key='PlaylistName';Label='Playlist name';Tab='Essentials';Type='String';Help='Exact, case-sensitive playlist name. It must be unique for this account.'}
        @{Key='Source.Root';Label='SMB library folder';Tab='Essentials';Type='Path';Help='Absolute library path, e.g. M:\ or M:\Music. Windows manages share credentials.'}
        @{Key='Source.ApiPathPrefix';Label='API path prefix';Tab='Essentials';Type='String';AllowEmpty=$true;Help='Use /clear for relative API paths. Only remove an actual prefix, e.g. /music/.'}
        @{Key='AppleMusic.MediaFolder';Label='Managed-media folder';Tab='Essentials';Type='Path';Help='Apple Music > Settings > Files. Changing the destination requires state migration.'}
        @{Key='AppleMusic.ImportFolder';Label='Automatic-import folder';Tab='Essentials';Type='Path';Help='Existing Automatically Add to Apple Music folder beneath the media folder.'}
        @{Key='AppleMusic.CopySettingConfirmed';Label='Media copying confirmed';Tab='Essentials';Type='Bool';Help='Set true only after checking Copy files to Media folder in Apple Music > Settings > Files.'}
        @{Key='Navidrome.AllowHttp';Label='Allow HTTP';Tab='Advanced';Type='Bool';Help='Explicit opt-in to unencrypted HTTP for a trusted local server.'}
        @{Key='Navidrome.TimeoutSeconds';Label='API timeout (seconds)';Tab='Advanced';Type='Int';Min=1;Max=300;Help='Timeout for each Navidrome metadata request (1–300).'}
        @{Key='Navidrome.AuthMode';Label='Authentication mode';Tab='Advanced';Type='Choice';Choices=@('TokenPassword');Help='Only the verified Subsonic TokenPassword scheme is supported.'}
        @{Key='AppleMusic.WaitSeconds';Label='Batch wait (seconds)';Tab='Advanced';Type='Int';Min=180;Max=300;Help='One wait for the complete batch: 180–300 seconds.'}
        @{Key='AppleMusic.LaunchTarget';Label='Apple Music launcher';Tab='Advanced';Type='String';AllowEmpty=$true;Help='Installed application target. /clear means open Apple Music yourself.'}
        @{Key='AppleMusic.ProcessName';Label='Apple Music process';Tab='Advanced';Type='String';Help='Process basename without .exe; normally AppleMusic.'}
        @{Key='Tools.FFmpeg';Label='FFmpeg executable';Tab='Advanced';Type='String';Help='Executable on PATH or a full executable path.'}
        @{Key='Tools.FFprobe';Label='ffprobe executable';Tab='Advanced';Type='String';Help='Executable on PATH or a full executable path.'}
        @{Key='Matching.DurationToleranceSeconds';Label='Duration tolerance';Tab='Advanced';Type='Number';Min=0;Max=10;Help='Maximum duration difference in seconds (0–10); default 2.'}
        @{Key='Matching.UnicodeNormalization';Label='Unicode normalization';Tab='Advanced';Type='Choice';Choices=@('FormC','FormD','FormKC','FormKD');Help='FormC is Unicode NFC, the default track-tag normalization.'}
        @{Key='Matching.IgnoreCase';Label='Ignore tag case';Tab='Advanced';Type='Bool';Help='Case-insensitive track metadata matching. Playlist names remain exact.'}
        @{Key='Matching.CollapseWhitespace';Label='Collapse tag whitespace';Tab='Advanced';Type='Bool';Help='Normalize repeated whitespace in track tags.'}
        @{Key='Paths.StateFile';Label='Manifest / journal file';Tab='Advanced';Type='Path';Help='Keep your existing manifest and recovery journal. Never reset it to force retries.'}
        @{Key='Paths.Workspace';Label='Temporary workspace';Tab='Advanced';Type='Path';Help='Local working folder. Existing recovery artifacts must be preserved when moving it.'}
        @{Key='Paths.Reports';Label='Report folder';Tab='Advanced';Type='Path';Help='Location for text and JSON reports.'}
        @{Key='Paths.Shortcut';Label='Desktop shortcut path';Tab='Advanced';Type='Path';AllowEmpty=$true;Help='/clear uses the Windows Desktop default. Reinstall the shortcut after changing its path.'}
        @{Key='Processing.CopyWorkers';Label='Copy workers';Tab='Advanced';Type='Int';Min=1;Max=1;Help='Currently one ordered SMB reader is supported.'}
        @{Key='Processing.TranscodeWorkers';Label='Transcode workers';Tab='Advanced';Type='Int';Min=1;Max=8;Help='Concurrent conversion workers (1–8); default 2.'}
        @{Key='Processing.ReserveGiB';Label='Free-space reserve (GiB)';Tab='Advanced';Type='Number';Min=0;Max=1000000;Help='Reserve beyond estimated batch space; default 2 GiB.'}
        @{Key='Processing.ReportRetentionDays';Label='Report retention (days)';Tab='Advanced';Type='Int';Min=1;Max=36500;Help='Report retention only. Recovery state and audio artifacts never expire automatically.'}
        @{Key='Processing.ScanWorkers';Label='Media scan workers';Tab='Advanced';Type='Int';Min=1;Max=8;Help='Concurrent media probes (1–8); default 4. Reduce this for slower disks.'}
    )
}

function Get-SettingValue($Config, [string] $Key) {
    $value = $Config
    foreach ($part in $Key.Split('.')) { $value = $value[$part] }
    $value
}

function Convert-SettingsInput([hashtable] $Field, [string] $InputValue) {
    if ($InputValue -eq '/cancel') { return @{Action='Cancel'} }
    if ($InputValue -eq '') { return @{Action='Keep'} }
    $text = $(if ($Field.Type -eq 'Password') { $InputValue } else { $InputValue.Trim() })
    if ($text -eq '/clear') {
        if ($Field.ContainsKey('AllowEmpty') -and $Field.AllowEmpty) { return @{Action='Set';Value=''} }
        return @{Action='Invalid';Error='This setting cannot be empty.'}
    }
    $value = $text
    switch ($Field.Type) {
        'Bool' {
            if ($text -match '^(?i:true|yes|y)$') { $value = $true }
            elseif ($text -match '^(?i:false|no|n)$') { $value = $false }
            else { return @{Action='Invalid';Error='Enter true/false or y/n.'} }
        }
        {$_ -in @('Int','Number')} {
            $number = 0.0
            if (-not [double]::TryParse($text,[Globalization.NumberStyles]::Float,[Globalization.CultureInfo]::InvariantCulture,[ref]$number) -or
                [double]::IsNaN($number) -or [double]::IsInfinity($number) -or $number -lt $Field.Min -or $number -gt $Field.Max -or
                ($Field.Type -eq 'Int' -and $number -ne [Math]::Truncate($number))) {
                return @{Action='Invalid';Error="Enter $($Field.Min)–$($Field.Max)$(if ($Field.Type -eq 'Int') {' as a whole number'})."}
            }
            $value = $(if ($Field.Type -eq 'Int') { [int]$number } else { $number })
        }
        'Choice' {
            $choices = @($Field.Choices | Where-Object { $_ -ieq $text })
            if (-not $choices.Count) { return @{Action='Invalid';Error="Choose: $($Field.Choices -join ', ')."} }
            $value = $choices[0]
        }
        'Url' {
            $uri = $null
            if (-not [Uri]::TryCreate($text,'Absolute',[ref]$uri) -or $uri.Scheme -notin @('http','https') -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
                return @{Action='Invalid';Error='Enter an HTTP(S) base URL without credentials, query or fragment.'}
            }
        }
        'Path' {
            if (-not [IO.Path]::IsPathFullyQualified([Environment]::ExpandEnvironmentVariables($text))) {
                return @{Action='Invalid';Error='Enter a full path, e.g. M:\Music, or a path using %LOCALAPPDATA%.'}
            }
        }
    }
    if ([string]::IsNullOrWhiteSpace($text)) { return @{Action='Invalid';Error='Enter a value or /cancel.'} }
    @{Action='Set';Value=$value}
}

function Show-MusicSyncSettings([string] $ConfigPath) {
    $ConfigPath = Get-FullPath $ConfigPath
    [void](Read-Configuration $ConfigPath) # Validate JSON and private ACL without displaying credentials.
    $config = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json -AsHashtable
    $originalHash = (Get-FileHash -LiteralPath $ConfigPath -Algorithm SHA256).Hash
    $changes = @{}; $tab = 'Essentials'
    $allFields = Get-SettingsFields
    while ($true) {
        $fields = @($allFields | Where-Object Tab -eq $tab)
        Write-SyncHeader 'Settings' 'Select a field to edit. Changes are saved together.'
        Write-SyncText $(if ($tab -eq 'Essentials') { '[E] ESSENTIALS     [A] Advanced' } else { '[E] Essentials     [A] ADVANCED' }) Cyan
        Write-SyncText $(if ($changes.Count) { "$($changes.Count) unsaved change(s)  /  * marks an edited field" } else { 'All changes saved' }) $(if ($changes.Count) { 'Yellow' } else { 'Gray' })
        Write-Host ''
        $previousGroup = ''
        for ($i=0; $i -lt $fields.Count; $i++) {
            $field = $fields[$i]
            $fieldGroup = ($field.Key -split '\.')[0]
            if ($fieldGroup -ne $previousGroup) {
                $groupTitle = switch ($fieldGroup) {
                    'Navidrome' { 'Navidrome account' }
                    'PlaylistName' { 'Your playlist' }
                    'Source' { 'Source library' }
                    'AppleMusic' { 'Apple Music' }
                    'Paths' { 'Storage & reports' }
                    'Tools' { 'Audio tools' }
                    'Matching' { 'Track matching' }
                    'Processing' { 'Processing' }
                    default { $fieldGroup }
                }
                Write-SyncSection $groupTitle
                $previousGroup = $fieldGroup
            }
            $value = $(if ($changes.ContainsKey($field.Key)) { $changes[$field.Key] } else { Get-SettingValue $config $field.Key })
            if ($field.Type -eq 'Password') { $display = $(if ($value) {'<hidden; set>'} else {'<not set>'}) }
            elseif ($value -is [bool]) { $display = $value.ToString().ToLowerInvariant() }
            else { $display = $(if ([string]$value) {[string]$value} else {'<empty>'}) }
            $display = [regex]::Replace($display,'[\x00-\x1F\x7F]',' ')
            Write-SyncOption ($i+1) ($field.Label + $(if ($changes.ContainsKey($field.Key)) {' *'} else {''})) $display
        }
        Write-Host ''
        Write-SyncRule
        Write-SyncText '[S] Save & back    [D] Discard    [0] Back' Cyan
        $choice = Read-SettingsInput 'Settings'
        if ($null -eq $choice) { Write-Host 'Input closed. Unsaved changes discarded.'; return }
        $choice = $choice.Trim()
        switch ($choice.Trim().ToUpperInvariant()) {
            'E' { $tab='Essentials'; continue }
            'A' { $tab='Advanced'; continue }
            'D' { Write-Host 'Changes discarded.'; return }
            '0' {
                if (-not $changes.Count) { return }
                $decision = Read-SettingsInput 'Save changes? [y] Save / [n] Discard / [c] Stay'
                if ($decision -match '^(?i:n|no)$') { return }
                if ($decision -notmatch '^(?i:y|yes)$') { continue }
                $choice = 'S'
            }
        }
        if ($choice -ieq 'S') {
            if ($changes.Count) {
                if ((Get-FileHash -LiteralPath $ConfigPath -Algorithm SHA256).Hash -cne $originalHash) { throw 'Configuration changed outside this editor. Nothing was overwritten; reopen Settings.' }
                Save-SetupChanges $ConfigPath $changes
            }
            Write-Host 'Settings saved. Start will validate connections and folders.'
            return
        }
        if ($choice.Trim().ToUpperInvariant() -in @('A','E')) { continue }
        if ($choice -eq '0') { continue }
        $number = 0
        if (-not [int]::TryParse($choice,[ref]$number) -or $number -lt 1 -or $number -gt $fields.Count) { Write-Host 'Choose a listed setting or tab.'; continue }
        $field = $fields[$number-1]
        Write-SyncHeader $field.Label $field.Help 'MUSIC-SYNC / SETTINGS'
        Write-SyncText 'Blank keeps the value; /cancel returns; /clear empties optional settings.'
        while ($true) {
            $inputValue = Read-SettingsInput 'New value' -Secret:($field.Type -eq 'Password')
            if ($null -eq $inputValue) { Write-Host 'Input closed. Unsaved changes discarded.'; return }
            $parsed = Convert-SettingsInput $field $inputValue
            if ($parsed.Action -eq 'Invalid') { Write-Host $parsed.Error -ForegroundColor Yellow; continue }
            if ($parsed.Action -eq 'Set') { $changes[$field.Key] = $parsed.Value }
            break
        }
    }
}

Export-ModuleMember -Function Get-SettingsFields, Convert-SettingsInput, Show-MusicSyncSettings
