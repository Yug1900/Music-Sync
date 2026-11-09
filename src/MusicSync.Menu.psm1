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
        @{ Key = '1'; Command = 'Setup'; Title = 'Create or secure configuration'; Description = 'Create the editable configuration script with examples if it is missing, or repair its Windows permissions. Existing values are preserved. Fill in your server, playlist and paths before running the workflow.' }
        @{ Key = '2'; Command = 'EditConfig'; Title = 'Edit configuration in Notepad'; Description = 'Open your local PowerShell configuration script to edit connection details, paths and processing options. The menu never displays credentials. Run option 1 first if the file does not exist.' }
        @{ Key = '3'; Command = 'DryRun'; Title = 'Preview missing tracks (dry run)'; Description = 'Read the playlist, inspect existing Apple Music files and check source audio. Write a report without saving reconciliation decisions, copying/transcoding audio, importing music or deleting recovery files. Start here after configuration.' }
        @{ Key = '4'; Command = 'Reconcile'; Title = 'Record existing Apple Music matches'; Description = 'Compare the playlist with managed-media files and save unambiguous existing matches to prevent duplicate imports. Uncertain matches remain for review. This action updates local state but imports no music.' }
        @{ Key = '5'; Command = 'Review'; Title = 'Review uncertain matches'; Description = 'Inspect candidate Apple Music paths in terminal prompts and explicitly select matching files. Each accepted decision is saved; skipped cases stay unresolved. This action imports no music.' }
        @{ Key = '6'; Command = 'Sync'; Title = 'Prepare and import missing tracks'; Description = 'Run the live workflow: copy missing FLACs from SMB, convert to ALAC, submit the completed batch, wait once and verify imports. Only confirmed leftovers are cleaned. The first import must be approved with option 7.' }
        @{ Key = '7'; Command = 'FirstImport'; Title = 'Approve and run the first live import'; Description = 'After reviewing a dry run and enabling Apple Music copying, explicitly approve an actual import. You must type IMPORT to proceed. Managed-copy behavior is validated from the resulting files. This does not press Sync in Apple Devices.' }
        @{ Key = '8'; Command = 'Shortcut'; Title = 'Install the one-click desktop shortcut'; Description = 'Create or secure configuration and install a shortcut that directly runs Sync with visible progress and a final pause. Requires a standalone PowerShell 7 installation. The shortcut keeps the first-import approval safeguard.' }
        @{ Key = '9'; Command = 'ConfigPath'; Title = 'Choose a different configuration file'; Description = 'Enter another configuration-script path for this menu session. The script is not loaded until you choose an action. Use option 1 to create or secure it. Only choose a trusted script because configuration is executable PowerShell.' }
        @{ Key = 'H'; Command = 'Help'; Title = 'Read the workflow guide and command examples'; Description = 'Explain the recommended setup order, configuration, reports, recovery and manual iPod sync. Show equivalent commands for running actions directly.' }
        @{ Key = '0'; Command = 'Exit'; Title = 'Exit'; Description = 'Close the menu without starting any further action.' }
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
        Write-Host "`nMusic-Sync - Navidrome to Apple Music" -ForegroundColor Cyan
        Write-Host "Configuration: $ConfigPath"
        Write-Host 'Recommended order: 1 -> 2 -> 3 -> 4 -> 5 (if needed) -> 7. Then use 6.'
        foreach ($option in $options) {
            Write-Host "`n[$($option.Key)] $($option.Title)" -ForegroundColor Cyan
            Write-Host "    $($option.Description)"
        }
        $choice = Read-MusicSyncInput "`nChoose an option (0 to exit)"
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
