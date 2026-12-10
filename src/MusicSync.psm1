#Requires -Version 7.0
Set-StrictMode -Version 3.0
. (Join-Path $PSScriptRoot 'MusicSync.Console.ps1')
$ErrorActionPreference = 'Stop'
$script:ModuleFile = $PSCommandPath
$script:DiagnosticsEnabled = $false
$script:DiagnosticsConfig = $null
$script:DiagnosticClock = [Diagnostics.Stopwatch]::new()
if (-not ('MusicSync.Mp4MetadataV2' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'Mp4Metadata.cs')
}
if (-not ('MusicSync.MediaChangeTracker' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'MediaChangeTracker.cs') }

function Set-MusicSyncDiagnostics([bool] $Enabled, [hashtable] $Config = $null) {
    $script:DiagnosticsEnabled = $Enabled
    $script:DiagnosticsConfig = $Config
    $script:DiagnosticClock.Restart()
}

function Write-SyncDiagnostic([string] $Message, [hashtable] $Config = $null) {
    if (-not $script:DiagnosticsEnabled) { return }
    if (-not $Config) { $Config = $script:DiagnosticsConfig }
    if ($Config) { $Message = Protect-ReportText $Message $Config }
    $Message = [regex]::Replace($Message, '[\x00-\x1F\x7F]', ' ')
    $elapsed = $script:DiagnosticClock.Elapsed.TotalSeconds.ToString('F3', [Globalization.CultureInfo]::InvariantCulture)
    Write-Verbose -Message "[+${elapsed}s] $Message" -Verbose
}

function Assert-Runtime {
    if (-not $IsWindows -or $PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion.Major -lt 7) {
        throw 'Windows and PowerShell 7 or later are required.'
    }
}

function Get-FullPath([string] $Path) { [IO.Path]::GetFullPath($Path) }

function Test-WithinPath([string] $Path, [string] $Root) {
    $p = Get-FullPath $Path
    $r = (Get-FullPath $Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $p.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-NoReparsePoint([string] $Path) {
    $current = Get-FullPath $Path
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Reparse points are not permitted in configured/artifact paths: $current"
            }
        }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ($parent -eq $current) { break }
        $current = $parent
    }
}

function Set-PrivateAcl([string] $Path) {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = [Security.AccessControl.FileSecurity]::new()
    $acl.SetOwner($sid)
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'Allow'))
    [IO.FileSystemAclExtensions]::SetAccessControl([IO.FileInfo]::new($Path), $acl)
}

function Assert-PrivateAcl([string] $Path) {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $acl = Get-Acl -LiteralPath $Path
    if ($acl.Owner -and $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne $sid) {
        throw 'Configuration must be owned by the current Windows account. Run Setup to restrict its ACL.'
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -ne $sid) {
            throw 'Configuration permissions allow another account. Run Setup to restrict its ACL.'
        }
    }
}

function Read-Configuration([string] $Path) {
    Assert-PrivateAcl $Path
    if ([IO.Path]::GetExtension($Path) -ine '.json') { throw 'Configuration must be JSON. Choose Start with a .json config path to safely migrate a previous .ps1 file.' }
    try { $config = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable }
    catch { throw 'Cannot load configuration JSON. Check quotes, commas and escaped backslashes without publishing the credential file.' }
    if ($config -isnot [System.Collections.IDictionary]) { throw 'Configuration must contain one JSON object.' }
    # Only paths expand environment variables; credentials are always literal data.
    foreach ($section in @('Paths','Tools','Source','AppleMusic')) {
        if (-not $config.Contains($section)) { throw "Configuration section is missing: $section" }
        foreach ($key in @($config[$section].Keys)) {
            if ($config[$section][$key] -is [string] -and
                ($section -in @('Paths','Tools') -or $key -in @('Root','MediaFolder','ImportFolder'))) {
                $config[$section][$key] = [Environment]::ExpandEnvironmentVariables($config[$section][$key])
            }
        }
    }
    if (-not $config.Paths.Shortcut) { $config.Paths.Shortcut = [IO.Path]::Combine([Environment]::GetFolderPath('Desktop'), 'Music Sync.lnk') }
    if ($config.ContainsKey('Processing') -and -not $config.Processing.ContainsKey('ScanWorkers')) { $config.Processing.ScanWorkers = 4 }
    $script:DiagnosticsConfig = $config
    Write-SyncDiagnostic "[config] Loaded protected JSON: $Path"
    $config
}

function Read-LegacyLiteral($Ast, [string] $Key = '') {
    # Parse legacy templates as data. Never invoke, dot-source or compile their contents.
    if ($Ast -is [Management.Automation.Language.ScriptBlockAst]) {
        if ($Ast.BeginBlock -or $Ast.ProcessBlock -or $Ast.ParamBlock -or $Ast.EndBlock.Statements.Count -ne 1) { throw 'Legacy config contains script logic.' }
        return Read-LegacyLiteral $Ast.EndBlock.Statements[0] $Key
    }
    if ($Ast -is [Management.Automation.Language.StatementBlockAst]) {
        if ($Ast.Statements.Count -ne 1) { throw 'Legacy config contains script logic.' }
        return Read-LegacyLiteral $Ast.Statements[0] $Key
    }
    if ($Ast -is [Management.Automation.Language.PipelineAst] -and $Ast.PipelineElements.Count -eq 1) {
        return Read-LegacyLiteral $Ast.PipelineElements[0] $Key
    }
    if ($Ast -is [Management.Automation.Language.CommandExpressionAst]) { return Read-LegacyLiteral $Ast.Expression $Key }
    if ($Ast -is [Management.Automation.Language.HashtableAst]) {
        $result = @{}
        foreach ($pair in $Ast.KeyValuePairs) {
            if ($pair.Item1 -isnot [Management.Automation.Language.StringConstantExpressionAst]) { throw 'Legacy config uses a dynamic key.' }
            $name = $pair.Item1.Value
            $result[$name] = Read-LegacyLiteral $pair.Item2 $(if ($Key) { "$Key.$name" } else { $name })
        }
        return $result
    }
    if ($Ast -is [Management.Automation.Language.StringConstantExpressionAst] -or $Ast -is [Management.Automation.Language.ConstantExpressionAst]) { return $Ast.Value }
    if ($Ast -is [Management.Automation.Language.VariableExpressionAst] -and $Ast.VariablePath.UserPath -in @('true','false')) { return $Ast.VariablePath.UserPath -ieq 'true' }
    if ($Ast -is [Management.Automation.Language.ExpandableStringExpressionAst]) {
        foreach ($expression in $Ast.NestedExpressions) {
            if ($expression -isnot [Management.Automation.Language.VariableExpressionAst] -or $expression.VariablePath.UserPath -notin @('env:LOCALAPPDATA','env:USERPROFILE')) { throw 'Legacy config contains an unsupported expression.' }
        }
        $value = $Ast.Value
        $value = $value.Replace('$env:LOCALAPPDATA', $env:LOCALAPPDATA).Replace('$env:USERPROFILE', $env:USERPROFILE)
        return $value
    }
    $oldDesktop = "[IO.Path]::Combine([Environment]::GetFolderPath('Desktop'), 'Music Sync.lnk')"
    if ($Key -eq 'Paths.Shortcut' -and $Ast.Extent.Text.Replace(' ', '') -ceq $oldDesktop.Replace(' ', '')) {
        return [IO.Path]::Combine([Environment]::GetFolderPath('Desktop'), 'Music Sync.lnk')
    }
    throw 'Legacy config contains script logic. Copy settings manually into the JSON example; the old script will not be executed.'
}

function Convert-LegacyConfiguration([string] $Path) {
    Assert-PrivateAcl $Path
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errors)
    if ($errors.Count) { throw 'Legacy config cannot be parsed. Copy settings manually into the JSON example.' }
    Read-LegacyLiteral $ast
}

function Write-PrivateJson([string] $Path, $Data) {
    $temp = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllBytes($temp, [byte[]]::new(0)); Set-PrivateAcl $temp
        $bytes = [Text.Encoding]::UTF8.GetBytes(($Data | ConvertTo-Json -Depth 40))
        $stream = [IO.FileStream]::new($temp, 'Open', 'Write', 'None')
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if (Test-Path -LiteralPath $Path) { Assert-PrivateAcl $Path; [IO.File]::Replace($temp, $Path, [NullString]::Value) }
        else { [IO.File]::Move($temp, $Path) }
        Assert-PrivateAcl $Path
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
}

function Invoke-Tool([string] $Executable, [string[]] $Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in $Arguments) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        @{ ExitCode = $process.ExitCode; Output = $stdout.GetAwaiter().GetResult(); Error = $stderr.GetAwaiter().GetResult() }
    } finally { $process.Dispose() }
}

function Get-MediaInfo([string] $Path, [hashtable] $Config) {
    $result = Invoke-Tool $Config.Tools.FFprobe @('-v','error','-show_format','-show_streams','-of','json',$Path)
    if ($result.ExitCode -ne 0) { throw "Probe failed: $($result.Error)" }
    $data = ConvertFrom-Json -InputObject $result.Output -AsHashtable
    $audio = @($data.streams | Where-Object codec_type -eq 'audio')
    if ($audio.Count -ne 1) { throw 'Exactly one audio stream is required.' }
    $tags = @{}
    if ($data.format.ContainsKey('tags')) { foreach ($k in $data.format.tags.Keys) { $tags[$k.ToLowerInvariant()] = [string]$data.format.tags[$k] } }
    if ($audio[0].ContainsKey('tags')) { foreach ($k in $audio[0].tags.Keys) { $tags[$k.ToLowerInvariant()] = [string]$audio[0].tags[$k] } }
    $bits = 0
    foreach ($key in @('bits_per_raw_sample', 'bits_per_sample')) {
        if ($audio[0].ContainsKey($key) -and [int]::TryParse([string]$audio[0][$key], [ref]$bits) -and $bits -gt 0) { break }
    }
    $duration = 0.0
    if ($audio[0].ContainsKey('duration')) { $duration = [double]::Parse([string]$audio[0].duration, [Globalization.CultureInfo]::InvariantCulture) }
    elseif ($data.format.ContainsKey('duration')) { $duration = [double]::Parse([string]$data.format.duration, [Globalization.CultureInfo]::InvariantCulture) }
    $art = @($data.streams | Where-Object { $_.codec_type -eq 'video' -and $_.disposition.attached_pic -eq 1 })
    @{
        Path = $Path; Size = (Get-Item -LiteralPath $Path).Length; Codec = $audio[0].codec_name; Bits = $bits
        Rate = [int]$audio[0].sample_rate; Channels = [int]$audio[0].channels
        Duration = $duration; Tags = $tags; Artwork = $art.Count -gt 0
        ArtworkIndex = $(if ($art.Count) { [int]$art[0].index } else { -1 })
        ArtworkCodec = $(if ($art.Count) { $art[0].codec_name } else { '' })
    }
}

function Get-NormalizedTag([string] $Value, [hashtable] $Config) {
    $value = $Value.Normalize([Text.NormalizationForm]::$($Config.Matching.UnicodeNormalization)).Trim()
    if ($Config.Matching.CollapseWhitespace) { $value = [regex]::Replace($value, '\s+', ' ') }
    if ($Config.Matching.IgnoreCase) { $value = $value.ToUpperInvariant() }
    $value
}

function Get-TrackTags([hashtable] $Track) {
    @{ artist = [string]$Track.artist; album = [string]$Track.album; title = [string]$Track.title
       track = [string]$Track.track; disc = [string]$Track.discNumber }
}

function Get-NormalizedArtist([string] $Value, [hashtable] $Config) {
    # Navidrome and MP4 commonly render the same ordered artist list differently.
    Get-NormalizedTag ([regex]::Replace($Value, '\s*[,;]\s*', ', ')) $Config
}

function Test-MatchNumberEvidence([hashtable] $Track, [hashtable] $Candidate) {
    $tags = Get-TrackTags $Track
    foreach ($key in @('track','disc')) {
        if ($tags[$key] -and $Candidate.Tags.ContainsKey($key) -and $Candidate.Tags[$key]) {
            $left = ($tags[$key] -split '/')[0]; $right = ($Candidate.Tags[$key] -split '/')[0]
            if ($left -match '^\d+$' -and $right -match '^\d+$' -and [int]$left -ne [int]$right) { return $false }
        }
    }
    $pattern = '^(?:(?<disc>\d{1,3})-)?(?<track>\d{1,3})[ ._-]+'
    $source = [regex]::Match([IO.Path]::GetFileNameWithoutExtension([string]$Track.path), $pattern)
    $target = [regex]::Match([IO.Path]::GetFileNameWithoutExtension($Candidate.Path), $pattern)
    if ($source.Success -and $target.Success) {
        if ([int]$source.Groups['track'].Value -ne [int]$target.Groups['track'].Value) { return $false }
        if ($source.Groups['disc'].Success -and $target.Groups['disc'].Success -and
            [int]$source.Groups['disc'].Value -ne [int]$target.Groups['disc'].Value) { return $false }
    }
    $true
}

function Get-MatchResult([hashtable] $Track, [object[]] $Index, [hashtable] $Config) {
    $tags = Get-TrackTags $Track
    foreach ($key in @('artist','album','title')) {
        if ([string]::IsNullOrWhiteSpace($tags[$key])) { return @{ Kind = 'Review'; Candidates = @(); Reason = "Missing $key metadata" } }
    }
    if ([double]$Track.duration -le 0) { return @{ Kind = 'Review'; Candidates = @(); Reason = 'Missing duration' } }
    $near = @($Index | Where-Object {
        $candidate = $_
        $ok = [Math]::Abs([double]$candidate.Duration - [double]$Track.duration) -le $Config.Matching.DurationToleranceSeconds
        $ok -and $candidate.Tags.ContainsKey('title') -and
            (Get-NormalizedTag $tags.title $Config) -ceq (Get-NormalizedTag $candidate.Tags.title $Config) -and
            (Test-MatchNumberEvidence $Track $candidate)
    })
    $plausible = @($near | Where-Object {
        $_.Tags.ContainsKey('artist') -and $_.Tags.ContainsKey('album') -and
            (Get-NormalizedArtist $tags.artist $Config) -ceq (Get-NormalizedArtist $_.Tags.artist $Config) -and
            (Get-NormalizedTag $tags.album $Config) -ceq (Get-NormalizedTag $_.Tags.album $Config)
    })
    if ($plausible.Count -eq 1) { return @{ Kind = 'Unique'; Candidates = $plausible; Reason = '' } }
    if ($plausible.Count -gt 1) { return @{ Kind = 'Ambiguous'; Candidates = $plausible; Reason = 'Multiple plausible managed-media matches' } }
    if ($near.Count) { return @{Kind='Review';Candidates=$near;Reason='Title, duration and numbering agree, but artist or album differs. Review before importing.'} }
    @{ Kind = 'Missing'; Candidates = @(); Reason = 'No managed-media match' }
}

