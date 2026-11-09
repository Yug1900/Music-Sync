#Requires -Version 7.0
[CmdletBinding()]
param([switch] $KeepArtifacts)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
function Assert-Throws([scriptblock] $Action, [string] $Pattern) {
    $caught = ''
    try { & $Action } catch { $caught = $_.Exception.Message }
    Assert ($caught -like $Pattern) "Expected '$Pattern'; got '$caught'"
}
function New-Fixture([string] $Name) {
    $root = Join-Path $script:TestRoot $Name
    $config = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
    $config.Navidrome.Url = 'https://fixture.invalid'; $config.Navidrome.Username = 'fixture-user'; $config.Navidrome.Password = 'fixture-secret'
    $config.PlaylistName = 'iPod'; $config.Source.Root = Join-Path $root 'source'
    $config.AppleMusic.MediaFolder = Join-Path $root 'media'
    $config.AppleMusic.ImportFolder = Join-Path $root 'media/import'
    $config.Paths.Workspace = Join-Path $root 'work'; $config.Paths.Reports = Join-Path $root 'reports'
    $config.Paths.StateFile = Join-Path $root 'state/state.json'
    $config.AppleMusic.CopySettingConfirmed = $true; $config.Processing.ReserveGiB = 0
    foreach ($path in @($config.Source.Root,$config.AppleMusic.MediaFolder,$config.AppleMusic.ImportFolder,$config.Paths.Workspace)) { [void][IO.Directory]::CreateDirectory($path) }
    $config
}
function New-Audio([string] $Path, [int] $Bits = 16, [switch] $Artwork, [int] $Rate = 48000, [switch] $RichTags) {
    $args = @('-hide_banner','-nostdin','-v','error','-y','-f','lavfi','-i',"sine=frequency=440:sample_rate=${Rate}:duration=0.3")
    if ($Artwork) { $args += @('-f','lavfi','-i','color=c=red:s=32x32:d=0.3') }
    $args += @('-map','0:a','-c:a','flac','-sample_fmt',$(if ($Bits -eq 16) { 's16' } else { 's32' }),'-bits_per_raw_sample',[string]$Bits)
    if ($Artwork) { $args += @('-map','1:v','-c:v','mjpeg','-frames:v','1','-disposition:v','attached_pic') }
    $args += @('-metadata','artist=Artist','-metadata','album=Album','-metadata','title=Song','-metadata','track=1','-metadata','disc=1','-metadata','date=2024','-metadata','genre=Rock')
    if ($RichTags) {
        $args += @('-metadata','lastfm_url=https://fixture.invalid/song','-metadata','musicbrainz_trackid=fixture-id',
            '-metadata','replaygain_track_gain=-9.00 dB','-metadata',"lyrics=First line`nCafé 日本語",
            '-metadata','album_artist=Album Artist','-metadata','mood=Carefree',
            '-metadata','track=01/12','-metadata','disc=01/02')
    }
    $args += $Path
    $result = Invoke-Tool 'ffmpeg.exe' $args
    Assert ($result.ExitCode -eq 0) "Fixture generation: $($result.Error)"
}
function New-Track([string] $Id = 'one', [string] $Path = '01 Song.flac') {
    @{ id = $Id; artist = 'Artist'; album = 'Album'; title = 'Song'; duration = 0.3; path = $Path; track = 1; discNumber = 1 }
}
function New-Counts {
    @{ Reconciled = 0; ImportsConfirmed = 0; LeftoversDeleted = 0; Warnings = @(); Selected = 0; CopiesCompleted = 0; CopiesReused = 0; CopiesFailed = 0
       TranscodesCompleted = 0; TranscodesReused = 0; TranscodesFailed = 0; TranscodesSkipped = 0; Submitted = 0 }
}
$script:TestRoot = Join-Path (Get-FullPath (Join-Path $PSScriptRoot '../.test-work')) ([Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($script:TestRoot)
try {
    Write-Host 'Configuration and filesystem guards'
    $c = New-Fixture 'guards'
    Assert-Configuration $c
    $c.AppleMusic.CopySettingConfirmed = 'false'
    Assert-Throws { Assert-Configuration $c } '*JSON boolean*'
    $c.AppleMusic.CopySettingConfirmed = $true
    Assert ((Resolve-SourcePath 'Artist/01 Song.flac' $c) -like '*Artist*01 Song.flac') 'Relative source mapping'
    Assert-Throws { Resolve-SourcePath '../escape.flac' $c } '*escapes*'
    Assert-Throws { Resolve-SourcePath 'C:/outside.flac' $c } '*relative*'
    $c.Source.ApiPathPrefix = '/music'
    Assert ((Resolve-SourcePath '/music/Artist/01 Song.flac' $c) -like '*Artist*') 'Configured prefix mapping'
    Assert-Throws { Resolve-SourcePath '/music-other/01.flac' $c } '*prefix*'
    $c.Source.ApiPathPrefix = ''
    $c.Navidrome.Url = 'http://fixture.invalid'
    Assert-Throws { Assert-Configuration $c } '*HTTP requires*'
    $c.Navidrome.Url = 'https://fixture.invalid'
    $c.Paths.Workspace = Join-Path $c.AppleMusic.MediaFolder 'work'
    Assert-Throws { Assert-Configuration $c } '*non-overlapping*'

    Write-Host 'Matching and ambiguity'
    $c = New-Fixture 'matches'; $track = New-Track
    $media = @{ Path = 'C:\01 Song.m4a'; Duration = 0.3; Tags = @{ artist = ' artist '; album = 'Album'; title = 'Song'; track = '01/10'; disc = '1' } }
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Unique') 'Normalized exact match'
    Assert ((Get-MatchResult $track @($media, $media) $c).Kind -eq 'Ambiguous') 'Never choose among duplicates'
    $media.Duration = 2.31
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Missing') 'Duration tolerance boundary'
    $media.Duration = 0.3; $media.Tags.track = '2'
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Missing') 'Track-number conflict'
    $media.Tags.track = '1'; $media.Path = 'C:\02 Song.m4a'
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Missing') 'Filename number conflict'
    $track.title = ''
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Review') 'Missing metadata blocks import'
    Assert ((Get-NormalizedTag "e$([char]0x301)" $c) -ceq (Get-NormalizedTag 'é' $c)) 'Unicode canonical equivalence'
    $track = New-Track; $track.artist='Artist; Guest'; $track.track=16; $track.path='16 - Song.flac'
    $media=@{Path='C:\1-16 Song.m4a';Duration=0.3;Tags=@{artist='Artist, Guest';album='Album';title='Song';track='16/20';disc='1'}}
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Unique') 'Ordered multi-artist separator differences and disc-track filenames do not create duplicates'
    $track.path='2-16 Song.flac'
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Missing') 'Conflicting explicit disc prefixes remain rejected'
    $track.path='16 - Song.flac';$media.Tags.album='Album (Anniversary Edition)'
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Review') 'Edition differences with matching title/duration require review instead of a new import'
    $media.Duration=0.01;$track.duration=190
    Assert ((Get-MatchResult $track @($media) $c).Kind -eq 'Missing') 'Truncated or different-duration recordings are never accepted by relaxed review matching'
    $track.duration=0.3;$media.Duration=0.3
    $reviewState=New-SyncState $c;$reviewRecord=New-TrackRecord $track 'iPod';$reviewRecord.Candidates=@($media.Path);Set-TrackStage $reviewRecord 'Review';$reviewState.Tracks.one=$reviewRecord
    $reviewModule=Get-Module MusicSync
    & $reviewModule {function script:Read-Host($Prompt){'1'}}
    try {Invoke-MatchReview $reviewState @($media) $c 6>&1 | Out-Null}
    finally {& $reviewModule {Remove-Item Function:Read-Host}}
    Assert ($reviewRecord.Stage -eq 'Confirmed' -and $reviewRecord.MatchEvidence.Method -eq 'ExplicitTerminalReview') 'Edition/alias candidates require and preserve explicit user review decisions'

    Write-Host 'Copy integrity and real FFmpeg conversions'
    $c = New-Fixture 'audio'; $source = Join-Path $c.Source.Root '01 Song.flac'
    New-Audio $source 16 -Artwork -RichTags
    $copy = Join-Path $c.Paths.Workspace 'source.flac'
    $hash = Copy-VerifiedSource $source $copy
    Assert (Test-Artifact $copy $hash) 'Copied SHA-256 matches'
    $info = Get-MediaInfo $copy $c
    Assert ($info.Bits -eq 16 -and $info.Artwork) 'Source profile/artwork detected'
    $output = Join-Path $c.Paths.Workspace 'out16.m4a'
    $result = Convert-Track $copy $output $c
    Assert $result.Success "16-bit conversion: $($result.Reason)"
    $outInfo = Get-MediaInfo $output $c
    Assert ($outInfo.Codec -eq 'alac' -and $outInfo.Bits -eq 16 -and $outInfo.Rate -eq 44100 -and $outInfo.Artwork) 'Required output audio and artwork'
    foreach ($key in @('lastfm_url','musicbrainz_trackid','replaygain_track_gain','lyrics','album_artist','mood','track','disc')) {
        Assert ($outInfo.Tags[$key] -ceq $info.Tags[$key]) "Preserved rich FLAC metadata: $key"
    }
    $audioBefore = Invoke-Tool $c.Tools.FFmpeg @('-v','error','-i',$output,'-map','0:a:0','-f','hash','-hash','sha256','-')
    $extraTags = [Collections.Generic.Dictionary[string,string]]::new(); $extraTags.Add('extra_fixture','additional value')
    [MusicSync.Mp4Metadata]::Append($output, $extraTags)
    $audioAfter = Invoke-Tool $c.Tools.FFmpeg @('-v','error','-i',$output,'-map','0:a:0','-f','hash','-hash','sha256','-')
    Assert ($audioBefore.ExitCode -eq 0 -and $audioAfter.ExitCode -eq 0 -and $audioBefore.Output -ceq $audioAfter.Output) 'Metadata editing leaves decoded audio unchanged'
    $frontMoov = Join-Path $c.Paths.Workspace 'front-moov.m4a'
    $remux = Invoke-Tool $c.Tools.FFmpeg @('-v','error','-y','-i',$output,'-c','copy','-movflags','+faststart',$frontMoov)
    Assert ($remux.ExitCode -eq 0) 'Generated unsupported front-moov layout'
    $frontHash = (Get-FileHash -LiteralPath $frontMoov).Hash
    Assert-Throws { [MusicSync.Mp4Metadata]::Append($frontMoov, $extraTags) } '*trailing*'
    Assert ((Get-FileHash -LiteralPath $frontMoov).Hash -ceq $frontHash) 'Unsupported layouts are rejected before modifying any bytes'
    $storageRecord = New-TrackRecord (New-Track) 'iPod'; $storageRecord.Source = $source; $storageRecord.Track.duration = 3600
    $storage = Get-BatchStorageEstimate @($storageRecord)
    Assert ($storage.Workspace -gt (3600 * 44100 * 2 * 2) -and $storage.Workspace -lt 1GB) 'Storage estimate covers target stereo PCM with overhead without charging for 192kHz/24-bit output'
    Assert ($storage.Destination -gt 0 -and $storage.Workspace -gt $storage.Destination) 'Storage budgets include workspace copies and a separate destination batch'
    # A FLAC can end cleanly on a frame boundary while STREAMINFO claims more samples.
    # FFmpeg exits successfully in this case; full decoding must still detect truncation.
    $shortFile = Join-Path $c.Paths.Workspace 'overstated-duration.flac'
    $shortBytes = [IO.File]::ReadAllBytes($copy)
    $shortBytes[21] = $shortBytes[21] -band 0xF0
    $shortBytes[22] = 0; $shortBytes[23] = 3; $shortBytes[24] = 0xA9; $shortBytes[25] = 0x80 # 240000 samples = 5 s at 48 kHz
    [IO.File]::WriteAllBytes($shortFile, $shortBytes)
    $shortInfo = Get-MediaInfo $shortFile $c
    Assert ($shortInfo.Duration -eq 5) 'Generated valid FLAC frames with an overstated source header'
    $shortOutput = Join-Path $c.Paths.Workspace 'short.m4a'
    $shortResult = Convert-Track $shortFile $shortOutput $c
    Assert (-not $shortResult.Success -and $shortResult.SourceInvalid -and $shortResult.Reason -like '*Decoded duration*source header*original FLAC*') 'Silent source truncation is diagnosed before transcoding'
    Assert (-not (Test-Path -LiteralPath $shortOutput)) 'Truncated source never creates an importable output'
    $repairState = New-SyncState $c; $repairRecord = New-TrackRecord (New-Track 'repair') 'iPod'; $repairRecord.Source = $shortFile
    $repairState.Tracks.repair = $repairRecord; $repairCounts = New-Counts
    Invoke-Processing @($repairRecord) $repairState $c $repairCounts
    Assert ($repairRecord.Stage -eq 'Failed' -and -not $repairRecord.CopyHash -and (Test-Path -LiteralPath $repairRecord.Copy)) 'Rejected source copies are retained but invalidated for retry'
    [IO.File]::WriteAllBytes($shortFile, [IO.File]::ReadAllBytes($copy))
    Invoke-Processing @($repairRecord) $repairState $c $repairCounts
    Assert ($repairRecord.Stage -eq 'TranscodeComplete' -and $repairRecord.CopyHash) 'Replacing a bad original recovers on the next run without clearing state'
    Assert (((Get-TranscodeArguments $info $copy $output) -join ' ') -like '*dither_method=none*') '16-bit no dithering'
    New-Audio $source 24 -Rate 96000
    $info24 = Get-MediaInfo $source $c
    Assert ($info24.Bits -eq 24) 'Real 24-bit fixture'
    Assert (((Get-TranscodeArguments $info24 $source $output) -join ' ') -like '*dither_method=triangular*') '24-bit triangular dithering'
    $result24 = Convert-Track $source (Join-Path $c.Paths.Workspace 'out24.m4a') $c
    Assert $result24.Success "24-bit conversion: $($result24.Reason)"
    $info24.Bits = 32
    Assert-Throws { Get-TranscodeArguments $info24 $source $output } '*Unsupported*'
    $info24.Bits = 0
    Assert-Throws { Get-TranscodeArguments $info24 $source $output } '*Unsupported*'
    [IO.File]::AppendAllText($copy, 'corruption')
    Assert (-not (Test-Artifact $copy $hash)) 'Recovery rejects changed copy'
    [IO.File]::WriteAllText((Join-Path $c.Paths.Workspace 'bad.flac'), 'not audio')
    $bad = Convert-Track (Join-Path $c.Paths.Workspace 'bad.flac') (Join-Path $c.Paths.Workspace 'bad.m4a') $c
    Assert (-not $bad.Success -and -not (Test-Path -LiteralPath (Join-Path $c.Paths.Workspace 'bad.m4a'))) 'Bad input never becomes importable output'

    Write-Host 'Durable state, handoff interruption, and cleanup'
    $refreshState = New-SyncState $c
    $oldTrack = New-Track 'refresh' 'Artist/Album/01-01 - Song.flac'
    $refreshRecord = New-TrackRecord $oldTrack 'iPod'; Set-TrackStage $refreshRecord 'Failed' 'Source file is unavailable.'
    $refreshState.Tracks.refresh = $refreshRecord
    $realTrack = New-Track 'refresh' '/music/Artist/Artist - Album/01 - Song.flac'
    Update-Reconciliation $refreshState @{Name='iPod';Entries=@($realTrack)} @() (New-Counts) $c
    Assert ($refreshRecord.Track.path -ceq $realTrack.path -and $refreshRecord.Stage -eq 'Eligible') 'Unprocessed failed tracks adopt fresh real paths without resetting the manifest'
    $refreshRecord.CopyHash = 'completed-copy'
    $otherTrack = New-Track 'refresh' '/different/path.flac'
    Update-Reconciliation $refreshState @{Name='iPod';Entries=@($otherTrack)} @() (New-Counts) $c
    Assert ($refreshRecord.Track.path -ceq $realTrack.path) 'Completed copy evidence pins its original snapshot metadata for recovery'
    $refreshRecord.CopyHash = ''; $refreshRecord.Import = 'C:\pending.m4a'
    Update-Reconciliation $refreshState @{Name='iPod';Entries=@($otherTrack)} @() (New-Counts) $c
    Assert ($refreshRecord.Track.path -ceq $realTrack.path) 'Potentially submitted tracks preserve verification evidence'
    $refreshRecord.Import = ''; Set-TrackStage $refreshRecord 'Confirmed'
    Update-Reconciliation $refreshState @{Name='iPod';Entries=@($otherTrack)} @() (New-Counts) $c
    Assert ($refreshRecord.Track.path -ceq $realTrack.path -and $refreshRecord.Stage -eq 'Confirmed') 'Confirmed entries remain append-only after API path changes'
    $state = New-SyncState $c; $track = New-Track
    $record = New-TrackRecord $track 'iPod'; $state.Tracks.one = $record
    Save-SyncState $state $c.Paths.StateFile
    Set-TrackStage $record 'CopyInProgress'; Save-SyncState $state $c.Paths.StateFile
    Assert (Test-Path -LiteralPath ($c.Paths.StateFile + '.bak')) 'Atomic state has backup'
    $heldReader = [IO.FileStream]::new($c.Paths.StateFile, 'Open', 'Read', 'Read')
    $releaseReader = Start-ThreadJob -ScriptBlock { param($stream) Start-Sleep -Milliseconds 300; $stream.Dispose() } -ArgumentList $heldReader
    try {
        $state.Reconciled = $true
        Save-SyncState $state $c.Paths.StateFile
    } finally { $heldReader.Dispose(); $releaseReader | Wait-Job | Remove-Job -Force }
    $loaded = Read-SyncState $c.Paths.StateFile $c
    Assert ($loaded.Tracks.one.Stage -eq 'CopyInProgress') 'Stage persisted'
    Assert ($loaded.Reconciled) 'Atomic journal update survives a transient Windows reader lock'
    $lock = Enter-SyncLock $c.Paths.StateFile
    try { Assert-Throws { Enter-SyncLock $c.Paths.StateFile } '*lock*' } finally { $lock.Dispose() }
    $snapshot = @{ Name = 'iPod'; Entries = @($track) }
    $record.Import = Join-Path $c.AppleMusic.ImportFolder 'uncertain.m4a'; Set-TrackStage $record 'SubmissionInProgress'
    $counts = New-Counts
    Update-Reconciliation $state $snapshot @() $counts $c
    Assert ($record.Stage -eq 'Unresolved') 'Crash before submission commit never automatically retries'
    [IO.File]::WriteAllText($record.Import, 'unconfirmed')
    Remove-OwnedArtifacts $record $state $c $counts
    Assert (Test-Path -LiteralPath $record.Import) 'Unconfirmed import retained'
    $record.Copy = ''; $record.Output = ''; $record.OutputHash = (Get-FileHash -LiteralPath $record.Import).Hash
    $media = @{ Path = Join-Path $c.AppleMusic.MediaFolder '01 Song.m4a'; Duration = 0.3; Tags = @{ artist='Artist'; album='Album'; title='Song';track='1';disc='1' } }
    Update-Reconciliation $state $snapshot @($media) $counts $c
    Assert ($record.Stage -eq 'Confirmed' -and $state.CopyBehaviorValidated) 'Crash after handoff recovered through managed-media evidence'
    Save-SyncState $state $c.Paths.StateFile
    Remove-OwnedArtifacts $record $state $c $counts
    Assert (-not (Test-Path -LiteralPath $record.Import)) 'Only confirmed owned leftover deleted'
    Update-Reconciliation $state @{Name='iPod';Entries=@()} @() $counts $c
    Assert ($record.Stage -eq 'Confirmed') 'Playlist removal does not unconfirm or remove destination'
    Assert ((Protect-ReportText 'fixture-secret fixture-user' $c) -notmatch 'fixture-secret|fixture-user') 'Secret redaction'

    Write-Host 'Coordinator integration with simulated Navidrome and Apple Music'
    $c = New-Fixture 'integration'
    $source = Join-Path $c.Source.Root '01 Song.flac'; New-Audio $source 16 -Artwork
    $configPath = Join-Path ([IO.Path]::GetDirectoryName($c.Source.Root)) 'Music-Sync.Config.json'
    # Test config is local, ignored and protected exactly like production configuration.
    Write-PrivateJson $configPath $c
    $module = Get-Module MusicSync
    & $module {
        $script:FixtureWaits = 0
        $script:FixtureSnapshotReads = 0
        $script:FixtureApprovals = 0
        $script:FixtureApprove = $false
        function script:Request-FirstImportApproval {
            $script:FixtureApprovals++
            $script:FixtureApprove
        }
        function script:Get-PlaylistSnapshot($Config) {
            $script:FixtureSnapshotReads++
            @{ Name='iPod'; CapturedUtc=[DateTime]::UtcNow.ToString('o'); ServerVersion='fixture';ApiVersion='1.16.1'
               Entries=@(@{id='one';artist='Artist';album='Album';title='Song';duration=0.3;path='01 Song.flac';track=1;discNumber=1}) }
        }
        function script:Start-AppleMusic($Config) { }
        function script:Wait-ImportBatch($Seconds) {
            $script:FixtureWaits++
            foreach ($file in Get-ChildItem -LiteralPath $script:FixtureConfig.AppleMusic.ImportFolder -File) {
                Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $script:FixtureConfig.AppleMusic.MediaFolder '01 Song.m4a')
                # Leave a copy in the watched directory to exercise positively confirmed cleanup.
            }
        }
    }
    & $module { param($config) $script:FixtureConfig = $config } $c
    Invoke-MusicSync DryRun $configPath
    Assert (-not (Test-Path -LiteralPath $c.Paths.StateFile)) 'DryRun does not create state'
    Assert (@(Get-ChildItem -LiteralPath $c.AppleMusic.ImportFolder -File).Count -eq 0) 'DryRun submits nothing'
    Assert-Throws { Invoke-MusicSync Sync $configPath } '*ApproveFirstImport*'
    $reads = & $module { $script:FixtureSnapshotReads }
    Invoke-MusicSync Start $configPath
    Assert ((& $module { $script:FixtureSnapshotReads }) -eq ($reads + 1)) 'Guided Start takes exactly one playlist snapshot'
    Assert ((& $module { $script:FixtureApprovals }) -eq 1) 'Guided Start requests first live approval'
    Assert (@(Get-ChildItem -LiteralPath $c.AppleMusic.ImportFolder -File).Count -eq 0) 'Cancelled first approval imports nothing'
    Assert (@(Get-ChildItem -LiteralPath $c.Paths.Workspace -Recurse -File).Count -eq 0) 'Cancellation copies no new audio'
    & $module { $script:FixtureApprove = $true }
    $reads = & $module { $script:FixtureSnapshotReads }
    Invoke-MusicSync Start $configPath
    Assert ((& $module { $script:FixtureSnapshotReads }) -eq ($reads + 1)) 'Preview, reconcile and import share one snapshot'
    $loaded = Read-SyncState $c.Paths.StateFile $c
    Assert ($loaded.Tracks.one.Stage -eq 'Confirmed') 'End-to-end import confirmation'
    Assert (@(Get-ChildItem -LiteralPath $c.AppleMusic.ImportFolder -File).Count -eq 0) 'Confirmed leftover removed'
    Assert (-not (Test-Path -LiteralPath $c.Paths.Workspace)) 'Successful workspace cleaned'
    $waits = & $module { $script:FixtureWaits }
    Assert ($waits -eq 1) 'One batch wait'
    $before = (Get-FileHash -LiteralPath (Join-Path $c.AppleMusic.MediaFolder '01 Song.m4a')).Hash
    Invoke-MusicSync Start $configPath
    Assert ((& $module { $script:FixtureApprovals }) -eq 2) 'Confirmed workflow does not request approval again'
    Assert ((& $module { $script:FixtureWaits }) -eq 1) 'Second run submits/waits zero times'
    Assert ((Get-FileHash -LiteralPath (Join-Path $c.AppleMusic.MediaFolder '01 Song.m4a')).Hash -ceq $before) 'Destination untouched'
    $allReports = Get-ChildItem -LiteralPath $c.Paths.Reports -File | Get-Content -Raw
    Assert (($allReports -join '') -notmatch 'fixture-secret') 'Reports contain no password'

    Write-Host 'Partial import, delayed confirmation, and failed-worker isolation'
    $c = New-Fixture 'partial'
    $good = Join-Path $c.Source.Root '01 Song.flac'; New-Audio $good
    $good2 = Join-Path $c.Source.Root '02 Song.flac'
    $retag = Invoke-Tool 'ffmpeg.exe' @('-hide_banner','-v','error','-y','-i',$good,'-c','copy','-metadata','track=2',$good2)
    Assert ($retag.ExitCode -eq 0) 'Second real audio fixture'
    [IO.File]::WriteAllText((Join-Path $c.Source.Root 'bad.flac'), 'bad')
    $state = New-SyncState $c; $counts = New-Counts
    $one = New-Track; $two = New-Track 'two' '02 Song.flac'; $two.track = 2
    $three = New-Track 'three' 'bad.flac'
    foreach ($t in @($one,$two,$three)) {
        $r = New-TrackRecord $t 'iPod'; $r.Source = Resolve-SourcePath $t.path $c; $state.Tracks[$t.id] = $r
    }
    Invoke-Processing @($state.Tracks.Values) $state $c $counts
    Assert ($counts.TranscodesCompleted -eq 2 -and ($counts.TranscodesFailed + $counts.TranscodesSkipped) -eq 1) 'Bad file does not abort valid workers'
    Assert (@(Get-ChildItem -LiteralPath $c.AppleMusic.ImportFolder -File).Count -eq 0) 'Nothing submitted during processing'
    Submit-ImportBatch @($state.Tracks.Values) $state $c $counts
    Assert ($counts.Submitted -eq 2) 'Successful batch only'
    $r1 = $state.Tracks.one; $r2 = $state.Tracks.two
    Copy-Item -LiteralPath $r1.Import -Destination (Join-Path $c.AppleMusic.MediaFolder '01 Song.m4a')
    $index = Get-ManagedIndex $c
    Assert ($index.Items.Count -eq 1) 'Managed scan excludes watched import files'
    $snapshot = @{Name='iPod';Entries=@($one,$two,$three)}
    Update-Reconciliation $state $snapshot $index.Items $counts $c
    Save-SyncState $state $c.Paths.StateFile
    foreach ($r in $state.Tracks.Values) { Remove-OwnedArtifacts $r $state $c $counts }
    Assert ($r1.Stage -eq 'Confirmed' -and $r2.Stage -eq 'Unresolved') 'Partial success recorded per track'
    Assert (Test-Path -LiteralPath $r2.Import) 'Unresolved import kept'
    Assert (Test-Path -LiteralPath $r2.Output) 'Unresolved output kept for recovery'
    Submit-ImportBatch @($state.Tracks.Values) $state $c $counts
    Assert ($counts.Submitted -eq 2) 'Unresolved track not resubmitted'
    Copy-Item -LiteralPath $r2.Import -Destination (Join-Path $c.AppleMusic.MediaFolder '02 Song.m4a')
    Update-Reconciliation $state $snapshot (Get-ManagedIndex $c).Items $counts $c
    Assert ($r2.Stage -eq 'Confirmed') 'Delayed import recovered without resubmission'
    $hashState = New-SyncState $c; $hashTrack = $two.Clone(); $hashTrack.id = 'hash-proof'; $hashTrack.album = 'API-only edition suffix'
    $hashRecord = New-TrackRecord $hashTrack 'iPod'; $hashRecord.Output = $r2.Output; $hashRecord.OutputHash = $r2.OutputHash
    $hashRecord.Import = $r2.Import; $hashRecord.SubmittedUtc = [DateTime]::UtcNow.ToString('o'); $hashState.Tracks[$hashTrack.id] = $hashRecord
    Update-Reconciliation $hashState @{Name='iPod';Entries=@($hashTrack)} (Get-ManagedIndex $c).Items (New-Counts) $c
    Assert ($hashRecord.Stage -eq 'Confirmed' -and $hashRecord.MatchEvidence.Method -eq 'SubmittedOutputSHA256') 'Exact submitted ALAC copies confirm despite differing API album labels'
    $duplicate = Join-Path $c.AppleMusic.MediaFolder 'duplicate.m4a'
    Copy-Item -LiteralPath (Join-Path $c.AppleMusic.MediaFolder '02 Song.m4a') -Destination $duplicate
    Set-TrackStage $hashRecord 'Unresolved'
    Update-Reconciliation $hashState @{Name='iPod';Entries=@($hashTrack)} (Get-ManagedIndex $c).Items (New-Counts) $c
    Assert ($hashRecord.Stage -eq 'Ambiguous' -and $hashRecord.Candidates.Count -eq 2) 'Identical submitted output duplicates still require review'
    Remove-Item -LiteralPath $duplicate
    [IO.File]::AppendAllText($r2.Import, 'external change')
    Remove-OwnedArtifacts $r2 $state $c $counts
    Assert (Test-Path -LiteralPath $r2.Import) 'Changed leftover is never deleted'
    # A corrupt managed file must block missing-track conclusions.
    [IO.File]::WriteAllText((Join-Path $c.AppleMusic.MediaFolder 'broken.m4a'), 'broken')
    Assert (-not (Get-ManagedIndex $c).Complete) 'Incomplete scan fails closed'
    $c.Processing.ReserveGiB = 1000000
    Assert-Throws { Assert-DiskSpace @($r1) $c } '*Insufficient*'

    Write-Host 'Failed journal save before import handoff'
    $c = New-Fixture 'before-handoff'; $state = New-SyncState $c; $counts = New-Counts
    $source = Join-Path $c.Source.Root '01 Song.flac'; New-Audio $source
    $record = New-TrackRecord (New-Track) 'iPod'; $record.Output = Join-Path $c.Paths.Workspace 'output.m4a'
    $converted = Convert-Track $source $record.Output $c; Assert $converted.Success 'Pre-handoff conversion fixture'
    $record.OutputHash = $converted.Hash; Set-TrackStage $record 'TranscodeComplete'; $state.Tracks.one = $record
    Save-SyncState $state $c.Paths.StateFile
    $heldReader = [IO.FileStream]::new($c.Paths.StateFile, 'Open', 'Read', 'Read')
    $releaseReader = Start-ThreadJob -ScriptBlock { param($stream) Start-Sleep -Milliseconds 3000; $stream.Dispose() } -ArgumentList $heldReader
    try { Submit-ImportBatch @($record) $state $c $counts }
    finally { $heldReader.Dispose(); $releaseReader | Wait-Job | Remove-Job -Force }
    Assert ($record.Stage -eq 'Failed' -and -not $record.Import -and -not $record.SubmittedUtc) 'A journal failure before Move remains safely retryable'
    Assert (@(Get-ChildItem -LiteralPath $c.AppleMusic.ImportFolder -File).Count -eq 0 -and (Test-Artifact $record.Output $record.OutputHash)) 'Pre-handoff failure retains validated output and submits nothing'

    Write-Host 'Playlist snapshots and authentication contract'
    Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
    $module = Get-Module MusicSync; $c = New-Fixture 'api'
    & $module {
        $script:ApiCalls = [Collections.Generic.List[object]]::new()
        $script:PlaylistFixture = @(@{id='p';name='iPod'})
        function script:Invoke-RestMethod {
            param($Method,$Uri,$Body,$TimeoutSec,$MaximumRedirection)
            $script:ApiCalls.Add(@{Method=$Method;Uri=$Uri;Body=$Body.Clone()})
            $data = @{status='ok';version='1.16.1';serverVersion='test-version'}
            if ($Uri -like '*/getPlaylists.view') { $data.playlists = @{playlist=$script:PlaylistFixture} }
            if ($Uri -like '*/getPlaylist.view') { $data.playlist = @{entry=@(@{id='one';artist='Artist';album='Album';title='Song';duration=1;path='01 Song.flac'})} }
            @{'subsonic-response'=$data}
        }
    }
    $snapshot = Get-PlaylistSnapshot $c
    Assert ($snapshot.Entries.Count -eq 1 -and $snapshot.ServerVersion -eq 'test-version') 'Snapshot preserves version and playlist'
    $calls = & $module { $script:ApiCalls.ToArray() }
    Assert ($calls.Count -eq 3) 'One ping, one list and one playlist capture'
    foreach ($call in $calls) {
        Assert ($call.Method -eq 'Post' -and $call.Uri -notmatch 'fixture-secret|fixture-user|[?]') 'Auth never placed in request URL'
        $md5 = [Security.Cryptography.MD5]::Create()
        try { $expected = [BitConverter]::ToString($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($c.Navidrome.Password + $call.Body.s))).Replace('-','').ToLowerInvariant() }
        finally { $md5.Dispose() }
        Assert ($call.Body.t -ceq $expected -and -not $call.Body.ContainsKey('p')) 'Correct salted Subsonic token'
    }
    Assert ($calls[0].Body.s -cne $calls[1].Body.s) 'Fresh salt per request'
    & $module { $script:PlaylistFixture = @(@{id='p';name='ipod'}) }
    Assert-Throws { Get-PlaylistSnapshot $c } '*found 0*'
    & $module { $script:PlaylistFixture = @(@{id='p';name='iPod'},@{id='q';name='iPod'}) }
    Assert-Throws { Get-PlaylistSnapshot $c } '*found 2*'
    & $module { function script:Invoke-RestMethod { throw 'fixture-secret reflected by proxy' } }
    Assert-Throws { Invoke-Navidrome 'ping' $c } '*details suppressed*'

    Write-Host "PASS: $script:Assertions assertions" -ForegroundColor Green
} finally {
    if (-not $KeepArtifacts -and (Test-WithinPath $script:TestRoot (Join-Path $PSScriptRoot '../.test-work'))) {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
    } else { Write-Host "Test artifacts: $script:TestRoot" }
    Remove-Module MusicSync -ErrorAction SilentlyContinue
}
