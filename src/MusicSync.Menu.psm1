#Requires -Version 7.0
Set-StrictMode -Version 3.0

function Read-MusicSyncInput([string] $Prompt) {
    if ([Console]::IsInputRedirected) {
        Write-Host ($Prompt + ': ') -NoNewline
        return [Console]::ReadLine()
    }
    Read-Host $Prompt
}

function Get-MusicSyncMenuOptions {
    @(
        @{ Key = '1'; Command = 'Setup'; Group = 'SETUP'; Title = 'Create config'; Description = 'Create examples or secure existing settings.' }
        @{ Key = '2'; Command = 'EditConfig'; Group = 'SETUP'; Title = 'Edit config'; Description = 'Change settings in Notepad.' }
        @{ Key = '3'; Command = 'DryRun'; Group = 'PREPARE & SYNC'; Title = 'Dry run'; Description = 'Preview missing tracks; no imports.' }
        @{ Key = '4'; Command = 'Reconcile'; Group = 'PREPARE & SYNC'; Title = 'Match existing music'; Description = 'Save matches to prevent duplicates.' }
        @{ Key = '5'; Command = 'Review'; Group = 'PREPARE & SYNC'; Title = 'Review matches'; Description = 'Resolve uncertain matches in the terminal.' }
        @{ Key = '6'; Command = 'Sync'; Group = 'PREPARE & SYNC'; Title = 'Sync'; Description = 'Copy, convert and import missing tracks.' }
        @{ Key = '7'; Command = 'FirstImport'; Group = 'PREPARE & SYNC'; Title = 'First live import'; Description = 'Approve real imports by typing IMPORT.' }
        @{ Key = '8'; Command = 'Shortcut'; Group = 'TOOLS'; Title = 'Desktop shortcut'; Description = 'Install a one-click Sync launcher.' }
        @{ Key = '9'; Command = 'ConfigPath'; Group = 'TOOLS'; Title = 'Choose config file'; Description = 'Use another trusted config this session.' }
        @{ Key = 'H'; Command = 'Help'; Group = 'TOOLS'; Title = 'Help & guide'; Description = 'Detailed instructions and command examples.' }
        @{ Key = '0'; Command = 'Exit'; Group = 'TOOLS'; Title = 'Exit'; Description = 'Close Music-Sync.' }
    )
}

function Show-MusicSyncHelp {
    Write-Host @'

MUSIC-SYNC GUIDE

Recommended first run:
  1. Create configuration, then edit its examples with your actual settings.
  2. In Apple Music > Settings > Files, enable copying to the Media folder.
     Record that check with CopySettingConfirmed = $true in configuration.
  3. Run a dry run and read its text report. Reconcile existing music and review
     uncertain matches before importing. Reports are in Paths.Reports.
  4. Choose the first-live-import option and type IMPORT when ready.
  5. Use normal Sync or the desktop shortcut on subsequent runs.
  6. Check capacity and selection in Apple Devices, then press Sync manually.

Configuration:
  By default: %LOCALAPPDATA%\Music-Sync\Music-Sync.Config.ps1
  All options are editable in that script with comments and examples, including
  the server URL/account, exact playlist name, SMB mapping, Apple Music folders,
  tool paths, wait time, matching tolerance, workers and report retention.
  Keep the readable credential file local and protected. The menu shows its
  location, never its contents. Option 9 changes the path for this session.

What live Sync does:
  Snapshot the playlist once; skip confirmed music; copy eligible FLACs locally;
  convert supported 16/24-bit audio to 16-bit/44.1 kHz ALAC with metadata/artwork;
  submit successful conversions as a batch; wait once (four minutes by default);
  verify every import against managed media before recording success/cleanup.
  Apple Devices sync is always manual. Device capacity is not checked here.

Recovery and review:
  Unconfirmed imports and their recovery artifacts stay available. A later run
  checks delayed imports without automatically resubmitting uncertain handoffs.
  Leave skipped review candidates unresolved. Do not delete state to force a
  retry: doing so can lose duplicate-prevention evidence. Confirmed Apple Music
  and iPod tracks are never automatically replaced or deleted.

Direct command equivalents (PowerShell 7):
  ./Music-Sync.ps1                           # This interactive menu
  ./Music-Sync.ps1 Setup                     # Create/secure configuration
  ./Music-Sync.ps1 DryRun                    # Preview without importing
  ./Music-Sync.ps1 Reconcile                 # Save existing matches
  ./Music-Sync.ps1 Review                    # Review candidates in terminal
  ./Music-Sync.ps1 Sync                      # Normal live run
  ./Music-Sync.ps1 Sync -ApproveFirstImport  # Explicit first live import
  ./Music-Sync.ps1 Setup -InstallShortcut   # Install direct-Sync shortcut
  ./Music-Sync.ps1 Help                      # This guide
  ./Music-Sync.ps1 -?                        # PowerShell parameter help
  ./Music-Sync.ps1 -ConfigPath 'C:\MyConfig\Music-Sync.Config.ps1'

An action failure returns you to the menu so you can fix configuration or try
another action. Ctrl+C stops the current operation; journal recovery applies.
'@
}