function Resolve-SourcePath([string] $ApiPath, [hashtable] $Config) {
    Write-SyncDiagnostic "[mapping] API path='$ApiPath'; root='$($Config.Source.Root)'; prefix='$($Config.Source.ApiPathPrefix)'" $Config
    $relative = $ApiPath.Replace('\', '/')
    $prefix = ([string]$Config.Source.ApiPathPrefix).Replace('\', '/')
    if ($prefix) {
        $prefix = $prefix.TrimEnd('/') + '/'
        if (-not $relative.StartsWith($prefix, [StringComparison]::Ordinal)) { throw 'API path does not match configured prefix.' }
        $relative = $relative.Substring($prefix.Length)
    }
    if ([string]::IsNullOrWhiteSpace($relative) -or $relative.StartsWith('/') -or $relative.Contains(':')) {
        throw 'API path must map to a relative path below Source.Root.'
    }
    $path = Get-FullPath (Join-Path $Config.Source.Root $relative)
    if (-not (Test-WithinPath $path $Config.Source.Root)) { throw 'Source path escapes configured library root.' }
    Assert-NoReparsePoint $path
    if ([IO.Path]::GetExtension($path) -ine '.flac') { throw 'Source is not a FLAC file.' }
    Write-SyncDiagnostic "[mapping] Resolved source: $path" $Config
    $path
}

function Invoke-Navidrome([string] $Endpoint, [hashtable] $Config, [hashtable] $Parameters = @{}) {
    Write-SyncDiagnostic "[api] POST $Endpoint (authentication fields omitted)" $Config
    $timer = [Diagnostics.Stopwatch]::StartNew()
    # POST keeps credentials out of URLs, request exception text, and common URL access logs.
    $salt = [Guid]::NewGuid().ToString('N')
    $bytes = [Text.Encoding]::UTF8.GetBytes($Config.Navidrome.Password + $salt)
    $md5 = [Security.Cryptography.MD5]::Create()
    try { $token = [BitConverter]::ToString($md5.ComputeHash($bytes)).Replace('-', '').ToLowerInvariant() } finally { $md5.Dispose() }
    $body = @{ u = $Config.Navidrome.Username; t = $token; s = $salt; v = '1.16.1'; c = 'Music-Sync'; f = 'json' }
    foreach ($key in $Parameters.Keys) { $body[$key] = $Parameters[$key] }
    try {
        $response = Invoke-RestMethod -Method Post -Uri ($Config.Navidrome.Url.TrimEnd('/') + '/rest/' + $Endpoint + '.view') -Body $body -TimeoutSec $Config.Navidrome.TimeoutSeconds -MaximumRedirection 0 -Verbose:$false -Debug:$false
        $data = $response.'subsonic-response' | ConvertTo-Json -Depth 50 | ConvertFrom-Json -AsHashtable
    } catch {
        $status = 'unavailable'
        if ($_.Exception.PSObject.Properties['Response'] -and $_.Exception.Response -and $_.Exception.Response.PSObject.Properties['StatusCode']) { $status = [int]$_.Exception.Response.StatusCode }
        Write-SyncDiagnostic "[api] $Endpoint failed; HTTP status=$status; exception=$($_.Exception.GetType().Name). Response body and request credentials omitted." $Config
        throw "Navidrome $Endpoint request failed. Check URL, connectivity, TLS and credentials (details suppressed)."
    }
    if (-not $data -or $data.status -ne 'ok') {
        Write-SyncDiagnostic "[api] $Endpoint returned a server-level error; server message omitted." $Config
        throw "Navidrome $Endpoint rejected the request (server message suppressed to protect credentials)."
    }
    Write-SyncDiagnostic "[api] $Endpoint succeeded in $($timer.ElapsedMilliseconds) ms" $Config
    $data
}

function Get-PlaylistSnapshot([hashtable] $Config) {
    $ping = Invoke-Navidrome 'ping' $Config
    $list = Invoke-Navidrome 'getPlaylists' $Config
    $available = @()
    if ($list.ContainsKey('playlists') -and $list.playlists.ContainsKey('playlist')) { $available = @($list.playlists.playlist) }
    $playlists = @($available | Where-Object { $_.name -ceq $Config.PlaylistName })
    Write-SyncDiagnostic "[playlist] $($available.Count) accessible playlists; $($playlists.Count) exact name matches" $Config
    if ($playlists.Count -ne 1) { throw "Expected exactly one exact playlist-name match; found $($playlists.Count)." }
    $result = Invoke-Navidrome 'getPlaylist' $Config @{ id = $playlists[0].id }
    $entries = @()
    if ($result.playlist.ContainsKey('entry')) { $entries = @($result.playlist.entry) }
    foreach ($track in $entries) {
        foreach ($key in @('artist','album','title','path','track','discNumber','duration')) {
            if (-not $track.ContainsKey($key)) { $track[$key] = $(if ($key -eq 'duration') { 0 } else { '' }) }
        }
        if (-not $track.id) { throw 'Playlist contains a track without an ID.' }
    }
    @{ Name = $Config.PlaylistName; CapturedUtc = [DateTime]::UtcNow.ToString('o'); Entries = $entries
       ServerVersion = $(if ($ping.ContainsKey('serverVersion')) { $ping.serverVersion } else { 'not reported' })
       ApiVersion = $ping.version }
}

function New-SyncState([hashtable] $Config) {
    @{ SchemaVersion = 1; Server = $Config.Navidrome.Url.TrimEnd('/'); CopyBehaviorValidated = $false
       MediaRoot = $Config.AppleMusic.MediaFolder; ImportRoot = $Config.AppleMusic.ImportFolder
       Tracks = @{}; LastSnapshot = $null; Reconciled = $false }
}

function Read-SyncState([string] $Path, [hashtable] $Config) {
    if (-not (Test-Path -LiteralPath $Path)) {
        if (Test-Path -LiteralPath ($Path + '.bak')) { throw 'Primary state is missing but a backup exists. Restore it explicitly; do not start an empty manifest.' }
        return New-SyncState $Config
    }
    try { $state = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable }
    catch { throw 'State cannot be read. Stop and restore a verified state backup; never reset to an empty manifest.' }
    if ($state.SchemaVersion -ne 1 -or $state.Server -cne $Config.Navidrome.Url.TrimEnd('/')) {
        throw 'State schema/server differs. Use separate state storage or explicitly migrate after reconciliation.'
    }
    if ($state.MediaRoot -ine $Config.AppleMusic.MediaFolder -or $state.ImportRoot -ine $Config.AppleMusic.ImportFolder) {
        throw 'Apple Music paths changed. Explicitly migrate/reconcile state before using a different destination.'
    }
    $state
}

function Write-SyncStateReplacement([string] $Temp, [string] $Path) {
    for ($attempt = 0; ; $attempt++) {
        try { [IO.File]::Replace($Temp, $Path, $Path + '.bak', $true); return }
        catch {
            # Windows readers/antivirus can briefly deny delete sharing. These
            # errors leave both original names intact, so an atomic retry is safe.
            $failure = $_.Exception
            while ($failure.InnerException) { $failure = $failure.InnerException }
            $code = $failure.HResult -band 0xFFFF
            if ($code -notin @(32,33,1175) -or $attempt -ge 20) { throw }
            Write-SyncDiagnostic "[journal] State file temporarily locked; retry $($attempt + 1)"
            Start-Sleep -Milliseconds 100
        }
    }
}

function Save-SyncState([hashtable] $State, [string] $Path) {
    $directory = [IO.Path]::GetDirectoryName((Get-FullPath $Path))
    [void][IO.Directory]::CreateDirectory($directory)
    $temp = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    $bytes = [Text.Encoding]::UTF8.GetBytes(($State | ConvertTo-Json -Depth 60))
    $stream = [IO.FileStream]::new($temp, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    if (Test-Path -LiteralPath $Path) { Write-SyncStateReplacement $temp $Path }
    else { [IO.File]::Move($temp, $Path) }
    Write-SyncDiagnostic "[journal] Saved $($State.Tracks.Count) track records: $Path"
}

function Set-TrackStage([hashtable] $Record, [string] $Stage, [string] $Reason = '') {
    $Record.Stage = $Stage; $Record.Reason = $Reason; $Record.UpdatedUtc = [DateTime]::UtcNow.ToString('o')
    Write-SyncDiagnostic "[track $($Record.Track.id)] stage=$Stage; reason=$Reason"
}

function New-TrackRecord([hashtable] $Track, [string] $Playlist) {
    @{ Track = $Track; Playlist = $Playlist; Stage = 'Eligible'; Reason = ''; UpdatedUtc = [DateTime]::UtcNow.ToString('o')
       Excluded = $false
       Source = ''; Copy = ''; CopyHash = ''; Output = ''; OutputHash = ''; Import = ''; SubmittedUtc = ''
       Destination = ''; Candidates = @(); MatchEvidence = $null }
}

function Test-TrackExcluded([hashtable] $Record) { $Record['Excluded'] -eq $true }

function Set-TrackExclusion([hashtable] $Record, [bool] $Excluded) {
    if ($Excluded -and ($Record.Stage -ne 'Failed' -or $Record.Import -or $Record.SubmittedUtc)) {
        throw 'Only failed tracks without an outstanding import can be excluded.'
    }
    # Keep stage, failure reason and recovery evidence intact for a later retry.
    $Record.Excluded = $Excluded
    $Record.UpdatedUtc = [DateTime]::UtcNow.ToString('o')
}

function Read-ExclusionInput([string] $Prompt) {
    if ([Console]::IsInputRedirected) { Write-Host ($Prompt + ': ') -NoNewline; return [Console]::ReadLine() }
    Read-Host $Prompt
}

function Select-TrackExclusions([hashtable] $State, [hashtable] $Config, [switch] $Restore, [switch] $CurrentPlaylistOnly) {
    $ids = @()
    if ($State.LastSnapshot) { $ids = @($State.LastSnapshot.Entries | ForEach-Object { [string]$_.id }) }
    $records = @($State.Tracks.Values | Where-Object {
        if ($CurrentPlaylistOnly -and [string]$_.Track.id -notin $ids) { return $false }
        if ($Restore) { Test-TrackExcluded $_ }
        else { $_.Stage -eq 'Failed' -and -not (Test-TrackExcluded $_) -and -not $_.Import -and -not $_.SubmittedUtc }
    } | Sort-Object { $_.Track.artist }, { $_.Track.title }, { $_.Track.id })
    if (-not $records.Count) {
        Write-Host $(if ($Restore) { 'No excluded tracks.' } else { 'No failed tracks available to exclude.' })
        return
    }
    Write-SyncHeader $(if ($Restore) { 'Restore excluded tracks' } else { 'Skip failed tracks' }) 'Choose tracks to update for future runs. Music files are kept.'
    for ($i = 0; $i -lt $records.Count; $i++) {
        $record = $records[$i]
        Write-SyncOption ($i + 1) (Protect-ReportText ("{0} — {1}" -f $record.Track.artist, $record.Track.title) $Config)
        Write-SyncText (Protect-ReportText ("{0} | {1}" -f $record.Track.album, $record.Reason) $Config) Gray 6
    }
    $action = if ($Restore) { 'restore' } else { 'exclude' }
    while ($true) {
        $answer = Read-ExclusionInput "Numbers to $action (e.g. 1,3), A for all, or Enter to go back"
        if ([string]::IsNullOrWhiteSpace($answer)) { return }
        $selected = [Collections.Generic.HashSet[int]]::new()
        $valid = $true
        if ($answer.Trim() -ieq 'A') { foreach ($i in 0..($records.Count - 1)) { [void]$selected.Add($i) } }
        else {
            foreach ($token in ($answer.Trim() -split '[,\s]+')) {
                $number = 0
                if (-not [int]::TryParse($token, [ref]$number) -or $number -lt 1 -or $number -gt $records.Count) { $valid = $false; break }
                [void]$selected.Add($number - 1)
            }
        }
        if (-not $valid) { Write-Host 'Choose only numbers from the list, A, or Enter.' -ForegroundColor Yellow; continue }
        foreach ($i in $selected) { Set-TrackExclusion $records[$i] (-not $Restore) }
        Save-SyncState $State $Config.Paths.StateFile
        Write-Host ("Saved: {0} track(s) {1}." -f $selected.Count, $(if ($Restore) { 'restored for the next run' } else { 'excluded from future runs' })) -ForegroundColor Green
        return
    }
}

function Show-TrackExclusions([hashtable] $Config) {
    $Config.Paths.StateFile = Get-FullPath $Config.Paths.StateFile
    foreach ($key in @('MediaFolder','ImportFolder')) { $Config.AppleMusic[$key] = Get-FullPath $Config.AppleMusic[$key] }
    Assert-NoReparsePoint $Config.Paths.StateFile
    $lock = Enter-SyncLock $Config.Paths.StateFile
    try {
        $state = Read-SyncState $Config.Paths.StateFile $Config
        while ($true) {
            $excluded = @($state.Tracks.Values | Where-Object { Test-TrackExcluded $_ } | Sort-Object { $_.Track.artist }, { $_.Track.title })
            Write-SyncHeader 'Excluded tracks' "$($excluded.Count) saved / skipped on future runs"
            if (-not $excluded.Count) { Write-SyncText 'Your skip list is empty. Add failed tracks to leave them out of the next run.' }
            foreach ($record in $excluded) {
                Write-SyncText (Protect-ReportText ("{0} — {1} ({2})" -f $record.Track.artist, $record.Track.title, $record.Track.album) $Config)
            }
            Write-SyncSection 'Manage skip list'
            Write-SyncOption '1' 'Add failed tracks'
            Write-SyncOption '2' 'Restore selected tracks'
            Write-SyncOption '3' 'Restore all'
            Write-SyncOption '0' 'Back'
            $choice = Read-ExclusionInput 'Choose an option'
            if ([string]::IsNullOrWhiteSpace($choice) -or $choice.Trim() -eq '0') { return }
            switch ($choice.Trim()) {
                '1' { Select-TrackExclusions $state $Config }
                '2' { Select-TrackExclusions $state $Config -Restore }
                '3' {
                    if (-not $excluded.Count) { Write-Host 'No excluded tracks.'; continue }
                    foreach ($record in $excluded) { Set-TrackExclusion $record $false }
                    Save-SyncState $state $Config.Paths.StateFile
                    Write-Host "Restored $($excluded.Count) track(s) for the next run." -ForegroundColor Green
                }
                default { Write-Host 'Choose 1, 2, 3, or 0.' -ForegroundColor Yellow }
            }
        }
    } finally { $lock.Dispose() }
}

function Confirm-Track([hashtable] $Record, [hashtable] $Media, [string] $Method) {
    $Record.Remove('MissingDestination')
    $Record.Destination = $Media.Path
    $Record.MatchEvidence = @{ Method = $Method; Duration = $Media.Duration; Tags = $Media.Tags; ConfirmedUtc = [DateTime]::UtcNow.ToString('o') }
    Set-TrackStage $Record 'Confirmed'
    Write-SyncDiagnostic "[confirmed $($Record.Track.id)] destination='$($Media.Path)'; evidence=$Method"
}

function Get-ScanWorkerCount([hashtable] $Config) {
    $workers = 4
    if ($Config.ContainsKey('Processing') -and $Config.Processing.ContainsKey('ScanWorkers')) { $workers = $Config.Processing.ScanWorkers }
    if ($workers -is [bool] -or $workers -is [string] -or $null -eq $workers -or $workers -notin 1..8) {
        throw 'Processing.ScanWorkers must be an integer from 1 to 8.'
    }
    [int]$workers
}

function Write-SongScanProgress([int] $Scanned, [int] $Total, [hashtable] $Display, [switch] $Finished) {
    Write-UnattendedProgress $Display['Progress'] $Scanned -Finished:$Finished
    if (-not $Display.Interactive) {
        if ($Finished) { Write-Host "  Scanned $Scanned / $Total songs." }
        return
    }
    if (-not $Finished -and $Scanned -gt 0 -and $Display.Timer.ElapsedMilliseconds -lt 250) { return }
    $Display.Timer.Restart()
    $label = "Scanning  $Scanned / $Total songs"
    $barWidth = [Math]::Min(20, (Get-SyncConsoleWidth) - $label.Length - 7)
    if ($barWidth -ge 4) {
        $filled = if ($Total -gt 0) { [int][Math]::Min($barWidth, [Math]::Floor($barWidth * $Scanned / $Total)) } else { 0 }
        $bar = ('━' * $filled) + ('·' * ($barWidth - $filled))
        $label = "Scanning  [$bar]  $Scanned / $Total songs"
    }
    if (($label.Length + 2) -gt (Get-SyncConsoleWidth)) {
        # Tiny windows cannot hold an inline meter. Use wrapped progress instead.
        Write-SyncText $label Cyan
        return
    }
    Write-Host ("`r" + ('  ' + $label).PadRight((Get-SyncConsoleWidth))) -NoNewline -ForegroundColor Cyan
    if ($Finished) { Write-Host '' }
}

function Get-ManagedIndex([hashtable] $Config, [switch] $Unattended) {
    $workerCount = Get-ScanWorkerCount $Config
    Write-SyncDiagnostic "[scan] Inspecting managed media: $($Config.AppleMusic.MediaFolder); import folder excluded" $Config
    $index = [Collections.Generic.List[object]]::new()
    $paths = [Collections.Generic.List[string]]::new()
    $warnings = [Collections.Generic.List[string]]::new()
    # Enumerate ourselves so reparse points and excluded trees are never followed.
    $queue = [Collections.Generic.Queue[string]]::new(); $queue.Enqueue($Config.AppleMusic.MediaFolder)
    while ($queue.Count) {
        $dir = $queue.Dequeue()
        foreach ($item in Get-ChildItem -LiteralPath $dir -Force -ErrorAction Stop) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                $warnings.Add("Skipped reparse point: $($item.FullName)"); continue
            }
            if ($item.PSIsContainer) {
                if ($item.FullName -ieq $Config.AppleMusic.ImportFolder -or (Test-WithinPath $item.FullName $Config.AppleMusic.ImportFolder)) { continue }
                $queue.Enqueue($item.FullName); continue
            }
            if ($item.Extension -notin @('.m4a','.mp3','.aac','.wav','.aiff','.aif','.flac','.mp4')) { continue }
            $paths.Add($item.FullName)
        }
    }
    $workerCount = [Math]::Min($workerCount, $paths.Count)
    Write-SyncDiagnostic "[scan] Probing $($paths.Count) files using $workerCount worker(s)" $Config
    $scanned = 0
    $progress = if ($Unattended) { New-UnattendedProgress 'Scanning library' $paths.Count 'songs scanned' }
    $scanDisplay = @{ Interactive = -not [Console]::IsOutputRedirected; Timer = [Diagnostics.Stopwatch]::StartNew(); Progress = $progress }
    Write-SongScanProgress $scanned $paths.Count $scanDisplay
    if ($workerCount -eq 1) {
        foreach ($path in $paths) {
            try { Assert-NoReparsePoint $path; $index.Add((Get-MediaInfo $path $Config)) }
            catch { $warnings.Add("Cannot inspect managed file: $path") }
            $scanned++
            Write-SongScanProgress $scanned $paths.Count $scanDisplay
        }
    } elseif ($workerCount -gt 1) {
        $pending = [Collections.Concurrent.ConcurrentQueue[string]]::new($paths)
        $jobs = [Collections.Generic.List[object]]::new()
        $received = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        # Workers only receive the probe executable, never account credentials.
        $probeConfig = @{ Tools = @{ FFprobe = $Config.Tools.FFprobe } }
        try {
            for ($i = 0; $i -lt $workerCount; $i++) {
                $jobs.Add((Start-ThreadJob -ThrottleLimit $workerCount -ArgumentList $script:ModuleFile,$pending,$probeConfig -ScriptBlock {
                    param($modulePath, $pending, $probeConfig)
                    Import-Module $modulePath -Verbose:$false
                    $path = ''
                    while ($pending.TryDequeue([ref]$path)) {
                        try {
                            Assert-NoReparsePoint $path
                            @{ Path = $path; Media = (Get-MediaInfo $path $probeConfig) }
                        } catch { @{ Path = $path; Media = $null } }
                    }
                }))
            }
            Receive-Job -Job $jobs.ToArray() -Wait -ErrorAction SilentlyContinue | ForEach-Object {
                [void]$received.Add($_.Path)
                if ($_.Media) { $index.Add($_.Media) }
                else { $warnings.Add("Cannot inspect managed file: $($_.Path)") }
                $scanned = $received.Count
                Write-SongScanProgress $scanned $paths.Count $scanDisplay
            }
            foreach ($path in $paths) {
                if (-not $received.Contains($path)) { $warnings.Add("Scan worker did not return a result: $path") }
            }
        } finally {
            foreach ($job in $jobs) { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
        }
    }
    Write-SongScanProgress $scanned $paths.Count $scanDisplay -Finished
    # An incomplete index cannot establish that a track is missing.
    Write-SyncDiagnostic "[scan] $($index.Count) media files indexed; $($warnings.Count) warnings" $Config
    @{ Items = @($index | Sort-Object Path); Warnings = @($warnings | Sort-Object); Complete = $warnings.Count -eq 0 }
}

function Get-ImportVerificationIndex([hashtable] $Config, [hashtable] $Baseline, $Tracker) {
    if (-not $Tracker -or $Tracker.Overflowed) { throw 'Import change tracking is incomplete. Run Start again to establish a fresh baseline; artifacts retained.' }
    $items = @{}; $warnings = @(); $probed = 0
    foreach ($media in $Baseline.Items) { $items[$media.Path] = $media }
    Start-Sleep -Milliseconds 200
    $changed = @($Tracker.Paths | Where-Object {
        (Test-WithinPath $_ $Config.AppleMusic.MediaFolder) -and
        -not (Test-WithinPath $_ $Config.AppleMusic.ImportFolder)
    })
    Write-SyncDiagnostic "[verify] Checking $($changed.Count) changed paths; reusing $($items.Count) baseline entries" $Config
    $queue = [Collections.Generic.Queue[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $changed) { $queue.Enqueue($path) }
    while ($queue.Count) {
        $path = $queue.Dequeue()
        if (-not $seen.Add($path) -or (Test-WithinPath $path $Config.AppleMusic.ImportFolder) -or $path -ieq $Config.AppleMusic.ImportFolder) { continue }
        $items.Remove($path)
        if (-not (Test-Path -LiteralPath $path)) {
            # A removed/renamed directory invalidates cached children too.
            foreach ($key in @($items.Keys)) { if (Test-WithinPath $key $path) { $items.Remove($key) } }
            continue
        }
        try {
            Assert-NoReparsePoint $path
            $file = Get-Item -LiteralPath $path
            if ($file.PSIsContainer) {
                foreach ($child in Get-ChildItem -LiteralPath $path -Force -ErrorAction Stop) { $queue.Enqueue($child.FullName) }
                continue
            }
            if ($file.Extension -notin @('.m4a','.mp3','.aac','.wav','.aiff','.aif','.flac','.mp4')) { continue }
            $probed++
            $items[$path] = Get-MediaInfo $path $Config
        } catch { $warnings += "Cannot inspect changed managed file: $path" }
    }
    Write-SyncDiagnostic "[verify] Probed $probed changed media file(s); no full library rescan" $Config
    @{Items=@($items.Values | Sort-Object Path); Warnings=$warnings; ProbedFiles=$probed; Complete=($warnings.Count -eq 0 -and -not $Tracker.Overflowed)}
}

function Copy-VerifiedSource([string] $Source, [string] $Destination) {
    Assert-NoReparsePoint $Source; Assert-NoReparsePoint $Destination
    $before = Get-Item -LiteralPath $Source
    $length = $before.Length; $mtime = $before.LastWriteTimeUtc.Ticks
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
    $partial = $Destination + '.partial'
    if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
    $inputStream = [IO.FileStream]::new($Source, 'Open', 'Read', 'Read')
    $outputStream = $null; $hash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
    try {
        $outputStream = [IO.FileStream]::new($partial, 'CreateNew', 'Write', 'None')
        $buffer = [byte[]]::new(1MB)
        while (($read = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $hash.AppendData($buffer, 0, $read); $outputStream.Write($buffer, 0, $read)
        }
        $outputStream.Flush($true)
        $sourceHash = [BitConverter]::ToString($hash.GetHashAndReset()).Replace('-', '')
    } finally {
        $inputStream.Dispose(); if ($outputStream) { $outputStream.Dispose() }; $hash.Dispose()
    }
    $after = Get-Item -LiteralPath $Source
    if ($after.Length -ne $length -or $after.LastWriteTimeUtc.Ticks -ne $mtime -or (Get-Item -LiteralPath $partial).Length -ne $length) {
        throw 'Source changed during copy or copy length differs.'
    }
    if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -cne $sourceHash) { throw 'Local source-copy SHA-256 verification failed.' }
    [IO.File]::Move($partial, $Destination, $true)
    $sourceHash
}

function Test-Artifact([string] $Path, [string] $Hash) {
    if (-not $Path -or -not $Hash -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    Assert-NoReparsePoint $Path
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ceq $Hash
}

function Get-TranscodeArguments([hashtable] $Source, [string] $InputPath, [string] $OutputPath) {
    if ($Source.Codec -ne 'flac' -or $Source.Bits -notin @(16,24)) { throw 'Unsupported or unclassifiable bit depth: only 16/24-bit FLAC is accepted.' }
    if ($Source.Channels -notin @(1,2)) { throw 'Unsupported channel count for the target iPod; no automatic downmix.' }
    $dither = $(if ($Source.Bits -eq 24) { 'triangular' } else { 'none' })
    $args = @('-hide_banner','-nostdin','-v','error','-xerror','-y','-i',$InputPath,'-map','0:a:0','-map_metadata','0',
        '-c:a','alac','-af',"aresample=44100:osf=s16:dither_method=$dither",'-sample_fmt','s16p','-ar','44100')
    if ($Source.Artwork) {
        $args += @('-map',"0:$($Source.ArtworkIndex)",'-c:v','mjpeg','-q:v','2','-disposition:v:0','attached_pic')
    } else { $args += '-vn' }
    $args + @('-f','ipod',$OutputPath)
}

function Assert-Decodable([string] $Path, [hashtable] $Config, [double] $ExpectedDuration = 0) {
    $result = Invoke-Tool $Config.Tools.FFmpeg @('-hide_banner','-nostdin','-v','error','-xerror','-nostats','-progress','pipe:1','-i',$Path,'-map','0:a:0','-f','null','-')
    if ($result.ExitCode -ne 0) { throw "Audio decode validation failed: $($result.Error)" }
    if ($ExpectedDuration -gt 0) {
        $times = [regex]::Matches($result.Output, '(?m)^out_time_us=(\d+)\r?$')
        if (-not $times.Count) { throw 'Audio decode validation did not report a duration.' }
        $decoded = [double]::Parse($times[$times.Count - 1].Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture) / 1000000
        if ([Math]::Abs($decoded - $ExpectedDuration) -gt 0.1) {
            $actual = $decoded.ToString('F3', [Globalization.CultureInfo]::InvariantCulture)
            $declared = $ExpectedDuration.ToString('F3', [Globalization.CultureInfo]::InvariantCulture)
            throw "Decoded duration ($actual s) differs from source header ($declared s). Inspect the original FLAC for truncation or incorrect duration metadata."
        }
    }
}

function Test-PreservedMetadataTag([string] $Key, [string] $Expected, [hashtable] $Tags, [string] $Path) {
    if ($Tags.ContainsKey($Key) -and $Tags[$Key] -ceq $Expected) { return $true }
    # Some ffprobe versions do not expose the iTunes freeform artists field.
    if ($Key -eq 'artists') {
        return [MusicSync.Mp4MetadataV2]::ReadFreeform($Path, $Key) -ceq $Expected
    }
    return $false
}

function Assert-ConvertedMedia([hashtable] $Source, [string] $Path, [hashtable] $Config) {
    $output = Get-MediaInfo $Path $Config
    if ($output.Codec -ne 'alac' -or $output.Bits -ne 16 -or $output.Rate -ne 44100 -or $output.Channels -ne $Source.Channels) {
        throw 'Transcoded output does not match required ALAC audio profile.'
    }
    if ([Math]::Abs($output.Duration - $Source.Duration) -gt 0.1) { throw 'Transcoded duration differs from source.' }
    foreach ($key in $Source.Tags.Keys) {
        # Container/encoder housekeeping is rewritten by FFmpeg, not musical metadata.
        if ($key -in @('encoder','major_brand','minor_version','compatible_brands','vendor','vendor_id')) { continue }
        if (-not (Test-PreservedMetadataTag $key $Source.Tags[$key] $output.Tags $Path)) {
            throw "Metadata could not be preserved in M4A: $key"
        }
    }
    if ($Source.Artwork -and (-not $output.Artwork -or $output.ArtworkCodec -ne 'mjpeg')) { throw 'Embedded JPEG artwork was not preserved.' }
    Assert-Decodable $Path $Config
    $output
}

function Complete-Mp4Metadata([hashtable] $Source, [string] $Path, [hashtable] $Config) {
    $output = Get-MediaInfo $Path $Config
    $missing = [Collections.Generic.Dictionary[string,string]]::new()
    foreach ($key in @($Source.Tags.Keys | Sort-Object)) {
        if ($key -in @('encoder','major_brand','minor_version','compatible_brands','vendor','vendor_id')) { continue }
        if (-not $output.Tags.ContainsKey($key) -or $output.Tags[$key] -cne $Source.Tags[$key]) {
            $missing.Add($key, $Source.Tags[$key])
        }
    }
    if ($missing.Count) {
        Write-SyncDiagnostic "[metadata] Preserving $($missing.Count) additional FLAC tags as iTunes freeform fields" $Config
        [MusicSync.Mp4MetadataV2]::Append($Path, $missing)
    }
}

function Convert-Track([string] $InputPath, [string] $OutputPath, [hashtable] $Config) {
    $sourceInvalid = $false
    try {
        $source = Get-MediaInfo $InputPath $Config
        Write-SyncDiagnostic "[transcode] Source=$InputPath; codec=$($source.Codec); bits=$($source.Bits); rate=$($source.Rate); channels=$($source.Channels); artwork=$($source.Artwork)" $Config
        $args = Get-TranscodeArguments $source $InputPath ($OutputPath + '.partial')
        Write-SyncDiagnostic "[transcode] Target=ALAC 16-bit/44100 Hz; dither=$(if ($source.Bits -eq 24) {'triangular'} else {'none'}); output=$OutputPath" $Config
        try { Assert-Decodable $InputPath $Config $source.Duration }
        catch { $sourceInvalid = $true; throw }
        $result = Invoke-Tool $Config.Tools.FFmpeg $args
        if ($result.ExitCode -ne 0) { throw "Transcode failed: $($result.Error)" }
        Complete-Mp4Metadata $source ($OutputPath + '.partial') $Config
        [void](Assert-ConvertedMedia $source ($OutputPath + '.partial') $Config)
        [IO.File]::Move(($OutputPath + '.partial'), $OutputPath, $true)
        Write-SyncDiagnostic '[transcode] Output passed profile, metadata, artwork and full-decode validation; recording SHA-256' $Config
        @{ Success = $true; Hash = (Get-FileHash -LiteralPath $OutputPath -Algorithm SHA256).Hash; Reason = ''; Skipped = $false }
    } catch {
        if (Test-Path -LiteralPath ($OutputPath + '.partial')) { Remove-Item -LiteralPath ($OutputPath + '.partial') -Force }
        @{ Success = $false; Hash = ''; Reason = $_.Exception.Message; Skipped = $_.Exception.Message -like 'Unsupported*'; SourceInvalid = $sourceInvalid }
    }
}

function Assert-Configuration([hashtable] $Config) {
    Write-SyncDiagnostic '[preflight] Checking configuration, executable paths and folder access' $Config
    foreach ($setting in @(
        @{Section='Navidrome';Key='AllowHttp'}, @{Section='AppleMusic';Key='CopySettingConfirmed'},
        @{Section='Matching';Key='IgnoreCase'}, @{Section='Matching';Key='CollapseWhitespace'}
    )) {
        if ($Config[$setting.Section][$setting.Key] -isnot [bool]) { throw "$($setting.Section).$($setting.Key) must be a JSON boolean (true or false), without quotes." }
    }
    foreach ($value in @($Config.Navidrome.Url, $Config.Navidrome.Username, $Config.Navidrome.Password, $Config.PlaylistName,
        $Config.Source.Root, $Config.AppleMusic.ImportFolder, $Config.AppleMusic.MediaFolder,
        $Config.Paths.StateFile, $Config.Paths.Workspace, $Config.Paths.Reports)) {
        if ([string]::IsNullOrWhiteSpace($value) -or $value -match 'example\.(net|com)|<[^>]+>') {
            throw 'Required configuration is empty or still contains an example placeholder. Edit your local Config.json or choose Start for guided setup.'
        }
    }
    $uri = $null
    if (-not [Uri]::TryCreate($Config.Navidrome.Url, 'Absolute', [ref]$uri) -or $uri.Scheme -notin @('http','https') -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
        throw 'Navidrome URL must be HTTP(S), with no embedded credentials, query, or fragment.'
    }
    if ($uri.Scheme -ne 'https' -and -not $Config.Navidrome.AllowHttp) { throw 'HTTP requires explicit Navidrome.AllowHttp opt-in.' }
    if ($Config.Navidrome.AuthMode -ne 'TokenPassword') { throw 'Only verified Subsonic TokenPassword authentication is implemented.' }
    if ($Config.AppleMusic.WaitSeconds -lt 180 -or $Config.AppleMusic.WaitSeconds -gt 300) { throw 'Batch wait must be 180–300 seconds.' }
    if ($Config.Matching.DurationToleranceSeconds -lt 0 -or $Config.Matching.DurationToleranceSeconds -gt 10) { throw 'Duration tolerance must be between 0 and 10 seconds.' }
    if ($Config.Matching.UnicodeNormalization -notin @('FormC','FormD','FormKC','FormKD')) { throw 'Invalid Unicode normalization form.' }
    if ($Config.Processing.CopyWorkers -ne 1 -or $Config.Processing.TranscodeWorkers -notin 1..8) { throw 'Use one copy worker and 1–8 transcode workers.' }
    [void](Get-ScanWorkerCount $Config)
    if ($Config.Processing.ReserveGiB -lt 0 -or $Config.Processing.ReportRetentionDays -lt 1) { throw 'Invalid reserve or report retention.' }
    foreach ($tool in @('FFmpeg','FFprobe')) {
        try { $Config.Tools[$tool] = (Get-Command $Config.Tools[$tool] -CommandType Application -ErrorAction Stop).Source }
        catch { throw "$tool executable is unavailable; configure its full path." }
        $result = Invoke-Tool $Config.Tools[$tool] @('-version')
        if ($result.ExitCode -ne 0) { throw "$tool version check failed." }
        Write-SyncDiagnostic "[preflight] $tool executable=$($Config.Tools[$tool]); version=$(($result.Output -split '\r?\n')[0])" $Config
    }
    foreach ($path in @($Config.Source.Root, $Config.AppleMusic.MediaFolder, $Config.AppleMusic.ImportFolder)) {
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "Configured directory is unavailable: $path" }
        Assert-NoReparsePoint $path
    }
    foreach ($key in @('Root')) { $Config.Source[$key] = Get-FullPath $Config.Source[$key] }
    foreach ($key in @('MediaFolder','ImportFolder')) { $Config.AppleMusic[$key] = Get-FullPath $Config.AppleMusic[$key] }
    foreach ($key in @('StateFile','Workspace','Reports')) { $Config.Paths[$key] = Get-FullPath $Config.Paths[$key]; Assert-NoReparsePoint $Config.Paths[$key] }
    if (-not (Test-WithinPath $Config.AppleMusic.ImportFolder $Config.AppleMusic.MediaFolder)) { throw 'Import folder must be a distinct subdirectory of the managed-media root.' }
    # Never allow temp cleanup or report retention to touch the source or destination trees.
    $trees = @($Config.Source.Root, $Config.AppleMusic.MediaFolder, $Config.Paths.Workspace, $Config.Paths.Reports, [IO.Path]::GetDirectoryName($Config.Paths.StateFile))
    for ($i = 0; $i -lt $trees.Count; $i++) {
        for ($j = $i + 1; $j -lt $trees.Count; $j++) {
            if ($trees[$i] -ieq $trees[$j] -or (Test-WithinPath $trees[$i] $trees[$j]) -or (Test-WithinPath $trees[$j] $trees[$i])) {
                throw 'Source, managed media, workspace, reports and state directories must be separate non-overlapping trees.'
            }
        }
    }
}

function Enter-SyncLock([string] $StatePath) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($StatePath))
    try { [IO.FileStream]::new(($StatePath + '.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -is [IO.IOException] -and ($cause.HResult -band 0xffff) -in @(32, 33)) {
            throw [TimeoutException]::new('Another run owns the state lock.')
        }
        throw
    }
}

function Test-DirectoryWrite([string] $Directory) {
    [void][IO.Directory]::CreateDirectory($Directory)
    $test = Join-Path $Directory ([Guid]::NewGuid().ToString('N') + '.tmp')
    $stream = [IO.FileStream]::new($test, 'CreateNew', 'Write', 'None')
    try { $stream.WriteByte(0); $stream.Flush($true) } finally { $stream.Dispose() }
    Remove-Item -LiteralPath $test
}

function Get-BatchStorageEstimate([object[]] $Records) {
    $workspace = 0.0; $destination = 0.0
    foreach ($record in $Records) {
        if (-not $record.Source) { continue }
        $size = (Get-Item -LiteralPath $record.Source).Length
        # Target PCM is always 16-bit/44.1kHz, at most stereo. Allow ALAC/container
        # overhead and the entire input size again as an upper bound on tags/artwork.
        $output = ([Math]::Ceiling([double]$record.Track.duration) + 1) * 44100 * 2 * 2 * 1.05 + $size + 1MB
        $workspace += $size + $output
        $destination += $output
    }
    @{ Workspace = $workspace; Destination = $destination }
}

function Assert-DiskSpace([object[]] $Records, [hashtable] $Config) {
    $estimate = Get-BatchStorageEstimate $Records
    $reserve = [double]$Config.Processing.ReserveGiB * 1GB
    $workspaceDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Config.Paths.Workspace))
    $mediaDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Config.AppleMusic.MediaFolder))
    $needed = $estimate.Workspace + $reserve
    # Completed workspace outputs coexist with the submitted/managed batch.
    if ($workspaceDrive.Name -ieq $mediaDrive.Name) { $needed += $estimate.Destination }
    Write-SyncDiagnostic "[storage] Workspace volume needs $([Math]::Round($needed / 1GB, 2)) GiB including reserve; free=$([Math]::Round($workspaceDrive.AvailableFreeSpace / 1GB, 2)) GiB" $Config
    if ($workspaceDrive.AvailableFreeSpace -lt $needed) { throw 'Insufficient workspace free space for conservative batch estimate plus reserve.' }
    if ($workspaceDrive.Name -ine $mediaDrive.Name -and $mediaDrive.AvailableFreeSpace -lt ($estimate.Destination + $reserve)) {
        throw 'Insufficient Apple Music volume free space for conservative batch estimate plus reserve.'
    }
}

