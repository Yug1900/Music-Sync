#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Setup', 'Reconcile', 'DryRun', 'Sync', 'Review')]
    [string] $Command = 'Sync',
    [string] $ConfigPath = (Join-Path $env:LOCALAPPDATA 'Music-Sync/Music-Sync.Config.ps1'),
    [switch] $ApproveFirstImport,
    [switch] $InstallShortcut,
    [switch] $Pause
)
if ($PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion.Major -lt 7) {
    throw 'Music-Sync requires PowerShell 7 or later. Install PowerShell 7 and launch with pwsh.exe.'
}
$ErrorActionPreference = 'Stop'
try {
    Import-Module (Join-Path $PSScriptRoot 'src/MusicSync.psm1') -Force
    if ($Command -eq 'Setup') {
        Initialize-MusicSync -ConfigPath $ConfigPath -ScriptPath $PSCommandPath -InstallShortcut:$InstallShortcut
    } else {
        Invoke-MusicSync -Command $Command -ConfigPath $ConfigPath -ApproveFirstImport:$ApproveFirstImport
    }
} catch {
    # Do not print PowerShell invocation context: it may include configuration secrets.
    Write-Host ("Music-Sync stopped: " + $_.Exception.Message) -ForegroundColor Red
    if ($Pause) { [void](Read-Host 'Press Enter to close') }
    exit 1
}
if ($Pause) { [void](Read-Host 'Press Enter to close') }