function Show-MusicSyncMenu {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $ConfigPath,
        [Parameter(Mandatory)] [scriptblock] $ExecuteAction
    )
    $options = Get-MusicSyncMenuOptions
    while ($true) {
        Write-Host ''
        Write-Host '  █▀▄▀█ █ █ █▀ █ █▀▀   █▀ █▄█ █▄ █ █▀▀' -ForegroundColor Cyan
        Write-Host '  █ ▀ █ █▄█ ▄█ █ █▄▄   ▄█  █  █ ▀█ █▄▄' -ForegroundColor Cyan
        Write-Host ''
        Write-Host '  Navidrome  ->  Apple Music  ->  iPod' -ForegroundColor White
        Write-Host '  Prepare your music here. Sync the iPod in Apple Devices.' -ForegroundColor DarkGray
        Write-Host ''
        Write-Host '  First time? Create config, edit it, then try a dry run.' -ForegroundColor Yellow
        $group = ''
        foreach ($option in $options) {
            if ($option.Group -ne $group) {
                $group = $option.Group
                Write-Host "`n  $group" -ForegroundColor DarkGray
            }
            Write-Host ('  [{0}] {1,-22}' -f $option.Key, $option.Title) -ForegroundColor Cyan -NoNewline
            Write-Host $option.Description
        }
        Write-Host ''
        Write-Host '  Configuration' -ForegroundColor DarkGray
        Write-Host "  $ConfigPath" -ForegroundColor DarkGray
        $choice = Read-MusicSyncInput "`n  Choose an option (0 to exit)"
        # End-of-input must not spin forever when stdin has been closed.
        if ($null -eq $choice) { return }
        $selected = @($options | Where-Object { $_.Key -ieq $choice.Trim() })
        if (-not $selected.Count) { Write-Host 'Choose one of the listed numbers, H for help, or 0 to exit.'; continue }
        $option = $selected[0]
        if ($option.Command -eq 'Exit') { return }
        if ($option.Command -eq 'Help') { Show-MusicSyncHelp; continue }
        if ($option.Command -eq 'ConfigPath') {
            $path = Read-MusicSyncInput 'Configuration path (blank keeps the current path)'
            if (-not [string]::IsNullOrWhiteSpace($path)) {
                try { $ConfigPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path.Trim().Trim('"')) }
                catch { Write-Host 'Invalid file path. The configuration path was not changed.' -ForegroundColor Yellow }
            }
            continue
        }
        $request = @{ Command = $option.Command; ConfigPath = $ConfigPath; ApproveFirstImport = $false; InstallShortcut = $false }
        if ($option.Command -eq 'FirstImport') {
            Write-Host 'This action submits real music to Apple Music. Review a dry run and verify the copy setting first.' -ForegroundColor Yellow
            if ((Read-MusicSyncInput 'Type IMPORT to approve, or press Enter to cancel') -cne 'IMPORT') {
                Write-Host 'First live import cancelled.'; continue
            }
            $request.Command = 'Sync'; $request.ApproveFirstImport = $true
        } elseif ($option.Command -eq 'Shortcut') {
            $request.Command = 'Setup'; $request.InstallShortcut = $true
        }
        try { & $ExecuteAction $request }
        catch {
            # The action layer sanitizes diagnostic text before returning it to the menu.
            Write-Host ("Action stopped: " + $_.Exception.Message) -ForegroundColor Red
            Write-Host 'You can edit configuration or choose another action.'
        }
    }
}

Export-ModuleMember -Function Get-MusicSyncMenuOptions, Show-MusicSyncHelp, Show-MusicSyncMenu