function Initialize-MusicSync([string] $ConfigPath, [string] $ScriptPath, [switch] $InstallShortcut, [switch] $Quiet) {
    Assert-Runtime
    $ConfigPath = Get-FullPath $ConfigPath
    if ([IO.Path]::GetExtension($ConfigPath) -ine '.json') { throw 'Choose a .json configuration path. The previous .ps1 file is preserved and can be migrated by Start.' }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($ConfigPath))
    if (-not (Test-Path -LiteralPath $ConfigPath)) {
        $template = Get-Content -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($ScriptPath)) 'Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
        $legacyPath = [IO.Path]::ChangeExtension($ConfigPath, '.ps1')
        if (Test-Path -LiteralPath $legacyPath -PathType Leaf) {
            $old = Convert-LegacyConfiguration $legacyPath
            foreach ($key in $old.Keys) { $template[$key] = $old[$key] }
            Write-Host 'Migrated previous settings into JSON without executing the old script. The original is preserved.'
        }
        Write-PrivateJson $ConfigPath $template
    }
    Set-PrivateAcl $ConfigPath
    if (-not $Quiet) {
    Write-Host "Edit configuration: $ConfigPath"
    Write-Host 'Choose Start for guided setup, or edit JSON values. CopySettingConfirmed uses true/false.'
    Write-Host 'No connection, library or import settings have been changed.'
    try {
        Get-StartApps | Where-Object Name -match '^Apple Music$' | ForEach-Object { Write-Host ("LaunchTarget candidate: shell:AppsFolder\" + $_.AppID) }
    } catch { Write-Host 'LaunchTarget could not be discovered; configure the installed app launch target explicitly.' }
    }
    if ($InstallShortcut) {
        $config = Read-Configuration $ConfigPath
        $pwsh = (Get-Process -Id $PID).Path
        if ($pwsh -match 'CodexPrimaryRuntime|\.codex[\\/]') {
            $candidates = @('C:\Program Files\PowerShell\7\pwsh.exe', "$env:LOCALAPPDATA\Microsoft\PowerShell\7\pwsh.exe")
            $found = @($candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1)
            $pwsh = $(if ($found.Count) { $found[0] } else { '' })
        }
        if (-not $pwsh -or $pwsh -match 'CodexPrimaryRuntime') { throw 'Install standalone PowerShell 7 before installing the desktop shortcut. Codex runtime is not a supported shortcut target.' }
        $version = Invoke-Tool $pwsh @('-NoProfile','-NonInteractive','-Command','$PSVersionTable.PSVersion.Major')
        if ($version.ExitCode -ne 0 -or [int]$version.Output.Trim() -lt 7) { throw 'Shortcut target is not PowerShell 7 or later.' }
        if ($ConfigPath.Contains('"') -or $ScriptPath.Contains('"')) { throw 'Unsupported quote in shortcut path.' }
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($config.Paths.Shortcut)
        $shortcut.TargetPath = $pwsh
        $shortcut.Arguments = '-NoProfile -File "' + $ScriptPath + '" Start -ConfigPath "' + $ConfigPath + '" -Pause'
        $shortcut.WorkingDirectory = [IO.Path]::GetDirectoryName($ScriptPath)
        $shortcut.Description = 'Prepare Navidrome playlist for Apple Music; sync iPod manually'
        $shortcut.Save()
        Write-Host "Shortcut installed: $($config.Paths.Shortcut)"
    }
}

function Remove-OwnedArtifacts([hashtable] $Record, [hashtable] $State, [hashtable] $Config, [hashtable] $Counts) {
    if ($Record.Stage -ne 'Confirmed') { return }
    if ($State.CopyBehaviorValidated -and $Record.Import -and (Test-Path -LiteralPath $Record.Import)) {
        if (-not (Test-WithinPath $Record.Import $Config.AppleMusic.ImportFolder)) { throw 'Journal import path is outside the configured import folder.' }
        if (Test-Artifact $Record.Import $Record.OutputHash) {
            Remove-Item -LiteralPath $Record.Import -Force; $Counts.LeftoversDeleted++
            Write-SyncDiagnostic "[cleanup $($Record.Track.id)] Deleted positively confirmed import leftover: $($Record.Import)" $Config
        } else { $Counts.Warnings += "Confirmed track has a changed import leftover; retained: $($Record.Import)" }
    }
    foreach ($path in @($Record.Copy, $Record.Output, $Record['ManualImport'])) {
        if (-not $path) { continue }
        if (-not (Test-WithinPath $path $Config.Paths.Workspace)) { throw 'Journal artifact escapes the workspace.' }
        Assert-NoReparsePoint $path
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        if (Test-Path -LiteralPath ($path + '.partial')) { Remove-Item -LiteralPath ($path + '.partial') -Force }
    }
}

function Update-Reconciliation([hashtable] $State, [hashtable] $Snapshot, [object[]] $Index, [hashtable] $Counts, [hashtable] $Config) {
    # The caller must supply a complete scan before absence is actionable.
    $currentIds = [Collections.Generic.HashSet[string]]::new()
    $managedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($media in $Index) { [void]$managedPaths.Add($media.Path) }
    foreach ($track in $Snapshot.Entries) {
        [void]$currentIds.Add([string]$track.id)
        if (-not $State.Tracks.ContainsKey([string]$track.id)) { $State.Tracks[[string]$track.id] = New-TrackRecord $track $Snapshot.Name }
        else {
            $existing = $State.Tracks[[string]$track.id]
            if (Test-TrackExcluded $existing) { $existing.Track = $track; continue }
            # A server/client path-setting change must reach tracks that have not
            # produced reusable artifacts. Preserve evidence for every handoff.
            if ($existing.Stage -ne 'Confirmed' -and -not $existing.Import -and -not $existing.SubmittedUtc -and
                -not $existing.CopyHash -and -not $existing.OutputHash) {
                if ($existing.Track.path -cne $track.path) {
                    Write-SyncDiagnostic "[refresh $($track.id)] Adopting updated API path before any completed copy/import" $Config
                    $existing.Source = ''
                    if ($existing.Stage -eq 'Failed') { Set-TrackStage $existing 'Eligible' }
                }
                $existing.Track = $track
            }
        }
    }
    # Include historical pending submissions even when they have left this playlist.
    foreach ($record in $State.Tracks.Values) {
        if (Test-TrackExcluded $record) { continue }
        Resolve-ImportRename $record $Config
        if ($record.Stage -eq 'Confirmed') {
            if (-not $currentIds.Contains([string]$record.Track.id) -or $managedPaths.Contains($record.Destination)) { continue }
            $record.MissingDestination = $true
            $Counts.MissingConfirmed = [int]$Counts['MissingConfirmed'] + 1
            Write-SyncDiagnostic "[missing $($record.Track.id)] Previously confirmed destination is absent: $($record.Destination)" $Config
        }
        $restoring = $record.ContainsKey('MissingDestination') -and $record.MissingDestination
        $match = Get-MatchResult $record.Track $Index $Config
        $method = 'MetadataDurationReconciliation'
        if (($record.Import -or $record.SubmittedUtc) -and $record.OutputHash -and $match.Kind -ne 'Unique') {
            # This is identity of our already validated ALAC submission, never a
            # comparison between FLAC bytes and ALAC bytes. Apple may retag albums.
            $outputSize = $(if ($record.Output -and (Test-Path -LiteralPath $record.Output -PathType Leaf)) { (Get-Item -LiteralPath $record.Output).Length } else { 0 })
            $exact = @($Index | Where-Object {
                $media = $_
                if (-not (Test-WithinPath $media.Path $Config.AppleMusic.MediaFolder) -or
                    (Test-WithinPath $media.Path $Config.AppleMusic.ImportFolder) -or
                    -not (Test-Path -LiteralPath $media.Path -PathType Leaf)) { return $false }
                $size = $(if ($media.ContainsKey('Size')) { $media.Size } else { (Get-Item -LiteralPath $media.Path).Length })
                if ($outputSize -and $size -ne $outputSize) { return $false }
                Assert-NoReparsePoint $media.Path
                Test-Artifact $media.Path $record.OutputHash
            })
            if ($exact.Count -eq 1) {
                $match = @{ Kind='Unique'; Candidates=$exact; Reason='' }
                $method = 'SubmittedOutputSHA256'
            } elseif ($exact.Count -gt 1) {
                $match = @{ Kind='Ambiguous'; Candidates=$exact; Reason='Multiple managed copies of the submitted output' }
            }
        }
        Write-SyncDiagnostic "[match $($record.Track.id)] $($match.Kind); candidates=$($match.Candidates.Count); duration=$($record.Track.duration)s; API path='$($record.Track.path)'" $Config
        $record.Candidates = @($match.Candidates | ForEach-Object Path)
        if ($match.Kind -eq 'Unique') {
            Confirm-Track $record $match.Candidates[0] $method
            $Counts.Reconciled++
            if (-not $restoring -and ($record.SubmittedUtc -or $record.Import)) { $State.CopyBehaviorValidated = $true; $Counts.ImportsConfirmed++ }
        } elseif ($match.Kind -in @('Ambiguous','Review')) {
            Set-TrackStage $record $(if ($match.Kind -eq 'Ambiguous') { 'Ambiguous' } else { 'Review' }) $match.Reason
        } elseif ($restoring -and $currentIds.Contains([string]$record.Track.id) -and
            (-not $record.Import -or -not (Test-Path -LiteralPath $record.Import -ErrorAction Stop))) {
            # A completed, positively confirmed import may be restored after its
            # managed file is deleted. An uncertain handoff must never use this path.
            $record.PreviousConfirmation = @{ Destination = $record.Destination; MatchEvidence = $record.MatchEvidence
                Import = $record.Import; SubmittedUtc = $record.SubmittedUtc }
            $record.Destination = ''; $record.MatchEvidence = $null
            $record.Import = ''; $record.SubmittedUtc = ''
            $record.Remove('MissingDestination')
            Set-TrackStage $record 'Eligible' 'Previously confirmed managed file is missing; selected for restoration when the source is available.'
        } elseif ($record.Import -or $record.SubmittedUtc -or $restoring) {
            if ($record.Import -and (Test-Path -LiteralPath $record.Import -PathType Leaf)) {
                Set-TrackStage $record 'Unresolved' 'Submitted file remains in the import folder; no managed copy verified. Use the manual-import prompt in Start or Sync.'
            } else {
                Set-TrackStage $record 'Unresolved' 'Previous handoff may have been consumed; verify later, never automatically resubmit.'
            }
        } elseif ($record.Stage -in @('Ambiguous','Review')) {
            Set-TrackStage $record 'Eligible' 'No managed match remains'
        }
    }
    $State.LastSnapshot = $Snapshot; $State.Reconciled = $true
}

function Invoke-MatchReview([hashtable] $State, [object[]] $Index, [hashtable] $Config, [switch] $OnlyCandidates) {
    foreach ($record in $State.Tracks.Values) {
        if (Test-TrackExcluded $record) { continue }
        if ($record.Stage -notin @('Ambiguous','Review','Unresolved')) { continue }
        if ($OnlyCandidates -and -not $record.Candidates.Count) { continue }
        Write-SyncHeader (Protect-ReportText $record.Track.title $Config) (Protect-ReportText "$($record.Track.artist) / $($record.Track.album)" $Config) 'MUSIC-SYNC / MATCH REVIEW'
        Write-SyncText (Protect-ReportText $record.Reason $Config) Yellow
        Write-SyncSection 'Possible matches'
        for ($i = 0; $i -lt $record.Candidates.Count; $i++) {
            Write-SyncOption ($i + 1) (Protect-ReportText $record.Candidates[$i] $Config)
            $details = @($Index | Where-Object Path -eq $record.Candidates[$i])
            if ($details.Count) { Write-SyncText (Protect-ReportText "Artist: $($details[0].Tags['artist']); album: $($details[0].Tags['album']); duration: $($details[0].Duration)s" $Config) Gray 6 }
        }
        Write-SyncOption 'S' 'Leave unresolved'
        # Explicitly accepting a reviewed candidate still requires a live metadata/duration match.
        $choice = Read-Host 'Candidate number, or S'
        $number = 0
        if ([int]::TryParse($choice, [ref]$number) -and $number -ge 1 -and $number -le $record.Candidates.Count) {
            $candidate = @($Index | Where-Object Path -eq $record.Candidates[$number - 1])
            $match = Get-MatchResult $record.Track $candidate $Config
            if ($match.Kind -notin @('Unique','Review') -or $match.Candidates.Count -ne 1) { Write-Host 'Candidate no longer matches; left unresolved.'; continue }
            Confirm-Track $record $candidate[0] 'ExplicitTerminalReview'
            if ($record.SubmittedUtc -or $record.Import) { $State.CopyBehaviorValidated = $true }
            Save-SyncState $State $Config.Paths.StateFile
        }
    }
}

function Receive-Transcode([hashtable] $Work, [hashtable] $State, [hashtable] $Config, [hashtable] $Counts) {
    [void](Wait-Job $Work.Job)
    $result = @(Receive-Job $Work.Job -ErrorAction SilentlyContinue -Verbose:$script:DiagnosticsEnabled)
    $record = $State.Tracks[$Work.Id]
    if ($Work.Job.State -eq 'Completed' -and $result.Count -eq 1 -and $result[0].Success) {
        $record.OutputHash = $result[0].Hash
        Set-TrackStage $record 'TranscodeComplete'; $Counts.TranscodesCompleted++
    } else {
        # Keep a rejected copy for inspection, but recopy on the next run so a
        # repaired original can recover without manually editing the journal.
        if ($result.Count -eq 1 -and $result[0] -is [hashtable] -and $result[0].ContainsKey('SourceInvalid') -and $result[0].SourceInvalid) {
            $record.CopyHash = ''
        }
        $reason = $(if ($result.Count -and $result[-1].ContainsKey('Reason')) { $result[-1].Reason } else { 'Transcode worker ended without a valid result.' })
        Set-TrackStage $record 'Failed' $reason
        if ($result.Count -and $result[-1].ContainsKey('Skipped') -and $result[-1].Skipped) { $Counts.TranscodesSkipped++ }
        else { $Counts.TranscodesFailed++ }
    }
    Remove-Job $Work.Job -Force
    Save-SyncState $State $Config.Paths.StateFile
}

function Invoke-Processing([object[]] $Records, [hashtable] $State, [hashtable] $Config, [hashtable] $Counts, [switch] $Unattended) {
    $progress = if ($Unattended) {
        New-UnattendedProgress 'Preparing audio' @($Records | Where-Object { -not (Test-TrackExcluded $_) }).Count 'tracks processed'
    }
    $processed = 0
    $jobs = [Collections.Generic.List[object]]::new()
    try {
        foreach ($record in $Records) {
            if (Test-TrackExcluded $record) { continue }
            while ($jobs.Count -ge $Config.Processing.TranscodeWorkers) {
                Receive-Transcode $jobs[0] $State $Config $Counts; $jobs.RemoveAt(0)
                Write-UnattendedProgress $progress (++$processed)
            }
            $Counts.Selected++
            try {
                Assert-DiskSpace @($record) $Config
                $id = [string]$record.Track.id
                if (-not $record.Copy) {
                    $dir = Join-Path $Config.Paths.Workspace ([Guid]::NewGuid().ToString('N'))
                    $record.Copy = Join-Path $dir 'source.flac'; $record.Output = Join-Path $dir 'output.m4a'
                    Save-SyncState $State $Config.Paths.StateFile
                }
                foreach ($artifact in @($record.Copy, $record.Output)) {
                    if (-not (Test-WithinPath $artifact $Config.Paths.Workspace)) { throw 'Journal artifact escapes workspace.' }
                    Assert-NoReparsePoint $artifact
                }
                if (Test-Artifact $record.Output $record.OutputHash) {
                    Write-SyncDiagnostic "[recovery $id] Reusing a SHA-256-verified completed output" $Config
                    # Hash proves it is the previously fully validated output.
                    Set-TrackStage $record 'TranscodeComplete'; $Counts.TranscodesReused++
                    Save-SyncState $State $Config.Paths.StateFile
                    Write-UnattendedProgress $progress (++$processed)
                    continue
                }
                if (-not (Test-Artifact $record.Copy $record.CopyHash)) {
                    Set-TrackStage $record 'CopyInProgress'; Save-SyncState $State $Config.Paths.StateFile
                    $record.CopyHash = Copy-VerifiedSource $record.Source $record.Copy
                    Write-SyncDiagnostic "[copy $id] SHA-256 verified: '$($record.Source)' -> '$($record.Copy)'" $Config
                    Set-TrackStage $record 'CopyComplete'; $Counts.CopiesCompleted++
                    Save-SyncState $State $Config.Paths.StateFile
                } else { $Counts.CopiesReused++; Write-SyncDiagnostic "[recovery $id] Reusing a SHA-256-verified source copy" $Config }
                Set-TrackStage $record 'TranscodeInProgress'; Save-SyncState $State $Config.Paths.StateFile
                Write-Host "Transcoding: $($record.Track.artist) - $($record.Track.title)"
                $job = Start-ThreadJob -ScriptBlock {
                    param($module, $inputFile, $outputFile, $config, $diagnostics)
                    Import-Module $module -Verbose:$false
                    Set-MusicSyncDiagnostics -Enabled $diagnostics -Config $config
                    Convert-Track $inputFile $outputFile $config
                } -ArgumentList $script:ModuleFile, $record.Copy, $record.Output, $Config, $script:DiagnosticsEnabled
                $jobs.Add(@{ Id = $id; Job = $job })
            } catch {
                if ($record.Stage -eq 'CopyInProgress') { $Counts.CopiesFailed++ }
                else { $Counts.TranscodesFailed++ }
                Set-TrackStage $record 'Failed' $_.Exception.Message
                Save-SyncState $State $Config.Paths.StateFile
                Write-UnattendedProgress $progress (++$processed)
            }
        }
        foreach ($job in $jobs) {
            Receive-Transcode $job $State $Config $Counts
            Write-UnattendedProgress $progress (++$processed)
        }
        $jobs.Clear()
    } finally {
        foreach ($job in $jobs) { Stop-Job $job.Job -ErrorAction SilentlyContinue; Remove-Job $job.Job -Force -ErrorAction SilentlyContinue }
    }
}

function Start-AppleMusic([hashtable] $Config) {
    if (Get-Process -Name $Config.AppleMusic.ProcessName -ErrorAction SilentlyContinue) { Write-SyncDiagnostic '[apple] Apple Music is already running' $Config; return }
    Write-SyncDiagnostic '[apple] Starting configured Apple Music application' $Config
    if ([string]::IsNullOrWhiteSpace($Config.AppleMusic.LaunchTarget)) { throw 'Apple Music is not running and LaunchTarget is not configured.' }
    Start-Process -FilePath $Config.AppleMusic.LaunchTarget -WindowStyle Hidden | Out-Null
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Seconds 1
        if (Get-Process -Name $Config.AppleMusic.ProcessName -ErrorAction SilentlyContinue) { return }
    }
    throw 'Apple Music process did not appear after launch.'
}

