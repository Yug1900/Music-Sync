#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.Menu.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
function Invoke-MenuFixture([object[]] $Answers, [switch] $FailFirst) {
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
    $action = {
        param($request)
        $calls.Add($request.Clone())
        if ($FailFirst -and $calls.Count -eq 1) { throw 'Fixture action failed' }
    }.GetNewClosure()
    $transcript = Show-MusicSyncMenu -ConfigPath 'C:\fixture\config.ps1' -ExecuteAction $action 6>&1 | Out-String
    @{ Calls = $calls; Transcript = $transcript }
}
try {
    $result = Invoke-MenuFixture @('0')
    Assert ($result.Calls.Count -eq 0) 'Opening/exiting menu performs no actions'
    Assert ($result.Transcript -match 'Preview missing tracks' -and $result.Transcript -match 'copies|copying' -and $result.Transcript -match 'configuration') 'Descriptions appear before selection'
    $result = Invoke-MenuFixture @('invalid','H','0')
    Assert ($result.Calls.Count -eq 0) 'Help and invalid choices perform no workflow actions'
    Assert ($result.Transcript -match 'MUSIC-SYNC GUIDE' -and $result.Transcript -match 'Choose one of') 'Help and invalid choice feedback'
    $result = Invoke-MenuFixture @('1','2','3','4','5','6','8','0')
    Assert (($result.Calls.Command -join ',') -eq 'Setup,EditConfig,DryRun,Reconcile,Review,Sync,Setup') 'All operations dispatch correctly'
    Assert ($result.Calls[6].InstallShortcut -and -not $result.Calls[0].InstallShortcut) 'Shortcut flag is scoped to shortcut choice'
    Assert (@($result.Calls | Where-Object ApproveFirstImport).Count -eq 0) 'Normal Sync never approves first import'
    $result = Invoke-MenuFixture @('7','','7','import','7','IMPORT','0')
    Assert ($result.Calls.Count -eq 1 -and $result.Calls[0].Command -eq 'Sync' -and $result.Calls[0].ApproveFirstImport) 'Only exact explicit IMPORT approves a live import'
    $result = Invoke-MenuFixture @('9','C:\alternate\config.ps1','3','0')
    Assert ($result.Calls[0].ConfigPath -eq 'C:\alternate\config.ps1') 'Changed config path used by subsequent action'
    $result = Invoke-MenuFixture @('9','','3','0')
    Assert ($result.Calls[0].ConfigPath -eq 'C:\fixture\config.ps1') 'Blank config path preserves current setting'
    $result = Invoke-MenuFixture @('3','4','0') -FailFirst
    Assert ($result.Calls.Count -eq 2 -and $result.Transcript -match 'Fixture action failed') 'Action error returns to menu for another choice'
    $result = Invoke-MenuFixture @()
    Assert ($result.Calls.Count -eq 0) 'End of input exits without a busy loop'

    # Smoke-test the real entry script with redirected native stdin, without config or live actions.
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Process -Id $PID).Path
    $info.UseShellExecute = $false; $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot '../Music-Sync.ps1'),'-ConfigPath','C:\does-not-exist\config.ps1')) { [void]$info.ArgumentList.Add($arg) }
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
    $testConfig = Join-Path $testDirectory 'Music-Sync.Config.ps1'
    try {
        $info.ArgumentList[$info.ArgumentList.Count - 1] = $testConfig
        $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
        try {
            [void]$process.Start()
            $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
            $process.StandardInput.WriteLine('1'); $process.StandardInput.WriteLine('0'); $process.StandardInput.Close()
            if (-not $process.WaitForExit(20000)) { $process.Kill($true); throw 'Menu setup smoke test timed out.' }
            $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
            Assert ($process.ExitCode -eq 0 -and (Test-Path -LiteralPath $testConfig)) "Menu dispatch uses the real setup script path: $output $errors"
            Assert ($output -notmatch 'Action stopped:') 'Setup completes and returns to menu'
        } finally { $process.Dispose() }
    } finally {
        $allowedRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
        if ($testDirectory.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $testDirectory)) {
            Remove-Item -LiteralPath $testDirectory -Recurse -Force
        }
    }
    Write-Host "PASS: $script:Assertions menu assertions" -ForegroundColor Green
} finally { Remove-Module MusicSync.Menu -ErrorAction SilentlyContinue }
