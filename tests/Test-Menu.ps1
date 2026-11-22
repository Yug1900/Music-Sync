#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.Menu.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
function Invoke-MenuFixture([object[]] $Answers, [switch] $FailFirst, [switch] $ConfigExists) {
    $module = Get-Module MusicSync.Menu
    & $module {
        param($answers)
        $script:Answers = [Collections.Generic.Queue[object]]::new()
        foreach ($answer in $answers) { $script:Answers.Enqueue($answer) }
        function script:Read-MusicSyncInput($Prompt) {
            if (-not $script:Answers.Count) { return $null }
            $script:Answers.Dequeue()
        }
    } $Answers
    $calls = [Collections.Generic.List[object]]::new()
    $configPath = $(if ($ConfigExists) { Join-Path $PSScriptRoot '../Music-Sync.Config.example.json' } else { 'C:\fixture\missing-config.json' })
    $action = {
        param($request)
        $calls.Add($request.Clone())
        if ($FailFirst -and $calls.Count -eq 1) { throw 'Fixture action failed' }
    }.GetNewClosure()
    $transcript = Show-MusicSyncMenu -ConfigPath $configPath -ExecuteAction $action 6>&1 | Out-String
    @{ Calls = $calls; Transcript = $transcript }
}
try {
    $result = Invoke-MenuFixture @('0')
    Assert ($result.Calls.Count -eq 0) 'Opening/exiting menu performs no actions'
    Assert ($result.Transcript -match 'Start' -and $result.Transcript -match 'Create config' -and $result.Transcript -notmatch '\[2\]') 'Missing config offers create and Start but not edit'
    $result = Invoke-MenuFixture @('0') -ConfigExists
    Assert ($result.Transcript -match 'Edit config' -and $result.Transcript -notmatch '\[1\]|\[3\]') 'Existing config hides create and keeps advanced steps collapsed'
    Assert ($result.Transcript -match '\[D\] Check for duplicates') 'Duplicate check is available without opening advanced actions'
    $result = Invoke-MenuFixture @('D','0') -ConfigExists
    Assert ($result.Calls.Count -eq 1 -and $result.Calls[0].Command -eq 'CheckDuplicates' -and -not $result.Calls[0].ApproveFirstImport) 'Duplicate option dispatches only the separate read-only scan'
    Assert (@(Get-MusicSyncMenuOptions | Where-Object Command -eq 'CheckDuplicates').Count -eq 0) 'Duplicate check requires a configuration file'
    $result = Invoke-MenuFixture @('E','0') -ConfigExists
    Assert ($result.Calls.Count -eq 1 -and $result.Calls[0].Command -eq 'Exclusions') 'Excluded tracks submenu dispatches without enabling advanced actions'
    Assert (@(Get-MusicSyncMenuOptions | Where-Object Command -eq 'Exclusions').Count -eq 0) 'Exclusion management requires a configuration file'
    $result = Invoke-MenuFixture @('invalid','H','0')
    Assert ($result.Calls.Count -eq 0) 'Help and invalid choices perform no workflow actions'
    Assert ($result.Transcript -match 'MUSIC-SYNC GUIDE' -and $result.Transcript -match 'Choose one of') 'Help and invalid choice feedback'
    $result = Invoke-MenuFixture @('1','S','0')
    Assert (($result.Calls.Command -join ',') -eq 'Configure,Start') 'Create uses guided config and Start is one workflow action'
    $result = Invoke-MenuFixture @('S','2','A','3','4','5','6','8','0') -ConfigExists
    Assert (($result.Calls.Command -join ',') -eq 'Start,EditConfig,DryRun,Reconcile,Review,Sync,Setup') 'Advanced operations dispatch correctly'
    Assert ($result.Calls[6].InstallShortcut -and -not $result.Calls[0].InstallShortcut) 'Shortcut flag is scoped to shortcut choice'
    Assert (@($result.Calls | Where-Object ApproveFirstImport).Count -eq 0) 'Normal Sync never approves first import'
    $result = Invoke-MenuFixture @('A','7','','7','import','7','IMPORT','0') -ConfigExists
    Assert ($result.Calls.Count -eq 1 -and $result.Calls[0].Command -eq 'Sync' -and $result.Calls[0].ApproveFirstImport) 'Only exact explicit IMPORT approves a live import'
    $result = Invoke-MenuFixture @('9','C:\alternate\config.json','S','0')
    Assert ($result.Calls[0].ConfigPath -eq 'C:\alternate\config.json') 'Changed config path used by subsequent action'
    $result = Invoke-MenuFixture @('9','','S','0')
    Assert ($result.Calls[0].ConfigPath -eq 'C:\fixture\missing-config.json') 'Blank config path preserves current setting'
    $result = Invoke-MenuFixture @('S','S','0') -FailFirst
    Assert ($result.Calls.Count -eq 2 -and $result.Transcript -match 'Fixture action failed') 'Action error returns to menu for another choice'
    $result = Invoke-MenuFixture @()
    Assert ($result.Calls.Count -eq 0) 'End of input exits without a busy loop'
    $result = Invoke-MenuFixture @('V','S','V','S','0')
    Assert ($result.Calls[0].VerboseMode -and -not $result.Calls[1].VerboseMode) 'Menu V toggles diagnostics for subsequent actions without running a workflow itself'
    Assert ($result.Transcript -match 'Verbose: ON' -and $result.Transcript -match 'Verbose: OFF') 'Menu shows current diagnostics state'

    # Smoke-test the real entry script with redirected native stdin, without config or live actions.
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Process -Id $PID).Path
    $info.UseShellExecute = $false; $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot '../Music-Sync.ps1'),'-ConfigPath','C:\does-not-exist\config.json')) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.WriteLine('H'); $process.StandardInput.WriteLine('0'); $process.StandardInput.Close()
        if (-not $process.WaitForExit(15000)) { $process.Kill($true); throw 'Default entry menu failed to exit.' }
        $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
        Assert ($process.ExitCode -eq 0) "Real menu exits successfully without configuration: $errors"
        Assert ($output -match 'MUSIC-SYNC GUIDE' -and $output -match 'Choose an option') 'No-command entry opens menu and Help works'
    } finally { $process.Dispose() }

    $testDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../.test-work/menu-' + [Guid]::NewGuid().ToString('N'))))
    $testConfig = Join-Path $testDirectory 'Music-Sync.Config.json'
    try {
        $info.ArgumentList[$info.ArgumentList.Count - 1] = $testConfig
        $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
        try {
            [void]$process.Start()
            $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
            # Close during guided setup: template is created, no secrets or live actions supplied.
            $process.StandardInput.WriteLine('S'); $process.StandardInput.Close()
            if (-not $process.WaitForExit(20000)) { $process.Kill($true); throw 'Menu setup smoke test timed out.' }
            $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
            Assert ($process.ExitCode -eq 0 -and (Test-Path -LiteralPath $testConfig)) "Menu dispatch uses the real setup script path: $output $errors"
            Assert ($output -match 'Setup cancelled' -and $output -match 'Edit config' -and $output -notmatch '\[1\] Create config[\s\S]*\[1\] Create config') 'Cancelled wizard returns to a refreshed menu with the newly created config'
        } finally { $process.Dispose() }
    } finally {
        $allowedRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
        if ($testDirectory.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $testDirectory)) {
            Remove-Item -LiteralPath $testDirectory -Recurse -Force
        }
    }
    Write-Host "PASS: $script:Assertions menu assertions" -ForegroundColor Green
} finally { Remove-Module MusicSync.Menu -ErrorAction SilentlyContinue }