function Get-NamedImportPath([hashtable] $Record, [hashtable] $Config) {
    $source = Resolve-SourcePath $Record.Track.path $Config
    $relative = [IO.Path]::ChangeExtension([IO.Path]::GetRelativePath($Config.Source.Root, $source), '.m4a')
    $destination = Get-FullPath (Join-Path $Config.AppleMusic.ImportFolder $relative)
    if (-not (Test-WithinPath $destination $Config.AppleMusic.ImportFolder)) { throw 'Import path escapes the import folder.' }
    Assert-NoReparsePoint $destination
    $directory = [IO.Path]::GetDirectoryName($destination)
    $stem = [IO.Path]::GetFileNameWithoutExtension($destination)
    # Preserve readable names without overwriting existing files or directories.
    for ($suffix = 2; Test-Path -LiteralPath $destination; $suffix++) {
        $destination = Join-Path $directory ("$stem ($suffix).m4a")
    }
    $destination
}

function Resolve-ImportRename([hashtable] $Record, [hashtable] $Config) {
    if (-not $Record.ContainsKey('ImportRenameFrom')) { return }
    foreach ($path in @($Record.ImportRenameFrom, $Record.Import)) {
        if (-not $path -or -not (Test-WithinPath $path $Config.AppleMusic.ImportFolder)) { throw 'Journal import rename escapes the import folder.' }
        Assert-NoReparsePoint $path
    }
    $oldExists = Test-Path -LiteralPath $Record.ImportRenameFrom
    $newExists = Test-Path -LiteralPath $Record.Import
    if ($oldExists -and $newExists) { throw 'Both paths of an interrupted import rename exist. Inspect them before continuing; files retained.' }
    if ($oldExists) {
        if (-not (Test-Artifact $Record.ImportRenameFrom $Record.OutputHash)) { throw 'Pending import changed during rename; files retained.' }
        $Record.Import = $Record.ImportRenameFrom
    } elseif ($newExists -and -not (Test-Artifact $Record.Import $Record.OutputHash)) {
        throw 'Renamed import changed; files retained.'
    }
    # If neither exists, Apple may have consumed the file. Normal reconciliation
    # will check managed media; never recreate or resubmit it here.
    $Record.Remove('ImportRenameFrom')
}

