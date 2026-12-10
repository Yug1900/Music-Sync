#Requires -Version 7.0

<#
.SYNOPSIS
Interactively prepare a Navidrome playlist for Apple Music and manual iPod sync.
.DESCRIPTION
With no command, open a terminal menu explaining every available action.
Use Help for the workflow guide, or specify a command to run it directly.
Start creates/completes configuration and advances through matching, review and import.
.PARAMETER Command
Menu (default), Start (guided workflow), Help, Setup, Configure (guided configuration), EditConfig (settings editor), DryRun, Reconcile, Review,
Sync, Exclusions (saved skip list), or CheckDuplicates (standalone read-only Apple Music scan).
.PARAMETER ConfigPath
Account-restricted JSON configuration. Editable with examples in its _help section.
.PARAMETER ApproveFirstImport
Explicitly approve the first live import. Use with Sync or Start.
.PARAMETER Unattended
Run a prompt-free Sync and emit structured status events.
.PARAMETER InstallShortcut
Install the desktop shortcut. Use with the Setup command only.
.PARAMETER Pause
Wait for Enter before closing after a direct command.
.EXAMPLE
./Music-Sync.ps1
Open the interactive menu; no workflow action starts until selected.
.EXAMPLE
./Music-Sync.ps1 Help
Explain setup, operations, recovery and direct command equivalents.
.EXAMPLE
./Music-Sync.ps1 DryRun
Preview processing without submitting audio or changing the manifest.
.EXAMPLE
./Music-Sync.ps1 DryRun -Verbose
Show detailed stage, path, matching and timing diagnostics without importing.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Menu', 'Start', 'Help', 'Setup', 'Configure', 'EditConfig', 'Reconcile', 'DryRun', 'Sync', 'Review', 'CheckDuplicates', 'Exclusions')]
    [string] $Command = 'Menu',
    [string] $ConfigPath = (Join-Path $env:LOCALAPPDATA 'Music-Sync/Music-Sync.Config.json'),
    [switch] $ApproveFirstImport,
    [switch] $Unattended,
    [switch] $InstallShortcut,
    [switch] $Pause
)
if ($PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion.Major -lt 7) {
    throw 'Music-Sync requires PowerShell 7 or later. Install PowerShell 7 and launch with pwsh.exe.'
}
$ErrorActionPreference = 'Stop'
$verboseMode = $VerbosePreference -eq 'Continue'
if ($Unattended) {
    try {
        if ($Command -ne 'Sync' -or $ApproveFirstImport -or $InstallShortcut -or $Pause) {
            $status = @{ result = 'Failed'; detail = 'Use -Unattended with Sync and an optional -ConfigPath.' }
        } else {
            Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.psm1') -Force -Verbose:$false
            $status = Invoke-MusicSync -Command Sync -ConfigPath $ConfigPath -Unattended 6>$null
        }
    } catch [TimeoutException] {
        $status = @{ result = 'Busy'; detail = 'Another Music-Sync run is using the state. Try again after it finishes.' }
    } catch {
        $status = @{ result = 'Failed'; detail = 'Sync stopped. Check Settings and the latest run report for details.' }
    }
    [Console]::WriteLine('MUSIC_SYNC_EVENT ' + ($status | ConvertTo-Json -Compress))
    if ($status.result -eq 'Failed') { exit 1 }
    return
}
. (Join-Path $PSScriptRoot 'src/MusicSync.Console.ps1')
try {
    if ([IO.Path]::GetExtension($ConfigPath) -ieq '.ps1') {
        $ConfigPath = [IO.Path]::ChangeExtension($ConfigPath, '.json')
        Write-Host 'Using JSON configuration. Start/Setup can migrate the previous file without executing it.'
    }
    if ($ApproveFirstImport -and $Command -notin @('Sync','Start')) { throw 'Use -ApproveFirstImport with Sync or Start, or approve it inside the workflow.' }
    if ($InstallShortcut -and $Command -ne 'Setup') { throw 'Use -InstallShortcut with the explicit Setup command, or choose it inside the menu.' }
    Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.Menu.psm1') -Force -Verbose:$false
    if ($Command -eq 'Help') {
        Show-MusicSyncHelp
    } else {
        Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.psm1') -Force -Verbose:$false
        Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.Setup.psm1') -Force -Verbose:$false
        Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.Settings.psm1') -Force -Verbose:$false
        $entryScriptPath = $PSCommandPath
        $execute = {
            param($Request)
            Set-MusicSyncDiagnostics -Enabled $Request.VerboseMode
            if ($Request.Command -eq 'EditConfig') {
                if (-not (Test-Path -LiteralPath $Request.ConfigPath -PathType Leaf)) { throw 'Configuration does not exist. Choose option 1 to create it first.' }
                Show-MusicSyncSettings -ConfigPath $Request.ConfigPath
            } elseif ($Request.Command -eq 'Setup') {
                Initialize-MusicSync -ConfigPath $Request.ConfigPath -ScriptPath $entryScriptPath -InstallShortcut:$Request.InstallShortcut
            } elseif ($Request.Command -in @('Start','Configure')) {
                $ready = Initialize-GuidedConfiguration -ConfigPath $Request.ConfigPath -ScriptPath $entryScriptPath
                if ($ready -and $Request.Command -eq 'Start') {
                    Invoke-MusicSync -Command Start -ConfigPath $Request.ConfigPath -ApproveFirstImport:$Request.ApproveFirstImport
                }
            } else {
                Invoke-MusicSync -Command $Request.Command -ConfigPath $Request.ConfigPath -ApproveFirstImport:$Request.ApproveFirstImport
            }
        }
        if ($Command -eq 'Menu') {
            Show-MusicSyncMenu -ConfigPath $ConfigPath -ExecuteAction $execute -VerboseMode $verboseMode
        } else {
            & $execute @{ Command = $Command; ConfigPath = $ConfigPath; ApproveFirstImport = [bool]$ApproveFirstImport; InstallShortcut = [bool]$InstallShortcut; VerboseMode = $verboseMode }
        }
    }
} catch {
    # Do not print PowerShell invocation context: it may include configuration secrets.
    Write-SyncFailure $_.Exception.Message
    if ($Pause) { [void](Read-Host 'Press Enter to continue') }
    elseif ($Command -in @('Start','Sync') -and (Get-Command Wait-MusicSyncContinue -ErrorAction SilentlyContinue)) { Wait-MusicSyncContinue }
    exit 1
}
if ($Pause) { [void](Read-Host 'Press Enter to continue') }
elseif ($Command -in @('Start','Sync')) { Wait-MusicSyncContinue }
