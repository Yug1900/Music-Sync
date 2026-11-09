#Requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.Setup.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.Settings.psm1') -Force
$script:Assertions=0
function Assert($Condition,[string]$Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }; $script:Assertions++
}
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../.test-work/settings-'+[Guid]::NewGuid().ToString('N'))))
$path=Join-Path $root 'Music-Sync.Config.json'
$entry=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../Music-Sync.ps1'))
function Run-Editor([object[]]$Answers) {
    & (Get-Module MusicSync.Settings) {
        param($answers)
        $script:Answers=[Collections.Generic.Queue[object]]::new()
        foreach($answer in $answers) {$script:Answers.Enqueue($answer)}
        $script:SecretInputs=0
        function script:Read-SettingsInput($Prompt,[switch]$Secret) {
            if ($Secret) {$script:SecretInputs++}
            if (-not $script:Answers.Count) {return $null}
            $script:Answers.Dequeue()
        }
    } $Answers
    Show-MusicSyncSettings $path 6>&1 | Out-String
}
try {
    Initialize-MusicSync -ConfigPath $path -ScriptPath $entry -Quiet
    Save-SetupChanges $path @{'Navidrome.Password'='hidden-password';'Source.ApiPathPrefix'='/music/'}
    $fields=Get-SettingsFields
    $template=Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw | ConvertFrom-Json -AsHashtable
    $keys=@(foreach($key in $template.Keys) {
        if($key -eq '_help'){continue}
        if($template[$key] -is [Collections.IDictionary]) {foreach($child in $template[$key].Keys) {"$key.$child"}}
        else {$key}
    })
    Assert (@($keys | Where-Object {$_ -notin $fields.Key}).Count -eq 0) 'Every supported config option is editable inside the app'
    $screen=Run-Editor @('0')
    Assert ($screen -match 'Essentials' -and $screen -match '\[A\] Advanced' -and $screen -notmatch 'Transcode workers') 'Essentials are shown first; advanced fields stay out of the main view'
    Assert ($screen -notmatch 'hidden-password' -and $screen -match '<hidden; set>') 'Password values are never displayed'
    $hash=(Get-FileHash -LiteralPath $path).Hash
    $screen=Run-Editor @('4','Discarded playlist','D')
    Assert ((Get-FileHash -LiteralPath $path).Hash -ceq $hash) 'Discard leaves the JSON file untouched'
    $screen=Run-Editor @('4','Saved playlist','6','/clear','A','4','120','240','18','4','S')
    $config=Read-Configuration $path
    Assert ($config.PlaylistName -eq 'Saved playlist' -and $config.Source.ApiPathPrefix -eq '') 'Essential edits and clearing an optional prefix are saved'
    Assert ($config.AppleMusic.WaitSeconds -eq 240 -and $config.Processing.TranscodeWorkers -eq 4) 'Advanced values are saved as numbers across tab changes'
    Assert ($screen -match 'Enter 180' -and $screen -match 'unsaved change') 'Invalid values are rejected without losing other pending edits'
    $screen=Run-Editor @('3','','S')
    Assert ((Read-Configuration $path).Navidrome.Password -ceq 'hidden-password') 'Blank password keeps the current credential'
    Assert ((& (Get-Module MusicSync.Settings) {$script:SecretInputs}) -eq 1) 'Password edit requests hidden input'
    $screen=Run-Editor @('3','new-secret','9','n','0','c','0','y')
    $config=Read-Configuration $path
    Assert ($config.Navidrome.Password -eq 'new-secret' -and $config.AppleMusic.CopySettingConfirmed -is [bool] -and -not $config.AppleMusic.CopySettingConfirmed) 'Back can stay in editor or save typed credential/boolean edits'
    Assert ($screen -notmatch 'new-secret|hidden-password') 'New and old passwords stay hidden while editing'
    $before=(Get-FileHash -LiteralPath $path).Hash
    $screen=Run-Editor @('4','never saved') # EOF with dirty state
    Assert ((Get-FileHash -LiteralPath $path).Hash -ceq $before) 'Closed input discards unsaved changes'
    foreach($case in @(
        @{Key='Navidrome.Url';Value='https://user:password@music.invalid';Action='Invalid'},
        @{Key='Source.Root';Value='M:';Action='Invalid'},
        @{Key='Source.Root';Value='M:\';Action='Set'},
        @{Key='Matching.DurationToleranceSeconds';Value='NaN';Action='Invalid'},
        @{Key='Processing.TranscodeWorkers';Value='2.5';Action='Invalid'},
        @{Key='Matching.IgnoreCase';Value='false';Action='Set'},
        @{Key='Matching.UnicodeNormalization';Value='formc';Action='Set'},
        @{Key='Navidrome.Username';Value='/clear';Action='Invalid'}
    )) {
        $field=$fields | Where-Object Key -eq $case.Key
        Assert ((Convert-SettingsInput $field $case.Value).Action -eq $case.Action) "Validate $($case.Key) input"
    }
    Assert-PrivateAcl $path
    Assert ((Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)._help.Count -gt 0) 'JSON examples remain and protected permissions are preserved'
    & (Get-Module MusicSync.Settings) {
        param($configPath)
        $script:TestConfigPath=$configPath
        $script:TestStep=0
        function script:Read-SettingsInput($Prompt,[switch]$Secret) {
            $script:TestStep++
            switch($script:TestStep) {
                1 {'4'}
                2 {'stale value'}
                3 {Save-SetupChanges $script:TestConfigPath @{'PlaylistName'='externally changed'}; 'S'}
            }
        }
    } $path
    $caught=''
    try {Show-MusicSyncSettings $path 6>&1 | Out-Null} catch {$caught=$_.Exception.Message}
    Assert ($caught -match 'changed outside' -and (Read-Configuration $path).PlaylistName -eq 'externally changed') 'External config changes are preserved instead of overwritten by stale edits'
    # Real menu dispatch must open the terminal editor, with no external editor process.
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=(Get-Process -Id $PID).Path
    $info.UseShellExecute=$false;$info.RedirectStandardInput=$true;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach($arg in @('-NoProfile','-File',$entry,'-ConfigPath',$path)){[void]$info.ArgumentList.Add($arg)}
    $process=[Diagnostics.Process]::new();$process.StartInfo=$info
    try {
        [void]$process.Start();$out=$process.StandardOutput.ReadToEndAsync();$err=$process.StandardError.ReadToEndAsync()
        foreach($line in @('2','A','E','0','0')){$process.StandardInput.WriteLine($line)};$process.StandardInput.Close()
        if(-not $process.WaitForExit(15000)){$process.Kill($true);throw 'Settings smoke test timed out'}
        $text=$out.GetAwaiter().GetResult()+$err.GetAwaiter().GetResult()
        Assert ($process.ExitCode -eq 0 -and $text -match 'Transcode workers' -and $text -notmatch 'Action stopped') 'Real menu opens both in-app settings tabs'
        Assert ($text -notmatch 'new-secret') 'Real entry point does not print the saved password'
    } finally {$process.Dispose()}
    Write-Host "PASS: $script:Assertions settings assertions" -ForegroundColor Green
} finally {
    $allowed=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\')+'\'
    if($root.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $root)){Remove-Item -LiteralPath $root -Recurse -Force}
    Remove-Module MusicSync.Settings,MusicSync.Setup,MusicSync -ErrorAction SilentlyContinue
}