function Rename-LegacyImport([hashtable] $Record, [hashtable] $State, [hashtable] $Config) {
    if ([IO.Path]::GetFileName($Record.Import) -notmatch '^MusicSync-[a-f0-9]{32}\.m4a$') { return }
    $destination = Get-NamedImportPath $Record $Config
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    $Record.ImportRenameFrom = $Record.Import
    $Record.Import = $destination
    # Persist both names before the atomic move so interruption is recoverable.
    Save-SyncState $State $Config.Paths.StateFile
    [IO.File]::Move($Record.ImportRenameFrom, $destination)
    $Record.Remove('ImportRenameFrom')
    Save-SyncState $State $Config.Paths.StateFile
}

function Submit-ImportBatch([object[]] $Records, [hashtable] $State, [hashtable] $Config, [hashtable] $Counts, [switch] $Unattended) {
    $progress = if ($Unattended) {
        New-UnattendedProgress 'Submitting to Apple Music' @($Records | Where-Object {
            $_.Stage -eq 'TranscodeComplete' -and -not (Test-TrackExcluded $_)
        }).Count 'tracks submitted'
    }
    $submitted = 0
    # All outputs are complete before this function runs. Each handoff is separately journaled.
    foreach ($record in $Records) {
        if (Test-TrackExcluded $record) { continue }
        if ($record.Stage -ne 'TranscodeComplete') { continue }
        if (-not (Test-Artifact $record.Output $record.OutputHash)) { Set-TrackStage $record 'Failed' 'Output changed before submission'; continue }
        $destination = Get-NamedImportPath $record $Config
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
        # Prepare on the destination volume OUTSIDE Apple's watched and managed trees.
        $stageDir = Join-Path ([IO.Path]::GetDirectoryName($Config.AppleMusic.MediaFolder)) '.Music-Sync-staging'
        if (Test-WithinPath $stageDir $Config.AppleMusic.MediaFolder) { throw 'Cannot stage inside managed media.' }
        Assert-NoReparsePoint $stageDir
        [void][IO.Directory]::CreateDirectory($stageDir)
        $stage = Join-Path $stageDir ([Guid]::NewGuid().ToString('N') + '.m4a')
        $handoffAttempted = $false
        try {
            [IO.File]::Copy($record.Output, $stage, $false)
            if (-not (Test-Artifact $stage $record.OutputHash)) { throw 'Submission staging SHA-256 mismatch.' }
            $record.Import = $destination
            Set-TrackStage $record 'SubmissionInProgress'
            Save-SyncState $State $Config.Paths.StateFile
            # Never overwrite an existing import file. A crash from this point is uncertain.
            $handoffAttempted = $true
            [IO.File]::Move($stage, $destination)
            Write-SyncDiagnostic "[import $($record.Track.id)] Handed off complete file: $destination" $Config
            $record.SubmittedUtc = [DateTime]::UtcNow.ToString('o')
            Set-TrackStage $record 'Submitted'; $Counts.Submitted++
            Save-SyncState $State $Config.Paths.StateFile
            Write-UnattendedProgress $progress (++$submitted)
        } catch {
            if (-not $handoffAttempted) {
                $record.Import = ''; $record.SubmittedUtc = ''
                Set-TrackStage $record 'Failed' $_.Exception.Message
            } elseif ($record.Import) { Set-TrackStage $record 'Unresolved' 'Submission interrupted or failed; do not automatically resubmit.' }
            else { Set-TrackStage $record 'Failed' $_.Exception.Message }
            Save-SyncState $State $Config.Paths.StateFile
        } finally {
            if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Force }
        }
    }
    Write-UnattendedProgress $progress $submitted -Finished
}

