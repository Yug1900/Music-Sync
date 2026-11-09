#Requires -Version 7.0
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
function New-ItemFixture([string] $Path, [double] $Duration = 100, [string] $Artist = 'Artist', [string] $Album = 'Album', [string] $Title = 'Song', [string] $Track = '1', [string] $Disc = '1') {
    @{ Path = $Path; Duration = $Duration; Tags = @{ artist = $Artist; album = $Album; title = $Title; track = $Track; disc = $Disc } }
}
$root = Get-FullPath (Join-Path $PSScriptRoot ('../.test-work/duplicates-' + [Guid]::NewGuid().ToString('N')))
$config = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
$config.AppleMusic.MediaFolder = Join-Path $root 'media'
$config.AppleMusic.ImportFolder = Join-Path $root 'media/import'
$config.Paths.Reports = Join-Path $root 'reports'
$config.Paths.Workspace = Join-Path $root 'unused-work'
$config.Paths.StateFile = Join-Path $root 'state/state.json'
$config.Source.Root = Join-Path $root 'offline-source'
# None of these main-workflow settings should prevent the independent scan.
$config.Navidrome.Url = ''; $config.Navidrome.Username = ''; $config.Navidrome.Password = ''
$config.PlaylistName = ''; $config.Tools.FFmpeg = 'missing-ffmpeg-for-sync.exe'
$module = Get-Module MusicSync
try {
    Write-Host 'Duplicate matching rules'
    $one = New-ItemFixture 'C:\01 Song.m4a'
    $two = New-ItemFixture 'C:\01 Song 1.mp3' 102 ' artist ' ' Album ' ' song ' '01/12' '01/02'
    $result = Get-DuplicateGroups @($one,$two) $config
    Assert ($result.Groups.Count -eq 1 -and $result.Groups[0].Files.Count -eq 2 -and $result.Groups[0].MatchingPairs.Count -eq 1) 'Normalized metadata, number fractions and duration tolerance boundary match across formats'
    $two.Duration = 102.001
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Different-duration recordings are excluded'
    $two.Duration = 100; $two.Tags.album = 'Other album'
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Different albums stay separate'
    $two.Tags.album = 'Album'; $two.Tags.artist = 'Cover artist'
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Same-title covers stay separate'
    $two.Tags.artist = 'Artist'; $two.Tags.track = '2'
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Conflicting track numbers stay separate'
    $two.Tags.track = '1'; $two.Tags.disc = '2'
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Conflicting disc numbers stay separate'
    $two.Tags.disc = '1'; $two.Path = 'C:\02 Song.m4a'
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Conflicting filename numbering stays separate'
    $two.Path = 'C:\Song copy.m4a'; $two.Tags.Remove('track'); $two.Tags.Remove('disc')
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 1) 'Missing optional numbering does not hide a potential duplicate'
    $one.Tags.artist = 'Artist; Guest'; $two.Tags.artist = 'artist, guest'
    $one.Tags.title = "Caf$([char]0xE9)  Song"; $two.Tags.title = "cafe$([char]0x301) song"
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 1) 'Artist separators, Unicode and whitespace use existing matching rules'
    $config.Matching.IgnoreCase = $false
    Assert ((Get-DuplicateGroups @($one,$two) $config).Groups.Count -eq 0) 'Configured case-sensitive matching is honored'
    $config.Matching.IgnoreCase = $true
    $two.Tags.title = ''
    $result = Get-DuplicateGroups @($one,$two) $config
    Assert ($result.Groups.Count -eq 0 -and $result.Skipped.Count -eq 1) 'Insufficient metadata is reported as skipped'
    $result = Get-DuplicateGroups @((New-ItemFixture 'C:\a.m4a' 100),(New-ItemFixture 'C:\b.m4a' 102),(New-ItemFixture 'C:\c.m4a' 104)) $config
    Assert ($result.Groups.Count -eq 1 -and $result.Groups[0].Files.Count -eq 3 -and $result.Groups[0].MatchingPairs.Count -eq 2) 'Duration chains retain exactly the matching pairs without claiming all files match each other'
    Assert ((Get-DuplicateGroups @() $config).Groups.Count -eq 0) 'Empty library has no duplicate groups'

    Write-Host 'Independent command and real audio scan'
    [void][IO.Directory]::CreateDirectory($config.AppleMusic.ImportFolder)
    [void][IO.Directory]::CreateDirectory((Split-Path $config.Paths.StateFile))
    Set-Content -LiteralPath $config.Paths.StateFile -Value 'intentionally corrupt: must not be read'
    Set-Content -LiteralPath ($config.Paths.StateFile + '.bak') -Value 'backup sentinel'
    Set-Content -LiteralPath ($config.Paths.StateFile + '.lock') -Value 'lock sentinel'
    $file = Join-Path $config.AppleMusic.MediaFolder '01 Song.m4a'
    $ffmpeg = (Get-Command ffmpeg.exe -CommandType Application).Source
    $audio = Invoke-Tool $ffmpeg @('-v','error','-f','lavfi','-i','sine=frequency=440:duration=0.3','-c:a','alac','-metadata','artist=Artist','-metadata','album=Album','-metadata','title=Song','-metadata','track=1',$file)
    Assert ($audio.ExitCode -eq 0) 'Real ALAC fixture generated'
    Copy-Item -LiteralPath $file -Destination (Join-Path $config.AppleMusic.MediaFolder '01 Song copy.m4a')
    Copy-Item -LiteralPath $file -Destination (Join-Path $config.AppleMusic.ImportFolder 'pending.m4a')
    $configPath = Join-Path $root 'config.json'
    Write-PrivateJson $configPath $config
    $before = @(Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object { @{ Path = $_.FullName; Hash = (Get-FileHash -LiteralPath $_.FullName).Hash } })
    & $module {
        function script:Get-PlaylistSnapshot { throw 'Must not contact Navidrome' }
        function script:Assert-Configuration { throw 'Must not validate sync requirements' }
        function script:Read-SyncState { throw 'Must not read sync state' }
        function script:Enter-SyncLock { throw 'Must not acquire sync lock' }
        function script:Start-AppleMusic { throw 'Must not launch Apple Music' }
        function script:Invoke-Processing { throw 'Must not copy or convert audio' }
        function script:Remove-OwnedArtifacts { throw 'Must not clean sync artifacts' }
    }
    $transcript = Invoke-MusicSync -Command CheckDuplicates -ConfigPath $configPath 6>&1 | Out-String
    $reports = @(Get-ChildItem -LiteralPath $config.Paths.Reports -File)
    Assert ($reports.Count -eq 2 -and @($reports | Where-Object Name -like 'MusicSync-Duplicates-*').Count -eq 2) 'Separate text and JSON duplicate reports are written'
    $report = Get-Content -LiteralPath ($reports | Where-Object Extension -eq '.json').FullName -Raw | ConvertFrom-Json -AsHashtable
    Assert ($report.Command -eq 'CheckDuplicates' -and $report.Complete -and $report.FilesScanned -eq 2 -and $report.GroupCount -eq 1 -and $report.FilesInGroups -eq 2 -and $report.MatchingPairCount -eq 1) 'Real command scans only managed audio, excluding pending imports'
    Assert ($transcript -match 'potential duplicate groups: 1' -and $transcript -match 'Text report:' -and $transcript -match 'JSON report:') 'Console exposes summary and both report paths'
    $text = Get-Content -LiteralPath ($reports | Where-Object Extension -eq '.txt').FullName -Raw
    Assert ($text.Contains($file) -and $text -match 'Potential pair:') 'Text report retains full paths and matching-pair evidence'
    foreach ($item in $before) { Assert ((Get-FileHash -LiteralPath $item.Path).Hash -ceq $item.Hash) "Scan leaves original bytes unchanged: $($item.Path)" }
    Assert (-not (Test-Path -LiteralPath $config.Source.Root) -and -not (Test-Path -LiteralPath $config.Paths.Workspace)) 'Offline source and workspace are neither required nor created'

    # Exercise the real entry script in a clean process, including command validation.
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Process -Id $PID).Path; $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot '../Music-Sync.ps1'),'CheckDuplicates','-ConfigPath',$configPath)) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(20000)) { $process.Kill($true); throw 'Duplicate command smoke test timed out.' }
        $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
        Assert ($process.ExitCode -eq 0 -and $output -match 'potential duplicate groups: 1') "Real standalone entry command succeeds: $output $errors"
    } finally { $process.Dispose() }

    Set-Content -LiteralPath (Join-Path $config.AppleMusic.MediaFolder 'broken.m4a') -Value 'not audio'
    $reportNames = @(Get-ChildItem -LiteralPath $config.Paths.Reports -Filter '*.json' | ForEach-Object Name)
    $transcript = Invoke-MusicSync -Command CheckDuplicates -ConfigPath $configPath 6>&1 | Out-String
    $newReport = Get-ChildItem -LiteralPath $config.Paths.Reports -Filter '*.json' | Where-Object Name -notin $reportNames
    $report = Get-Content -LiteralPath $newReport.FullName -Raw | ConvertFrom-Json -AsHashtable
    Assert (-not $report.Complete -and $report.Warnings.Count -eq 1 -and $report.GroupCount -eq 1 -and $transcript -match 'INCOMPLETE') 'Unreadable audio yields an explicitly incomplete report while preserving discovered duplicates'
    $config.Paths.Reports = Join-Path $config.AppleMusic.MediaFolder 'unsafe-reports'
    Assert-Throws { Assert-DuplicateScanConfiguration $config } '*non-overlapping*'
    $config.Paths.Reports = Join-Path $root 'reports'
    $config.Matching.DurationToleranceSeconds = -1
    Assert-Throws { Assert-DuplicateScanConfiguration $config } '*tolerance*'
    $config.Matching.DurationToleranceSeconds = 2
    & $module { function script:Get-ManagedIndex { throw 'fixture enumeration denied' } }
    Assert-Throws { Invoke-MusicSync -Command CheckDuplicates -ConfigPath $configPath 6>&1 | Out-Null } '*fixture enumeration denied*'
    Assert (@(Get-ChildItem -LiteralPath $config.Paths.Reports -Filter '*.txt' | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'Scan stopped: fixture enumeration denied' }).Count -eq 1) 'Fatal scan failure still writes a clearly incomplete report'
    Write-Host "PASS: $script:Assertions duplicate-check assertions" -ForegroundColor Green
} finally {
    if (Test-WithinPath $root (Join-Path $PSScriptRoot '../.test-work')) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Module MusicSync -ErrorAction SilentlyContinue
}
