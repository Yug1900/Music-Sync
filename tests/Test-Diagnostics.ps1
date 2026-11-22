#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../.test-work/diagnostics-' + [Guid]::NewGuid().ToString('N'))))
$config = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
$config.Navidrome.Url = 'https://fixture.invalid'; $config.Navidrome.Username = 'fixture-user'; $config.Navidrome.Password = 'password / "secret"'
$config.PlaylistName = 'iPod'; $config.Source.Root = Join-Path $root 'source'; $config.Source.ApiPathPrefix = '/music/'
$config.Paths.Reports = Join-Path $root 'reports'; $config.Paths.StateFile = Join-Path $root 'state/state.json'; $config.Paths.Workspace = Join-Path $root 'work'
$config.AppleMusic.MediaFolder = Join-Path $root 'media'; $config.AppleMusic.ImportFolder = Join-Path $root 'media/import'
$module = Get-Module MusicSync
try {
    Set-MusicSyncDiagnostics -Enabled $false -Config $config
    $silent = @(Write-SyncDiagnostic 'must not appear' 4>&1)
    Assert ($silent.Count -eq 0) 'Diagnostics are quiet by default'
    Set-MusicSyncDiagnostics -Enabled $true -Config $config
    $encoded = [Uri]::EscapeDataString($config.Navidrome.Password)
    $serializedSecret = ConvertTo-Json -InputObject $config.Navidrome.Password -Compress
    $jsonSecret = $serializedSecret.Substring(1, $serializedSecret.Length - 2)
    $records = @(Write-SyncDiagnostic "secret=$($config.Navidrome.Password); encoded=$encoded; json=$jsonSecret; user=fixture-user" 4>&1)
    $text = $records | Out-String
    Assert ($records.Count -eq 1 -and $records[0] -is [Management.Automation.VerboseRecord]) 'Diagnostics use standard PowerShell verbose stream'
    Assert ($text -match '\[\+\d+\.\d{3}s\]') 'Diagnostic events include elapsed time'
    Assert (-not $text.Contains($config.Navidrome.Password) -and -not $text.Contains($encoded) -and -not $text.Contains($jsonSecret) -and -not $text.Contains('fixture-user')) 'Raw/encoded credentials are redacted'
    $caught = ''
    $trace = & {
        try { [void](Resolve-SourcePath 'Artist/01.flac' $config) } catch { $script:mappingError = $_.Exception.Message }
    } 4>&1 | Out-String
    Assert ($script:mappingError -match 'prefix' -and $trace -match "API path='Artist/01.flac'" -and $trace -match "prefix='/music/'") 'Mapping failure includes actual evidence in verbose output'
    $config.Source.ApiPathPrefix = ''
    $mapped = & { Resolve-SourcePath 'Artist/01.flac' $config } 4>&1
    Assert (@($mapped | Where-Object { $_ -is [string] -and $_ -like '*Artist*01.flac' }).Count -eq 1) 'Verbose stream does not corrupt the path return value'

    & $module {
        $script:AuthBodies = [Collections.Generic.List[object]]::new()
        function script:Invoke-RestMethod {
            param($Method,$Uri,$Body,$TimeoutSec,$MaximumRedirection,$Verbose,$Debug)
            $script:AuthBodies.Add($Body.Clone())
            @{'subsonic-response'=@{status='ok';version='1.16.1'}}
        }
    }
    $apiRecords = & { [void](Invoke-Navidrome 'ping' $config) } 4>&1
    $apiTrace = $apiRecords | Out-String
    $body = & $module { $script:AuthBodies[0] }
    Assert ($apiTrace -match '\[api\] POST ping' -and $apiTrace -match 'succeeded in') 'API stages and timing are reported'
    Assert (-not $apiTrace.Contains($body.t) -and -not $apiTrace.Contains($body.s) -and -not $apiTrace.Contains($config.Navidrome.Password)) 'Authentication token, salt and password are never traced'
    & $module {
        param($message)
        $script:FixtureFailureMessage = $message
        function script:Invoke-RestMethod { throw $script:FixtureFailureMessage }
    } $config.Navidrome.Password
    $failureTrace = & { try { [void](Invoke-Navidrome 'ping' $config) } catch { Write-Output $_.Exception.Message } } 4>&1 | Out-String
    Assert ($failureTrace -match 'exception=' -and $failureTrace -match 'details suppressed' -and -not $failureTrace.Contains($config.Navidrome.Password)) 'API failure diagnostics retain safe exception context and suppress reflected credentials'

    # A repeated failure is compact on screen, but every path stays in both report files.
    $state = New-SyncState $config
    foreach ($number in 1..12) {
        $track = @{id="track$number";artist='Artist';album='Album';title="Song $number";path="Artist/$number.flac";duration=1;track=$number;discNumber=1}
        $record = New-TrackRecord $track 'iPod'; Set-TrackStage $record 'Failed' 'API path does not match configured prefix.'
        $state.Tracks[$track.id] = $record
    }
    $state.Tracks.track1.Track.title = $config.Navidrome.Password
    $state.LastSnapshot = @{ Entries = @($state.Tracks.Values | ForEach-Object Track) }
    $counts = @{ Warnings = @(); Cleanup = 'Not attempted' }
    Set-MusicSyncDiagnostics -Enabled $false -Config $config
    $summary = Write-RunReport 'DryRun' $state $config $counts 6>&1 | Out-String
    Assert ($summary -match 'Status: Failed' -and $summary -match 'Success\s+0\s+Failed\s+12' -and $summary -match 'Needs review\s+0\s+Pending\s+0') 'Readable results count failed source checks even without processing counters'
    Assert ($summary -match '12 track\(s\)' -and $summary -match '7 more track details') 'Normal summary groups repeated failures and limits track rows'
    Assert (([regex]::Matches($summary,'\[Failed\]')).Count -eq 5) 'Console shows at most five track details'
    Assert ($summary -match 'Example Navidrome path:' -and $summary -match 'Check Source.ApiPathPrefix') 'Mapping summary points to a real API path and the setting to check'
    $report = Get-ChildItem -LiteralPath $config.Paths.Reports -Filter '*.json' | Select-Object -First 1 | Get-Content -Raw | ConvertFrom-Json -AsHashtable
    Assert ($report.Tracks.Count -eq 12 -and $report.Tracks[0].Contains('ApiPath') -and $report.Contains('SourceMapping')) 'Machine-readable report retains every failed track and mapping evidence'
    Assert ($report.Result.Status -eq 'Failed' -and $report.Result.Failed -eq 12) 'Saved result matches the readable console stats'
    Assert (@($report.Tracks | Where-Object Title -eq '[REDACTED]').Count -eq 1) 'Redaction of quoted strings preserves valid JSON structure'
    $full = Get-ChildItem -LiteralPath $config.Paths.Reports -Filter '*.txt' | Select-Object -First 1 | Get-Content -Raw
    Assert (([regex]::Matches($full,'\[Failed\]')).Count -eq 12 -and $full -match 'API path:') 'Text report retains full details in normal mode'
    Set-MusicSyncDiagnostics -Enabled $true -Config $config
    $expanded = Write-RunReport 'DryRun' $state $config $counts 6>&1 | Out-String
    Assert (([regex]::Matches($expanded,'\[Failed\]')).Count -eq 12) 'Verbose console can show all per-track results'

    Set-TrackStage $state.Tracks.track1 'Confirmed'
    Set-TrackStage $state.Tracks.track2 'Unresolved'
    Set-TrackStage $state.Tracks.track3 'Ambiguous'
    $state.LastSnapshot.Entries = @($state.Tracks.track1.Track, $state.Tracks.track1.Track, $state.Tracks.track2.Track, $state.Tracks.track3.Track)
    $result = Get-RunResult 'Start' $state
    Assert ($result.Status -eq 'Needs attention' -and $result.Total -eq 3 -and $result.Success -eq 1 -and $result.Failed -eq 0 -and $result.NeedsReview -eq 1 -and $result.Pending -eq 1) 'Partial results count each current-playlist track once and exclude historical failures'
    $state.LastSnapshot.Entries = @($state.Tracks.track1.Track)
    Assert ((Get-RunResult 'Sync' $state).Status -eq 'Success') 'Already confirmed music yields success without a new submission'
    Assert ((Get-RunResult 'Sync' $state 'Verification stopped').Status -eq 'Failed') 'A fatal run cannot report success even when all track records are confirmed'
    Assert ((Get-RunResult 'Start' (New-SyncState $config) 'Snapshot unavailable').Total -eq 0) 'Failure before a snapshot reports zero known tracks'

    # Verify explicit diagnostics reach a real thread-job conversion and remain stream-separated.
    $config.Source.Root = Join-Path $root 'source'; $config.Processing.ReserveGiB = 0
    [void][IO.Directory]::CreateDirectory($config.Source.Root)
    $source = Join-Path $config.Source.Root 'test.flac'
    $audio = Invoke-Tool $config.Tools.FFmpeg @('-hide_banner','-v','error','-y','-f','lavfi','-i','sine=duration=0.2','-c:a','flac','-sample_fmt','s16',$source)
    Assert ($audio.ExitCode -eq 0) 'Generated real FLAC diagnostic fixture'
    $state = New-SyncState $config
    $record = New-TrackRecord @{id='worker';artist='';album='';title='';path='test.flac';duration=0.2;track=0;discNumber=0} 'iPod'
    $record.Source = $source; $state.Tracks.worker = $record
    $workerCounts = @{ Selected=0;CopiesCompleted=0;CopiesReused=0;CopiesFailed=0;TranscodesCompleted=0;TranscodesReused=0;TranscodesFailed=0;TranscodesSkipped=0 }
    $workerTrace = & { Invoke-Processing @($record) $state $config $workerCounts } 4>&1 6>&1 | Out-String
    Assert ($record.Stage -eq 'TranscodeComplete' -and $workerCounts.TranscodesCompleted -eq 1) 'Verbose worker output does not break structured conversion results'
    Assert ($workerTrace -match '\[transcode\] Source=' -and $workerTrace -match '\[copy worker\]') 'Worker and verified-copy diagnostics reach the parent console'

    # Real entry point supports -Verbose before configuration exists, plus menu V.
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Process -Id $PID).Path
    $info.UseShellExecute = $false; $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot '../Music-Sync.ps1'),'-Verbose','-ConfigPath',(Join-Path $root 'missing.json'))) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.WriteLine('0'); $process.StandardInput.Close()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true); throw 'Verbose entry-point test timed out.' }
        $text = $stdout.GetAwaiter().GetResult(); $errorText = $stderr.GetAwaiter().GetResult()
        Assert ($process.ExitCode -eq 0 -and $text -match 'Verbose: ON') "Entry -Verbose enables menu diagnostics without starting work: $errorText"
    } finally { $process.Dispose() }
    $configPath = Join-Path $root 'partial.json'
    $config.PlaylistName = '' # Fails configuration before any network request or import.
    Write-PrivateJson $configPath $config
    $info.ArgumentList.Clear()
    foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot '../Music-Sync.ps1'),'DryRun','-Verbose','-ConfigPath',$configPath)) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    try {
        [void]$process.Start(); $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true); throw 'Verbose command test timed out.' }
        $text = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        Assert ($process.ExitCode -eq 1 -and $text -match '\[config\] Loaded protected JSON' -and $text -match '\[preflight\]') 'Direct command -Verbose propagates through module boundaries'
        Assert (-not $text.Contains($config.Navidrome.Password) -and -not $text.Contains($encoded) -and -not $text.Contains($body.t)) 'Real CLI error diagnostics do not expose credentials'
    } finally { $process.Dispose() }
    Write-Host "PASS: $script:Assertions diagnostic assertions" -ForegroundColor Green
} finally {
    Set-MusicSyncDiagnostics -Enabled $false
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
    if ($root.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force }
    Remove-Module MusicSync -ErrorAction SilentlyContinue
}