function Wait-ImportBatch([int] $Seconds, [switch] $Unattended) {
    Write-Host "Waiting once for batch import ($Seconds seconds)..."
    $readKeys = -not $Unattended -and -not [Console]::IsInputRedirected
    if ($readKeys) { Write-Host 'Press Enter to skip the remaining wait and verify imports now.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        if ($readKeys) {
            try {
                if ([Console]::KeyAvailable -and [Console]::ReadKey($true).Key -eq [ConsoleKey]::Enter) {
                    Write-Host 'Wait skipped. Verifying imports now...'
                    return
                }
            } catch [InvalidOperationException] {
                # Hosts without a console still complete the configured timeout.
                $readKeys = $false
            }
        }
        Start-Sleep -Milliseconds 100
    }
}

function Request-MissingSubmissionRetry([object[]] $Records) {
    Write-Host "`n$($Records.Count) previous submissions have no managed match and their import files are gone." -ForegroundColor Yellow
    foreach ($record in $Records) { Write-Host "  $($record.Track.artist) - $($record.Track.title)" }
    Write-Host 'If you deleted these songs from Apple Music, you can restore the retained validated outputs.'
    $prompt = 'Type RESTORE to retry these deleted submissions, or press Enter to keep them unresolved'
    if ([Console]::IsInputRedirected) { Write-Host ($prompt + ': ') -NoNewline; $answer = [Console]::ReadLine() }
    else { $answer = Read-Host $prompt }
    $null -ne $answer -and $answer.Trim() -ceq 'RESTORE'
}

function Restore-MissingSubmissions([hashtable] $State, [hashtable] $Snapshot, [hashtable] $Config) {
    $ids = @($Snapshot.Entries | ForEach-Object { [string]$_.id })
    $missing = @($State.Tracks.Values | Where-Object {
        $_.Stage -eq 'Unresolved' -and -not $_.Candidates.Count -and $_.Import -and
        ([string]$_.Track.id -in $ids) -and -not (Test-Path -LiteralPath $_.Import) -and $_.Output -and
        (Test-WithinPath $_.Output $Config.Paths.Workspace) -and (Test-Artifact $_.Output $_.OutputHash)
    })
    if ($missing.Count -and (Request-MissingSubmissionRetry $missing)) {
        foreach ($record in $missing) {
            $record.PreviousSubmission = @{ Import=$record.Import; SubmittedUtc=$record.SubmittedUtc }
            $record.Import = ''; $record.SubmittedUtc = ''
            Set-TrackStage $record 'Eligible' 'User confirmed deletion and requested restoration of the retained output.'
        }
        Save-SyncState $State $Config.Paths.StateFile
    }
}

function Initialize-ManualImport([hashtable] $Record, [hashtable] $Config) {
    $root = Join-Path $Config.Paths.Workspace 'manual-import'
    $source = Resolve-SourcePath $Record.Track.path $Config
    $relative = [IO.Path]::ChangeExtension([IO.Path]::GetRelativePath($Config.Source.Root, $source), '.m4a')
    $path = Get-FullPath (Join-Path $root $relative)
    if (-not (Test-WithinPath $path $root)) { throw 'Manual import path escapes workspace.' }
    Assert-NoReparsePoint $path
    if (Test-Path -LiteralPath $path) {
        if (-not (Test-Artifact $path $Record.OutputHash)) { throw 'Manual import file differs from the validated submission; retained for inspection.' }
    } else {
        $inputFile = $(if (Test-Artifact $Record.Output $Record.OutputHash) { $Record.Output } else { $Record.Import })
        if (-not (Test-Artifact $inputFile $Record.OutputHash)) { throw 'No intact manual-import source remains.' }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::Copy($inputFile, $path, $false)
    }
    $Record.ManualImport = $path
}

function Request-ManualImportCompletion([object[]] $Records, [hashtable] $Config) {
    Write-SyncHeader 'Finish importing in Apple Music' "$($Records.Count) submitted file(s) still need a managed copy." 'MUSIC-SYNC / ACTION NEEDED'
    Write-SyncText '1. In Settings > Files, enable Copy files to Media folder when adding to library.'
    Write-SyncText '2. Open this folder in File Explorer:'
    Write-SyncText (Protect-ReportText (Join-Path $Config.Paths.Workspace 'manual-import') $Config) Cyan 5
    Write-SyncText '3. Drag only the files listed below into Apple Music. Wait for them to appear in the library.'
    Write-SyncSection 'Files to import'
    foreach ($record in $Records) {
        Write-SyncText (Protect-ReportText ("{0} - {1}" -f $record.Track.artist, $record.Track.title) $Config) White
        Write-SyncText (Protect-ReportText $record.ManualImport $Config) Gray 5
    }
    Write-SyncSection 'Return here when ready'
    Write-SyncText 'Music-Sync will verify the managed copies before recording success or cleaning up.'
    $prompt = 'Type DONE when the import finishes to check again, or press Enter to leave it pending'
    if ([Console]::IsInputRedirected) {
        Write-Host ($prompt + ': ') -NoNewline
        $answer = [Console]::ReadLine()
    } else { $answer = Read-Host $prompt }
    $null -ne $answer -and $answer.Trim() -ieq 'DONE'
}

function Invoke-ManualImportRecovery([hashtable] $State, [hashtable] $Snapshot, [hashtable] $Config, [hashtable] $Counts, [hashtable] $Baseline, $Tracker) {
    while ($true) {
        $pending = @(foreach ($record in $State.Tracks.Values) {
            # Only offer intact, journaled submissions without competing matches.
            # Missing/changed files and review candidates need separate investigation.
            if ($record.Stage -ne 'Unresolved' -or $record.Candidates.Count -or -not $record.Import) { continue }
            if (-not (Test-WithinPath $record.Import $Config.AppleMusic.ImportFolder)) { continue }
            Assert-NoReparsePoint $record.Import
            if (Test-Artifact $record.Import $record.OutputHash) { $record }
        })
        if (-not $pending.Count) { return }
        foreach ($record in $pending) { Initialize-ManualImport $record $Config }
        Save-SyncState $State $Config.Paths.StateFile
        if (-not (Request-ManualImportCompletion $pending $Config)) {
            $Counts.Warnings += 'Manual import left pending; submitted files and recovery artifacts retained. Run Start or Sync to continue.'
            return
        }
        Write-Host 'Checking managed media after your import...'
        $after = Get-ImportVerificationIndex $Config $Baseline $Tracker
        if (-not $after.Complete) {
            $Counts.Warnings += $after.Warnings
            throw 'Manual-import media scan is incomplete; artifacts retained.'
        }
        Update-Reconciliation $State $Snapshot $after.Items $Counts $Config
        Save-SyncState $State $Config.Paths.StateFile
        foreach ($record in $State.Tracks.Values) { Remove-OwnedArtifacts $record $State $Config $Counts }
        # Acknowledgment alone is not proof. Offer another check for remaining
        # files, without resubmitting or repeating the automatic-import timeout.
    }
}

function Remove-EmptyWorkDirectories([hashtable] $Config) {
    if (-not (Test-Path -LiteralPath $Config.Paths.Workspace)) { return 'No workspace created' }
    Assert-NoReparsePoint $Config.Paths.Workspace
    foreach ($dir in Get-ChildItem -LiteralPath $Config.Paths.Workspace -Directory) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if (-not @(Get-ChildItem -LiteralPath $dir.FullName -Force).Count) { Remove-Item -LiteralPath $dir.FullName }
    }
    if (-not @(Get-ChildItem -LiteralPath $Config.Paths.Workspace -Force).Count) {
        Remove-Item -LiteralPath $Config.Paths.Workspace; return 'Workspace removed'
    }
    'Workspace retained for recovery'
}

function Protect-ReportText([string] $Text, [hashtable] $Config) {
    foreach ($secret in @($Config.Navidrome.Password, $Config.Navidrome.Username)) {
        if ($secret) {
            $jsonString = ConvertTo-Json -InputObject ([string]$secret) -Compress
            $variants = @([string]$secret, [Uri]::EscapeDataString([string]$secret), $jsonString.Substring(1, $jsonString.Length - 2))
            foreach ($variant in $variants | Select-Object -Unique | Sort-Object Length -Descending) {
                if ($variant) { $Text = $Text.Replace($variant, '[REDACTED]') }
            }
        }
    }
    $Text
}

function Protect-ReportData($Data, [hashtable] $Config) {
    if ($Data -is [string]) { return Protect-ReportText $Data $Config }
    if ($Data -is [Collections.IDictionary]) {
        $clean = [ordered]@{}
        foreach ($key in $Data.Keys) { $clean[$key] = Protect-ReportData $Data[$key] $Config }
        return $clean
    }
    if ($Data -is [Collections.IEnumerable]) {
        $items = @(foreach ($item in $Data) { Protect-ReportData $item $Config })
        return ,$items
    }
    $Data
}

function Get-RunResult([string] $Command, [hashtable] $State, [string] $Fatal = '', [switch] $Unattended) {
    $ids = @()
    if ($State.LastSnapshot) { $ids = @($State.LastSnapshot.Entries | ForEach-Object { [string]$_.id } | Select-Object -Unique) }
    $allTracks = @(foreach ($id in $ids) { if ($State.Tracks.ContainsKey($id)) { $State.Tracks[$id] } })
    $excluded = @($allTracks | Where-Object { Test-TrackExcluded $_ }).Count
    $tracks = @($allTracks | Where-Object { -not (Test-TrackExcluded $_) })
    $success = @($tracks | Where-Object Stage -eq 'Confirmed').Count
    $failed = @($tracks | Where-Object Stage -eq 'Failed').Count
    $review = @($tracks | Where-Object { $_.Stage -in @('Review','Ambiguous') }).Count
    $pending = $ids.Count - $success - $failed - $review - $excluded
    $historicalHandoffs = $Unattended -and @($State.Tracks.Values | Where-Object {
        $_.Stage -ne 'Confirmed' -and ($_.Import -or $_.SubmittedUtc) -and -not (Test-TrackExcluded $_)
    }).Count -gt 0
    $status = if ($Fatal -or $failed) { 'Failed' }
        elseif ($review -or $historicalHandoffs -or ($pending -and $Command -ne 'DryRun')) { 'Needs attention' }
        elseif ($Command -eq 'DryRun') { 'Preview ready' }
        else { 'Success' }
    [ordered]@{ Status = $status; Total = $ids.Count; Success = $success; Failed = $failed; NeedsReview = $review; Pending = $pending; Excluded = $excluded }
}

function Write-RunStatusBanner([string] $Status, $Result = $null) {
    $title = switch ($Status) {
        'Success' { 'Your library is ready' }
        'Failed' { 'Some work needs your attention' }
        'Needs attention' { 'A few tracks still need you' }
        'Preview ready' { 'Your preview is ready' }
        default { $Status }
    }
    $color = switch ($Status) {
        'Success' { 'Green' }
        'Failed' { 'Red' }
        'Needs attention' { 'Yellow' }
        default { 'Cyan' }
    }
    Write-SyncHeader $title '' 'MUSIC-SYNC / RESULT'
    $banner = switch ($Status) {
        'Needs attention' { if ($Result -and $Result.NeedsReview -gt 0) { 'REVIEW' } else { 'PENDING' } }
        'Preview ready' { 'PREVIEW' }
        default { $Status.ToUpperInvariant() }
    }
    Write-SyncLogo $banner $color
    Write-SyncText ('Status: ' + $Status) $color
    if ($Result) {
        Write-SyncSection 'Playlist results'
        if ((Get-SyncConsoleWidth) -ge 54) {
            Write-SyncText ('{0,-13}{1,6}    {2,-13}{3,6}' -f 'Success', $Result.Success, 'Failed', $Result.Failed)
            Write-SyncText ('{0,-13}{1,6}    {2,-13}{3,6}' -f 'Needs review', $Result.NeedsReview, 'Pending', $Result.Pending)
        } else {
            Write-SyncText ("Success: $($Result.Success)")
            Write-SyncText ("Failed: $($Result.Failed)")
            Write-SyncText ("Needs review: $($Result.NeedsReview)")
            Write-SyncText ("Pending: $($Result.Pending)")
        }
        Write-SyncText ('{0,-13}{1,6}' -f 'Excluded', [int]$Result['Excluded'])
        Write-Host ''
        Write-SyncText 'Success = verified in Apple Music. Pending = not yet confirmed.'
    }
}
function Write-RunReport([string] $Command, [hashtable] $State, [hashtable] $Config, [hashtable] $Counts, [string] $Fatal = '', [switch] $Quiet, [switch] $Unattended) {
    [void][IO.Directory]::CreateDirectory($Config.Paths.Reports)
    $pending = @($State.Tracks.Values | Where-Object { $_.Stage -ne 'Confirmed' -and -not (Test-TrackExcluded $_) })
    $unresolvedFiles = @($State.Tracks.Values | Where-Object { $_.Import -and (Test-Path -LiteralPath $_.Import) })
    $report = [ordered]@{
        Command = $Command; Utc = [DateTime]::UtcNow.ToString('o'); Playlist = $Config.PlaylistName
        SnapshotSize = $(if ($State.LastSnapshot) { @($State.LastSnapshot.Entries).Count } else { 0 })
        Counts = $Counts; Fatal = $Fatal; Result = Get-RunResult $Command $State $Fatal -Unattended:$Unattended
        ExcludedTracks = @($State.Tracks.Values | Where-Object { Test-TrackExcluded $_ } | ForEach-Object { @{ Id = $_.Track.id; Artist = $_.Track.artist; Title = $_.Track.title; Reason = $_.Reason } })
        SourceMapping = @{ Root = $Config.Source.Root; ApiPathPrefix = $Config.Source.ApiPathPrefix }
        Ambiguous = @($State.Tracks.Values | Where-Object Stage -eq 'Ambiguous').Count
        RetryOrReview = $pending.Count; ImportFilesRetained = $unresolvedFiles.Count
        Capacity = 'iPod capacity not checked. Verify capacity and selection in Apple Devices.'
        NextAction = $(if ($Fatal) { 'Resolve the error above, then run Start again.' }
            elseif ($Command -eq 'DryRun') { 'Review this preview, then choose Start when you are ready to import.' }
            elseif ($pending.Count -gt 0) { 'Resolve the reported issues, then choose Start to resume pending work.' }
            elseif ($Command -in @('Sync','Start')) { 'Preparation complete. Check capacity and music selection, then press Sync manually in Apple Devices.' }
            else { 'Matching is complete. Choose Start to prepare any remaining music.' })
        Tracks = @($pending | ForEach-Object { @{ Id = $_.Track.id; Artist = $_.Track.artist; Title = $_.Track.title; Stage = $_.Stage; Reason = $_.Reason; ApiPath = $_.Track.path; SourcePath = $_.Source; Import = $_.Import; Candidates = $_.Candidates } })
    }
    $name = 'MusicSync-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    $json = Protect-ReportData $report $Config | ConvertTo-Json -Depth 40
    Set-Content -LiteralPath (Join-Path $Config.Paths.Reports ($name + '.json')) -Value $json -Encoding utf8
    $text = [Collections.Generic.List[string]]::new()
    $text.Add("Music-Sync $Command — $($report.Playlist)")
    $text.Add("Status: $($report.Result.Status)")
    $text.Add("Playlist: $($report.Result.Total) unique tracks | Success: $($report.Result.Success) | Failed: $($report.Result.Failed) | Needs review: $($report.Result.NeedsReview) | Pending: $($report.Result.Pending) | Excluded: $($report.Result.Excluded)")
    $text.Add('Success means a verified copy exists in Apple Music. Pending tracks are not yet confirmed.')
    $text.Add("Snapshot: $($report.SnapshotSize) tracks; unresolved/retry/review: $($report.RetryOrReview)")
    foreach ($key in $Counts.Keys | Sort-Object) { $text.Add("${key}: $($Counts[$key] -join '; ')") }
    $text.Add("Import files retained: $($report.ImportFilesRetained); ambiguous: $($report.Ambiguous)")
    $text.Add("Source mapping: root='$($Config.Source.Root)'; API prefix='$($Config.Source.ApiPathPrefix)'")
    if ($Fatal) { $text.Add("STOPPED: $Fatal") }
    foreach ($track in $report.Tracks) {
        $text.Add("[$($track.Stage)] $($track.Artist) - $($track.Title): $($track.Reason)")
        $text.Add("  API path: $($track.ApiPath)")
        if ($track.SourcePath) { $text.Add("  Windows path: $($track.SourcePath)") }
    }
    foreach ($track in $report.ExcludedTracks) { $text.Add("[Excluded] $($track.Artist) - $($track.Title): $($track.Reason)") }
    $text.Add($report.Capacity); $text.Add($report.NextAction)
    $output = Protect-ReportText ($text -join [Environment]::NewLine) $Config
    Set-Content -LiteralPath (Join-Path $Config.Paths.Reports ($name + '.txt')) -Value $output -Encoding utf8
    if (-not $Quiet) {
        Write-RunStatusBanner $report.Result.Status $report.Result
        if ($script:DiagnosticsEnabled) { Write-Host $output }
        else {
            $console = [Collections.Generic.List[string]]::new()
            Write-SyncSection 'This run'
            $console.Add("Music-Sync $Command — $($report.Playlist) · $($report.Result.Total) unique tracks")
            $console.Add("This run: $([int]$Counts['Selected']) selected; $([int]$Counts['Submitted']) submitted; $([int]$Counts['ImportsConfirmed']) imports confirmed.")
            $console.Add("Cleanup: $($Counts.Cleanup)")
            foreach ($warning in $Counts.Warnings) { $console.Add("Warning: $warning") }
            if ($Fatal) { $console.Add("Stopped: $Fatal") }
            foreach ($line in $console) { Write-SyncText (Protect-ReportText $line $Config) }
            $console.Clear()
            if ($report.Tracks.Count) { Write-SyncSection 'Needs attention' }
            foreach ($group in @($report.Tracks | Where-Object Reason | Group-Object Reason | Sort-Object Count -Descending | Select-Object -First 5)) {
                $console.Add("$($group.Count) track(s): $($group.Name)")
            }
            foreach ($track in @($report.Tracks | Select-Object -First 5)) {
                $console.Add("[$($track.Stage)] $($track.Artist) - $($track.Title): $($track.Reason)")
            }
            if ($report.Tracks.Count -gt 5) { $console.Add("... $($report.Tracks.Count - 5) more track details are in the saved report. Use -Verbose or menu V for diagnostics.") }
            if (@($report.Tracks | Where-Object Reason -eq 'API path does not match configured prefix.').Count) {
                $example = $report.Tracks | Where-Object Reason -eq 'API path does not match configured prefix.' | Select-Object -First 1
                $console.Add("Example Navidrome path: $($example.ApiPath)")
                $console.Add('Check Source.ApiPathPrefix in Edit config against that actual path. No mapping was changed automatically.')
                if ($example.ApiPath -and -not $example.ApiPath.StartsWith('/') -and -not $example.ApiPath.Contains(':')) {
                    $console.Add('That example path is relative. If Source.Root is its library root, use "ApiPathPrefix": "".')
                }
            }
            if (@($report.Tracks | Where-Object { $_.Reason -in @('Source file is unavailable.','API path must map to a relative path below Source.Root.') }).Count) {
                $console.Add('If API paths differ from File Explorer, enable Report real path for the Music-Sync player in Navidrome, then map its real server path prefix to Source.Root.')
            }
            foreach ($line in $console) { Write-SyncText (Protect-ReportText $line $Config) }
        }
        Write-SyncSection 'Next step'
        Write-SyncText $report.NextAction Cyan
        Write-SyncText $report.Capacity
        Write-SyncSection 'Saved report'
    }
    Write-SyncText (Protect-ReportText "Report: $(Join-Path $Config.Paths.Reports ($name + '.txt'))" $Config)
    # Only our named report files expire. Never touch journal or recovery files.
    Get-ChildItem -LiteralPath $Config.Paths.Reports -File | Where-Object {
        $_.Name -match '^MusicSync-\d{8}T\d{9}-[a-f0-9]{8}\.(txt|json)$' -and
        $_.LastWriteTimeUtc -lt [DateTime]::UtcNow.AddDays(-$Config.Processing.ReportRetentionDays)
    } | Remove-Item -Force
}

