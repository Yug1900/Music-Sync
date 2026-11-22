#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../.test-work/exclusions-' + [Guid]::NewGuid().ToString('N'))))
$config = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
$config.Navidrome.Url = 'https://fixture.invalid'; $config.Navidrome.Password = 'fixture-secret'
$config.Source.Root = Join-Path $root 'source'; $config.Source.ApiPathPrefix = ''
$config.AppleMusic.MediaFolder = Join-Path $root 'media'; $config.AppleMusic.ImportFolder = Join-Path $root 'media/import'
$config.Paths.StateFile = Join-Path $root 'state/state.json'; $config.Paths.Workspace = Join-Path $root 'work'; $config.Paths.Reports = Join-Path $root 'reports'
$module = Get-Module MusicSync
function Set-Answers([object[]] $Answers) {
    & $module {
        param($answers)
        $script:Answers = [Collections.Generic.Queue[object]]::new()
        foreach ($answer in $answers) { $script:Answers.Enqueue($answer) }
        function script:Read-ExclusionInput($Prompt) {
            if ($script:Answers.Count) { return $script:Answers.Dequeue() }
            return $null
        }
    } $Answers
}
try {
    [void][IO.Directory]::CreateDirectory($config.AppleMusic.ImportFolder)
    $state = New-SyncState $config
    foreach ($id in @('one','two','three')) {
        $track = @{id=$id;artist='Artist';title=$id;album='Album';path="$id.flac";duration=1;track=0;discNumber=0}
        $record = New-TrackRecord $track 'iPod'; Set-TrackStage $record 'Failed' 'Source file is unavailable.'
        $state.Tracks[$id] = $record
    }
    $state.LastSnapshot = @{Name='iPod';Entries=@($state.Tracks.one.Track,$state.Tracks.two.Track)}
    [void]$state.Tracks.one.Remove('Excluded')
    Assert (-not (Test-TrackExcluded $state.Tracks.one)) 'Legacy track records remain eligible without migration'
    $configPath = Join-Path $root 'config.json'; Write-PrivateJson $configPath $config
    Save-SyncState $state $config.Paths.StateFile

    # Sorted selection is one, three, two; invalid input cannot partially apply.
    Set-Answers @('1,99','1,3,1')
    $selection = Select-TrackExclusions $state $config 6>&1 | Out-String
    Assert ($selection -match 'Choose only numbers') 'Invalid multi-selection is rejected before mutation'
    Assert ((Test-TrackExcluded $state.Tracks.one) -and (Test-TrackExcluded $state.Tracks.two) -and -not (Test-TrackExcluded $state.Tracks.three)) 'Multi-selection excludes only the chosen failed tracks and handles duplicate numbers'
    $loaded = Read-SyncState $config.Paths.StateFile $config
    Assert ((Test-TrackExcluded $loaded.Tracks.one) -and $loaded.Tracks.one.Stage -eq 'Failed' -and $loaded.Tracks.one.Reason -eq 'Source file is unavailable.') 'Exclusions persist without overwriting failure evidence'
    $result = Get-RunResult 'Sync' $loaded
    Assert ($result.Total -eq 2 -and $result.Excluded -eq 2 -and $result.Failed -eq 0 -and $result.Pending -eq 0 -and $result.Status -eq 'Success') 'Excluded tracks are counted separately from current failures, with historical tracks excluded from totals'
    $counts = @{Selected=0;Submitted=0;ImportsConfirmed=0;Reconciled=0;Warnings=@();Cleanup='Not attempted'}
    $console = Write-RunReport 'Sync' $loaded $config $counts 6>&1 | Out-String
    Assert ($console -match 'Excluded\s+2' -and $console -notmatch '\[Failed\] Artist - one') 'Summary shows excluded total without treating excluded tracks as failures'
    $report = Get-ChildItem $config.Paths.Reports -Filter '*.json' | Get-Content -Raw | ConvertFrom-Json -AsHashtable
    Assert ($report.ExcludedTracks.Count -eq 2 -and $report.Result.Excluded -eq 2 -and $report.Tracks.Count -eq 1) 'Reports retain explicit exclusions and original failure reasons'

    $changed = $loaded.Tracks.one.Track.Clone(); $changed.path = 'new-path.flac'
    Update-Reconciliation $loaded @{Name='iPod';Entries=@($changed,$loaded.Tracks.two.Track)} @() $counts $config
    Assert ((Test-TrackExcluded $loaded.Tracks.one) -and $loaded.Tracks.one.Track.path -eq $changed.path -and $loaded.Tracks.one.Stage -eq 'Failed' -and $loaded.Tracks.one.Reason -eq 'Source file is unavailable.') 'Exclusion survives an API path refresh while preserving the original failure evidence'
    Invoke-Processing @($loaded.Tracks.one) $loaded $config $counts
    Submit-ImportBatch @($loaded.Tracks.one) $loaded $config $counts
    Assert ($counts.Selected -eq 0 -and $counts.Submitted -eq 0 -and -not (Test-Path $config.Paths.Workspace)) 'Excluded records cannot reach copying, conversion or import submission'

    $blocked = New-TrackRecord $state.Tracks.one.Track 'iPod'; Set-TrackStage $blocked 'Failed'; $blocked.Import = Join-Path $config.AppleMusic.ImportFolder 'pending.m4a'
    $caught = $false
    try { Set-TrackExclusion $blocked $true } catch { $caught = $true }
    Assert ($caught -and -not (Test-TrackExcluded $blocked)) 'Outstanding handoffs retain their recovery and verification requirements'

    # The standalone submenu must work without scanning, connecting or requiring tools.
    & $module {
        function script:Assert-Configuration { throw 'Full configuration must not be required by the exclusion menu' }
        function script:Get-PlaylistSnapshot { throw 'The exclusion menu must not contact Navidrome' }
        function script:Get-ManagedIndex { throw 'The exclusion menu must not scan media' }
    }
    Set-Answers @('2','1','0')
    Invoke-MusicSync Exclusions $configPath 6>&1 | Out-Null
    $restored = Read-SyncState $config.Paths.StateFile $config
    Assert (-not (Test-TrackExcluded $restored.Tracks.one) -and (Test-TrackExcluded $restored.Tracks.two)) 'Submenu restores only selected exclusions while offline'
    Set-Answers @('3','0')
    Invoke-MusicSync Exclusions $configPath 6>&1 | Out-Null
    $restored = Read-SyncState $config.Paths.StateFile $config
    Assert (@($restored.Tracks.Values | Where-Object { Test-TrackExcluded $_ }).Count -eq 0) 'Restore all persists an empty exclusion list'
    Set-Answers @('1','A','0')
    Invoke-MusicSync Exclusions $configPath 6>&1 | Out-Null
    Assert (@((Read-SyncState $config.Paths.StateFile $config).Tracks.Values | Where-Object { Test-TrackExcluded $_ }).Count -eq 3) 'Submenu can add all saved failures'
    Set-Answers @()
    Invoke-MusicSync Exclusions $configPath 6>&1 | Out-Null
    $lock = Enter-SyncLock $config.Paths.StateFile; $lock.Dispose()
    Assert $true 'End of input exits and releases the state lock'
    $before = (Get-FileHash $config.Paths.StateFile).Hash
    Set-Answers @('')
    Select-TrackExclusions $state $config -Restore 6>&1 | Out-Null
    Assert ((Get-FileHash $config.Paths.StateFile).Hash -eq $before) 'Cancelling a selection leaves saved exclusions unchanged'

    # Run the real coordinator with one excluded source and no external services.
    $state.Tracks = @{one=$state.Tracks.one}; $state.LastSnapshot.Entries=@($state.Tracks.one.Track)
    Save-SyncState $state $config.Paths.StateFile
    & $module {
        param($track)
        $script:FixtureTrack = $track; $script:SourceReads = 0
        function script:Assert-Configuration { }
        function script:Get-PlaylistSnapshot { @{Name='iPod';Entries=@($script:FixtureTrack);ServerVersion='fixture';ApiVersion='fixture'} }
        function script:Get-ManagedIndex { @{Items=@();Warnings=@();Complete=$true} }
        function script:Resolve-SourcePath { $script:SourceReads++; throw 'Source offline' }
        function script:Request-FirstImportApproval { throw 'Excluded tracks must not request import approval' }
    } $state.Tracks.one.Track
    foreach ($command in @('Start','Sync','DryRun')) { Invoke-MusicSync $command $configPath 6>&1 | Out-Null }
    Assert ((& $module { $script:SourceReads }) -eq 0) 'Start, Sync and DryRun never inspect an excluded source'
    $saved = Read-SyncState $config.Paths.StateFile $config; Set-TrackExclusion $saved.Tracks.one $false; Save-SyncState $saved $config.Paths.StateFile
    $before = (Get-FileHash $config.Paths.StateFile).Hash
    Invoke-MusicSync DryRun $configPath 6>&1 | Out-Null
    Assert ((& $module { $script:SourceReads }) -eq 1) 'Restored tracks become eligible for inspection on the next run'
    Assert ((Get-FileHash $config.Paths.StateFile).Hash -eq $before) 'DryRun continues to leave saved state unchanged'
    Write-Host "PASS: $script:Assertions exclusion assertions" -ForegroundColor Green
} finally {
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
    if ($root.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path $root)) { Remove-Item -LiteralPath $root -Recurse -Force }
    Remove-Module MusicSync -ErrorAction SilentlyContinue
}