function Assert-DuplicateScanConfiguration([hashtable] $Config) {
    # This tool must remain usable with an offline source/server and no sync state.
    foreach ($value in @($Config.AppleMusic.MediaFolder, $Config.AppleMusic.ImportFolder, $Config.Paths.Reports, $Config.Tools.FFprobe)) {
        if ([string]::IsNullOrWhiteSpace($value) -or $value -match '<[^>]+>') {
            throw 'Duplicate check requires AppleMusic.MediaFolder, AppleMusic.ImportFolder, Paths.Reports and Tools.FFprobe. Set them in Edit config.'
        }
    }
    foreach ($key in @('IgnoreCase','CollapseWhitespace')) {
        if ($Config.Matching[$key] -isnot [bool]) { throw "Matching.$key must be a JSON boolean." }
    }
    if ($Config.Matching.UnicodeNormalization -notin @('FormC','FormD','FormKC','FormKD')) { throw 'Invalid Unicode normalization form.' }
    $tolerance = $Config.Matching.DurationToleranceSeconds
    if ($null -eq $tolerance -or $tolerance -is [string] -or $tolerance -is [bool] -or
        [double]::IsNaN([double]$tolerance) -or $tolerance -lt 0 -or $tolerance -gt 10) {
        throw 'Duration tolerance must be between 0 and 10 seconds.'
    }
    foreach ($key in @('MediaFolder','ImportFolder')) {
        $Config.AppleMusic[$key] = Get-FullPath $Config.AppleMusic[$key]
        Assert-NoReparsePoint $Config.AppleMusic[$key]
    }
    if (-not (Test-Path -LiteralPath $Config.AppleMusic.MediaFolder -PathType Container)) { throw 'Apple Music managed-media folder is unavailable.' }
    if (-not (Test-WithinPath $Config.AppleMusic.ImportFolder $Config.AppleMusic.MediaFolder)) { throw 'Import folder must be a distinct subdirectory of the managed-media root.' }
    $Config.Paths.Reports = Get-FullPath $Config.Paths.Reports
    Assert-NoReparsePoint $Config.Paths.Reports
    $protectedTrees = @($Config.AppleMusic.MediaFolder)
    foreach ($path in @($Config.Source.Root, $Config.Paths.Workspace)) {
        if (-not [string]::IsNullOrWhiteSpace($path)) { $protectedTrees += Get-FullPath $path }
    }
    if (-not [string]::IsNullOrWhiteSpace($Config.Paths.StateFile)) { $protectedTrees += [IO.Path]::GetDirectoryName((Get-FullPath $Config.Paths.StateFile)) }
    foreach ($tree in $protectedTrees) {
        if ($Config.Paths.Reports -ieq $tree -or (Test-WithinPath $Config.Paths.Reports $tree) -or (Test-WithinPath $tree $Config.Paths.Reports)) {
            throw 'Reports must be in a separate non-overlapping tree from media, source, workspace and state.'
        }
    }
    try { $Config.Tools.FFprobe = (Get-Command $Config.Tools.FFprobe -CommandType Application -ErrorAction Stop).Source }
    catch { throw 'FFprobe executable is unavailable; configure its full path.' }
    if ((Invoke-Tool $Config.Tools.FFprobe @('-version')).ExitCode -ne 0) { throw 'FFprobe version check failed.' }
}

function Get-DuplicateGroups([object[]] $Items, [hashtable] $Config) {
    $buckets = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $skipped = [Collections.Generic.List[object]]::new()
    foreach ($item in $Items) {
        $missing = @('artist','album','title' | Where-Object { -not $item.Tags.ContainsKey($_) -or [string]::IsNullOrWhiteSpace($item.Tags[$_]) })
        if ($missing.Count -or $item.Duration -le 0 -or [double]::IsNaN($item.Duration) -or [double]::IsInfinity($item.Duration)) {
            $skipped.Add(@{ Path = $item.Path; Reason = 'Missing identifying artist/album/title metadata or valid duration' })
            continue
        }
        # JSON array encoding prevents separator collisions in user-supplied tags.
        $key = ConvertTo-Json -InputObject @((Get-NormalizedArtist $item.Tags.artist $Config),
            (Get-NormalizedTag $item.Tags.album $Config), (Get-NormalizedTag $item.Tags.title $Config)) -Compress
        if (-not $buckets.ContainsKey($key)) { $buckets[$key] = [Collections.Generic.List[object]]::new() }
        $track = @{ artist = $item.Tags.artist; album = $item.Tags.album; title = $item.Tags.title; path = $item.Path
            track = $(if ($item.Tags.ContainsKey('track')) { $item.Tags.track } else { '' })
            discNumber = $(if ($item.Tags.ContainsKey('disc')) { $item.Tags.disc } else { '' }) }
        $buckets[$key].Add(@{ Media = $item; Track = $track; Neighbors = [Collections.Generic.List[int]]::new(); Pairs = [Collections.Generic.List[object]]::new() })
    }
    $groups = [Collections.Generic.List[object]]::new()
    foreach ($key in $buckets.Keys | Sort-Object) {
        $nodes = @($buckets[$key] | Sort-Object @{Expression = { [double]$_.Media.Duration }}, @{Expression = { $_.Media.Path }})
        for ($i = 0; $i -lt $nodes.Count; $i++) {
            for ($j = $i + 1; $j -lt $nodes.Count; $j++) {
                $difference = [double]$nodes[$j].Media.Duration - [double]$nodes[$i].Media.Duration
                if ($difference -gt $Config.Matching.DurationToleranceSeconds) { break }
                if (-not (Test-MatchNumberEvidence $nodes[$i].Track $nodes[$j].Media)) { continue }
                $nodes[$i].Neighbors.Add($j); $nodes[$j].Neighbors.Add($i)
                $nodes[$i].Pairs.Add(@{ LeftPath = $nodes[$i].Media.Path; RightPath = $nodes[$j].Media.Path; DurationDifferenceSeconds = $difference })
            }
        }
        # Connected groups preserve every candidate pair, including duration chains
        # and missing-number bridges. Only the listed pairs are claimed to match.
        $visited = [Collections.Generic.HashSet[int]]::new()
        for ($i = 0; $i -lt $nodes.Count; $i++) {
            if (-not $nodes[$i].Neighbors.Count -or -not $visited.Add($i)) { continue }
            $queue = [Collections.Generic.Queue[int]]::new(); $queue.Enqueue($i)
            $files = [Collections.Generic.List[object]]::new(); $pairs = [Collections.Generic.List[object]]::new()
            while ($queue.Count) {
                $node = $nodes[$queue.Dequeue()]
                $files.Add(@{ Path = $node.Media.Path; Duration = $node.Media.Duration; Tags = $node.Media.Tags })
                foreach ($pair in $node.Pairs) { $pairs.Add($pair) }
                foreach ($neighbor in $node.Neighbors) { if ($visited.Add($neighbor)) { $queue.Enqueue($neighbor) } }
            }
            $groups.Add(@{ Artist = $nodes[$i].Media.Tags.artist; Album = $nodes[$i].Media.Tags.album; Title = $nodes[$i].Media.Tags.title
                Files = @($files | Sort-Object Path); MatchingPairs = $pairs.ToArray() })
        }
    }
    @{ Groups = $groups.ToArray(); Skipped = $skipped.ToArray() }
}

function Invoke-DuplicateCheck([hashtable] $Config) {
    Assert-DuplicateScanConfiguration $Config
    Write-SyncHeader 'Check for duplicates' 'Scan local Apple Music files. This check only writes reports.'
    Write-SyncText 'Checking managed media; automatic import folder excluded...'
    $warnings = @(); $fatal = ''; $index = @{ Items = @(); Complete = $false }; $result = @{ Groups = @(); Skipped = @() }
    try {
        $index = Get-ManagedIndex $Config
        $warnings = @($index.Warnings)
        $result = Get-DuplicateGroups $index.Items $Config
    } catch {
        $fatal = Protect-ReportText $_.Exception.Message $Config
        $warnings += "Scan stopped: $fatal"
    }
    $report = [ordered]@{
        Command = 'CheckDuplicates'; Utc = [DateTime]::UtcNow.ToString('o'); MediaRoot = $Config.AppleMusic.MediaFolder
        ExcludedImportRoot = $Config.AppleMusic.ImportFolder
        Complete = $index.Complete -and -not $fatal -and $result.Skipped.Count -eq 0
        FilesScanned = $index.Items.Count; GroupCount = $result.Groups.Count
        FilesInGroups = @($result.Groups | ForEach-Object { $_.Files }).Count
        MatchingPairCount = @($result.Groups | ForEach-Object { $_.MatchingPairs }).Count
        DurationToleranceSeconds = $Config.Matching.DurationToleranceSeconds
        Scope = 'Local audio files inside managed media only; cloud-only songs and files elsewhere are not scanned.'
        Method = 'Potential duplicates share normalized artist, album and title, duration within tolerance, and no conflicting available track/disc numbers. Groups connect candidate pairs; not every pair in a group necessarily matches. Review manually in Apple Music.'
        Warnings = $warnings; Skipped = $result.Skipped; Groups = $result.Groups
    }
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('Music-Sync — Apple Music duplicate check (report only)')
    $lines.Add("Files scanned: $($report.FilesScanned); potential duplicate groups: $($report.GroupCount); files in groups: $($report.FilesInGroups); matching pairs: $($report.MatchingPairCount)")
    if (-not $report.Complete) { $lines.Add('INCOMPLETE: scan warnings or missing metadata prevent a full duplicate check.') }
    elseif (-not $report.GroupCount) { $lines.Add('No potential duplicates found among the scanned local files.') }
    $lines.Add("Media folder: $($report.MediaRoot)"); $lines.Add("Excluded import folder: $($report.ExcludedImportRoot)")
    $lines.Add($report.Scope); $lines.Add($report.Method)
    $lines.Add("Duration tolerance: $($report.DurationToleranceSeconds) seconds. No music files or sync state were changed.")
    foreach ($warning in $warnings) { $lines.Add("WARNING: $warning") }
    foreach ($item in $result.Skipped) { $lines.Add("SKIPPED: $($item.Path): $($item.Reason)") }
    $number = 0
    foreach ($group in $result.Groups) {
        $number++
        $lines.Add("`n[$number] $($group.Artist) — $($group.Album) — $($group.Title)")
        foreach ($file in $group.Files) {
            $lines.Add("  $($file.Duration)s | $($file.Path)")
            $lines.Add("    Artist: $($file.Tags.artist); album: $($file.Tags.album); title: $($file.Tags.title)")
        }
        foreach ($pair in $group.MatchingPairs) { $lines.Add("  Potential pair: $($pair.LeftPath) <-> $($pair.RightPath) (duration difference: $($pair.DurationDifferenceSeconds)s)") }
    }
    [void][IO.Directory]::CreateDirectory($Config.Paths.Reports)
    $name = 'MusicSync-Duplicates-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    $textPath = Join-Path $Config.Paths.Reports ($name + '.txt')
    $jsonPath = Join-Path $Config.Paths.Reports ($name + '.json')
    Set-Content -LiteralPath $jsonPath -Value (Protect-ReportData $report $Config | ConvertTo-Json -Depth 40) -Encoding utf8
    Set-Content -LiteralPath $textPath -Value (Protect-ReportText ($lines -join [Environment]::NewLine) $Config) -Encoding utf8
    $heading = if (-not $report.Complete) { 'Duplicate check incomplete' } elseif ($report.GroupCount) { 'Potential duplicates found' } else { 'No potential duplicates found' }
    Write-SyncHeader $heading '' 'MUSIC-SYNC / RESULT'
    if (-not $report.Complete) { Write-SyncText 'INCOMPLETE: scan warnings or missing metadata prevent a full duplicate check.' Yellow }
    Write-SyncText "Files scanned: $($report.FilesScanned); potential duplicate groups: $($report.GroupCount)"
    Write-SyncText "Files in groups: $($report.FilesInGroups); matching pairs: $($report.MatchingPairCount)"
    Write-SyncText 'No music files or sync state were changed.'
    if ($result.Groups.Count) { Write-SyncSection 'Review in Apple Music' }
    foreach ($group in @($result.Groups | Select-Object -First 5)) {
        Write-SyncText (Protect-ReportText ("Potential duplicate: $($group.Artist) — $($group.Album) — $($group.Title) ($($group.Files.Count) files)") $Config)
    }
    if ($result.Groups.Count -gt 5) { Write-SyncText "$($result.Groups.Count - 5) more groups in the saved report." }
    if ($warnings.Count) {
        Write-SyncSection 'Scan warnings'
        foreach ($warning in $warnings | Select-Object -First 5) { Write-SyncText (Protect-ReportText $warning $Config) Yellow }
    }
    Write-SyncSection 'Next step'
    Write-SyncText $(if (-not $report.Complete) { 'Check the report for unreadable files or missing metadata, then scan again.' } elseif ($report.GroupCount) { 'Compare the listed files in Apple Music before deciding which copies to keep.' } else { 'Your scanned files look clear. Choose Start to prepare your playlist.' }) Cyan
    Write-SyncText $report.Scope
    Write-SyncSection 'Saved reports'
    Write-SyncText (Protect-ReportText "Text report: $textPath" $Config)
    Write-SyncText (Protect-ReportText "JSON report: $jsonPath" $Config)
    if ($fatal) { throw [InvalidOperationException]::new($fatal) }
}

function Request-FirstImportApproval {
    Write-SyncHeader 'Ready for your first import' 'Review the saved preview before continuing.' 'MUSIC-SYNC / CONFIRM IMPORT'
    Write-SyncText 'This next step submits real music to Apple Music.' Yellow
    $prompt = 'Type IMPORT to approve the first live import, or Enter to stop'
    if ([Console]::IsInputRedirected) {
        Write-Host ($prompt + ': ') -NoNewline
        $answer = [Console]::ReadLine()
    } else { $answer = Read-Host $prompt }
    $answer -ceq 'IMPORT'
}

function Write-UnattendedStage([string] $Stage, [int] $Current, [int] $Total, [string] $Unit) {
    $event = @{ stage = $Stage }
    if ($Unit) {
        $event.current = $Current; $event.total = $Total; $event.unit = $Unit
    }
    [Console]::WriteLine('MUSIC_SYNC_EVENT ' + ($event | ConvertTo-Json -Compress))
}

function New-UnattendedProgress([string] $Stage, [int] $Total, [string] $Unit) {
    $progress = @{ Stage = $Stage; Total = $Total; Unit = $Unit; Last = -1; Timer = [Diagnostics.Stopwatch]::new() }
    Write-UnattendedProgress $progress 0
    $progress
}

function Write-UnattendedProgress([hashtable] $Progress, [int] $Current, [switch] $Finished) {
    if (-not $Progress -or $Current -eq $Progress.Last) { return }
    if (-not $Finished -and $Current -gt 1 -and $Current -lt $Progress.Total -and $Progress.Timer.ElapsedMilliseconds -lt 250) { return }
    Write-UnattendedStage $Progress.Stage $Current $Progress.Total $Progress.Unit
    $Progress.Last = $Current
    $Progress.Timer.Restart()
}

function Get-UnattendedResult([hashtable] $State) {
    $result = Get-RunResult 'Sync' $State -Unattended
    if ($result.Status -eq 'Failed') {
        return @{ result = 'Failed'; detail = "$($result.Failed) track(s) failed. Check the latest run report." }
    }
    if ($result.Status -eq 'Needs attention') {
        return @{ result = 'Needs attention'; detail = 'Some tracks need review or are awaiting a verified Apple Music import. Use the guided workflow to continue.' }
    }
    @{ result = 'Success'; detail = "$($result.Success) track(s) verified in Apple Music." }
}

function Invoke-MusicSync([string] $Command, [string] $ConfigPath, [switch] $ApproveFirstImport, [switch] $Unattended) {
    if ($Unattended -and ($Command -ne 'Sync' -or $ApproveFirstImport)) { throw 'Unattended mode requires Sync without first-import approval.' }
    if ($Unattended) { Write-UnattendedStage 'Checking configuration...' }
    Assert-Runtime
    $config = Read-Configuration (Get-FullPath $ConfigPath)
    if ($Command -eq 'Exclusions') { Show-TrackExclusions $config; return }
    if ($Command -eq 'CheckDuplicates') {
        Invoke-DuplicateCheck $config
        return
    }
    Write-SyncDiagnostic "[run] command=$Command; config=$ConfigPath; workers=$($config.Processing.TranscodeWorkers); wait=$($config.AppleMusic.WaitSeconds)s" $config
    Assert-Configuration $config
    $lock = $null; $state = $null; $fatal = ''; $tracker = $null
    $counts = @{ AlreadyConfirmed = 0; MissingConfirmed = 0; Reconciled = 0; Selected = 0; CopiesCompleted = 0; CopiesFailed = 0
        CopiesReused = 0; TranscodesCompleted = 0; TranscodesSkipped = 0; TranscodesFailed = 0; TranscodesReused = 0
        Submitted = 0; ImportsConfirmed = 0; LeftoversDeleted = 0; Cleanup = 'Not attempted'; Warnings = @() }
    try {
        if ($Command -ne 'DryRun') { $lock = Enter-SyncLock $config.Paths.StateFile }
        $state = Read-SyncState $config.Paths.StateFile $config
        $copyBehaviorPreviouslyValidated = $state.CopyBehaviorValidated -is [bool] -and $state.CopyBehaviorValidated
        if ($Unattended) { Write-UnattendedStage 'Scanning...' }
        if ($Command -eq 'Start') { Write-SyncStage 2 'Find your missing music' 'Read the playlist and compare it with Apple Music.' }
        $snapshot = Get-PlaylistSnapshot $config
        Write-Host "Snapshot: $($snapshot.Entries.Count) entries; server $($snapshot.ServerVersion), API $($snapshot.ApiVersion)"
        Write-Host 'Inspecting managed media (read-only)...'
        if ($Command -in @('Start','Sync')) { $tracker = [MusicSync.MediaChangeTracker]::new($config.AppleMusic.MediaFolder) }
        $index = Get-ManagedIndex $config -Unattended:$Unattended
        $counts.Warnings += $index.Warnings
        if (-not $index.Complete) { throw 'Managed-media scan is incomplete. Resolve scan warnings before reconciliation/import.' }
        $ids = @($snapshot.Entries | ForEach-Object { [string]$_.id } | Select-Object -Unique)
        $managedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($media in $index.Items) { [void]$managedPaths.Add($media.Path) }
        $counts.AlreadyConfirmed = @($ids | Where-Object {
            $state.Tracks.ContainsKey($_) -and $state.Tracks[$_].Stage -eq 'Confirmed' -and
            $managedPaths.Contains($state.Tracks[$_].Destination)
        }).Count
        if ($Unattended) { Write-UnattendedStage 'Matching playlist' }
        Update-Reconciliation $state $snapshot $index.Items $counts $config
        $previewFailures = [Collections.Generic.HashSet[string]]::new()
        if ($Command -in @('DryRun','Start')) {
            foreach ($id in $ids) {
                $record = $state.Tracks[$id]
                if (Test-TrackExcluded $record) { continue }
                if ($record.Stage -in @('Confirmed','Ambiguous','Review','Unresolved')) { continue }
                try {
                    $record.Source = Resolve-SourcePath $record.Track.path $config
                    if (-not (Test-Path -LiteralPath $record.Source -PathType Leaf)) { throw 'Source file is unavailable.' }
                    $info = Get-MediaInfo $record.Source $config
                    [void](Get-TranscodeArguments $info $record.Source 'preview.m4a')
                    if ($Command -eq 'DryRun') { $counts.Selected++ }
                } catch { Set-TrackStage $record 'Failed' $_.Exception.Message; [void]$previewFailures.Add($id) }
            }
            if ($Command -eq 'DryRun') { return }
            $existingInSnapshot = @($ids | Where-Object { $state.Tracks[$_].Stage -eq 'Confirmed' }).Count
            $reviewInSnapshot = @($ids | Where-Object { $state.Tracks[$_].Stage -in @('Review','Ambiguous','Unresolved') }).Count
            Write-Host "Preview: $($ids.Count) unique tracks; $existingInSnapshot already in Apple Music; $($counts.MissingConfirmed) previous destinations missing; $reviewInSnapshot need review; $($previewFailures.Count) source issues."
            if (-not $state.CopyBehaviorValidated) {
                $previewCounts = $counts.Clone()
                $previewCounts.Selected = @($ids | Where-Object { -not (Test-TrackExcluded $state.Tracks[$_]) -and -not $previewFailures.Contains($_) -and $state.Tracks[$_].Stage -notin @('Confirmed','Ambiguous','Review','Unresolved') }).Count
                Write-RunReport 'DryRun' $state $config $previewCounts -Quiet
            }
        }
        Save-SyncState $state $config.Paths.StateFile
        if ($Command -eq 'Start') {
            Write-SyncStage 3 'Review uncertain matches' 'Confirm the recordings that need a closer look.'
            if (@($state.Tracks.Values | Where-Object { $_.Stage -in @('Ambiguous','Review','Unresolved') -and $_.Candidates.Count }).Count) {
                Invoke-MatchReview $state $index.Items $config -OnlyCandidates
            } else { Write-Host 'No candidate decisions needed. Continuing automatically.' }
        }
        if ($Command -eq 'Review') { Invoke-MatchReview $state $index.Items $config; return }
        if ($Command -eq 'Reconcile') { return }
        if (-not $Unattended) { Restore-MissingSubmissions $state $snapshot $config }
        # Recover confirmed cleanup even when there is no new work.
        foreach ($record in $state.Tracks.Values) { Remove-OwnedArtifacts $record $state $config $counts }
        $records = [Collections.Generic.List[object]]::new()
        foreach ($id in $ids) {
            $record = $state.Tracks[$id]
            if (Test-TrackExcluded $record) { continue }
            if ($previewFailures.Contains($id)) { continue }
            if ($record.Stage -in @('Confirmed','Ambiguous','Review','Unresolved') -or $record.Import -or $record.SubmittedUtc) { continue }
            try {
                $record.Source = Resolve-SourcePath $record.Track.path $config
                if (-not (Test-Path -LiteralPath $record.Source -PathType Leaf)) { throw 'Source file is unavailable.' }
                $records.Add($record)
            } catch { Set-TrackStage $record 'Failed' $_.Exception.Message }
        }
        Save-SyncState $state $config.Paths.StateFile
        if (-not $records.Count) {
            Write-Host 'No new tracks to convert.'
            if ($Unattended) {
                $counts.Cleanup = Remove-EmptyWorkDirectories $config
                return Get-UnattendedResult $state
            }
            Invoke-ManualImportRecovery $state $snapshot $config $counts $index $tracker
            $counts.Cleanup = Remove-EmptyWorkDirectories $config
            return
        }
        if ($Unattended -and (-not $copyBehaviorPreviouslyValidated -or -not $config.AppleMusic.CopySettingConfirmed)) {
            $detail = 'Run the guided workflow to confirm Apple Music copy-to-media behavior before unattended imports.'
            $counts.Warnings += $detail
            $status = Get-UnattendedResult $state
            if ($status.result -eq 'Needs attention') { $status.detail = $detail }
            return $status
        }
        if (-not $config.AppleMusic.CopySettingConfirmed) { throw 'Verify Apple Music copy-to-media setting, then set CopySettingConfirmed to true in JSON.' }
        if (-not $state.CopyBehaviorValidated -and -not $ApproveFirstImport) {
            if ($Command -eq 'Start') {
                if (-not (Request-FirstImportApproval)) { $counts.Warnings += 'First live import cancelled; no new audio copied or submitted.'; return }
            } else { throw 'First live import requires -ApproveFirstImport after guided setup and a reviewed DryRun.' }
        }
        if ($Command -eq 'Start') { Write-SyncStage 4 'Prepare your music' 'Copy originals, convert to ALAC and submit to Apple Music.' }
        Test-DirectoryWrite $config.Paths.Workspace; Test-DirectoryWrite $config.Paths.Reports
        Assert-DiskSpace $records.ToArray() $config
        Invoke-Processing $records.ToArray() $state $config $counts -Unattended:$Unattended
        if (@($records | Where-Object Stage -eq 'TranscodeComplete').Count) {
            if ($Unattended) { Write-UnattendedStage 'Starting Apple Music...' }
            # Launch before handoff so a failed launch leaves all outputs recoverable and unsubmitted.
            Start-AppleMusic $config
            Submit-ImportBatch $records.ToArray() $state $config $counts -Unattended:$Unattended
            if ($counts.Submitted -gt 0) {
                if ($Command -eq 'Start') { Write-SyncStage 5 'Verify your imports' 'Confirm the managed copies before cleaning up.' }
                if ($Unattended) { Write-UnattendedStage 'Waiting for Apple Music...' }
                Wait-ImportBatch $config.AppleMusic.WaitSeconds -Unattended:$Unattended
                if ($Unattended) {
                    $submitted = @($records | Where-Object { $_.Stage -eq 'Submitted' -or $_.SubmittedUtc })
                    $verification = New-UnattendedProgress 'Verifying imports' $submitted.Count 'imports confirmed'
                }
                $after = Get-ImportVerificationIndex $config $index $tracker
                if (-not $after.Complete) { $counts.Warnings += $after.Warnings; throw 'Post-import media scan is incomplete; artifacts retained.' }
                Update-Reconciliation $state $snapshot $after.Items $counts $config
                Save-SyncState $state $config.Paths.StateFile
                if ($Unattended) {
                    Write-UnattendedProgress $verification @($submitted | Where-Object Stage -eq 'Confirmed').Count -Finished
                }
                foreach ($record in $state.Tracks.Values) { Remove-OwnedArtifacts $record $state $config $counts }
            }
        }
        if (-not $Unattended) { Invoke-ManualImportRecovery $state $snapshot $config $counts $index $tracker }
        $counts.Cleanup = Remove-EmptyWorkDirectories $config
        if ($Unattended) { return Get-UnattendedResult $state }
    } catch {
        if ($Unattended -and -not $lock -and $_.Exception -is [TimeoutException]) { throw }
        $fatal = Protect-ReportText $_.Exception.Message $config
        Write-SyncDiagnostic "[run] Stopped: $fatal" $config
        throw [InvalidOperationException]::new($fatal)
    } finally {
        try {
            if ($state -and -not $fatal -and -not $Unattended -and $Command -in @('Start','Sync') -and -not [Console]::IsInputRedirected -and
                @($state.Tracks.Values | Where-Object { $_.Stage -eq 'Failed' -and -not (Test-TrackExcluded $_) -and
                    -not $_.Import -and -not $_.SubmittedUtc -and [string]$_.Track.id -in $ids }).Count) {
                Select-TrackExclusions $state $config -CurrentPlaylistOnly
            }
            if ($state) { Write-RunReport $Command $state $config $counts $fatal -Quiet:$Unattended -Unattended:$Unattended }
        } finally { if ($tracker) { $tracker.Dispose() }; if ($lock) { $lock.Dispose() } }
    }
}

Export-ModuleMember -Function *
