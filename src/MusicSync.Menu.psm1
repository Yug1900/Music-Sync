#Requires -Version 7.0
Set-StrictMode -Version 3.0
. (Join-Path $PSScriptRoot 'MusicSync.Console.ps1')

function Read-MusicSyncInput([string] $Prompt) {
    if ([Console]::IsInputRedirected) {
        Write-Host ($Prompt + ': ') -NoNewline
        return [Console]::ReadLine()
    }
    Read-Host $Prompt
}

function Wait-MusicSyncContinue {
    # Keep direct commands usable in scripts with redirected standard input.
    if (-not [Console]::IsInputRedirected) {
        Write-Host ''
        Write-SyncRule
        [void](Read-MusicSyncInput '  Press Enter to continue')
    }
}

function Get-MusicSyncMenuOptions([bool] $ConfigExists = $false, [bool] $Advanced = $false, [bool] $VerboseMode = $false) {
    @(
        @{ Key = 'S'; Command = 'Start'; Group = 'WORKFLOW'; Title = 'Start'; Description = $(if ($ConfigExists) { 'Check settings, match, convert and import.' } else { 'Create settings, then run the whole workflow.' }) }
        if (-not $ConfigExists) {
        @{ Key = '1'; Command = 'Configure'; Group = 'SETTINGS'; Title = 'Create config'; Description = 'Fill required settings in a guided setup.' }
        } else {
        @{ Key = '2'; Command = 'EditConfig'; Group = 'SETTINGS'; Title = 'Edit config'; Description = 'Essentials and Advanced settings in the app.' }
        }
        if ($ConfigExists -and $Advanced) {
        @{ Key = '3'; Command = 'DryRun'; Group = 'PREPARE & SYNC'; Title = 'Dry run'; Description = 'Preview missing tracks; no imports.' }
        @{ Key = '4'; Command = 'Reconcile'; Group = 'PREPARE & SYNC'; Title = 'Match existing music'; Description = 'Save matches to prevent duplicates.' }
        @{ Key = '5'; Command = 'Review'; Group = 'PREPARE & SYNC'; Title = 'Review matches'; Description = 'Resolve uncertain matches in the terminal.' }
        @{ Key = '6'; Command = 'Sync'; Group = 'PREPARE & SYNC'; Title = 'Sync'; Description = 'Copy, convert and import missing tracks.' }
        @{ Key = '7'; Command = 'FirstImport'; Group = 'PREPARE & SYNC'; Title = 'First live import'; Description = 'Approve real imports by typing IMPORT.' }
        @{ Key = '8'; Command = 'Shortcut'; Group = 'TOOLS'; Title = 'Desktop shortcut'; Description = 'Install a one-click Sync launcher.' }
        }
        if ($ConfigExists) {
        @{ Key = 'E'; Command = 'Exclusions'; Group = 'TOOLS'; Title = 'Excluded tracks'; Description = 'Skip failed tracks or restore excluded songs.' }
        @{ Key = 'D'; Command = 'CheckDuplicates'; Group = 'TOOLS'; Title = 'Check for duplicates'; Description = 'Scan Apple Music separately; report only.' }
        @{ Key = 'A'; Command = 'Advanced'; Group = 'TOOLS'; Title = $(if ($Advanced) { 'Hide advanced' } else { 'Advanced actions' }); Description = 'Run individual steps or install a shortcut.' }
        }
        @{ Key = '9'; Command = 'ConfigPath'; Group = 'TOOLS'; Title = 'Choose config file'; Description = 'Use another trusted config this session.' }
        @{ Key = 'V'; Command = 'VerboseMode'; Group = 'TOOLS'; Title = $(if ($VerboseMode) { 'Verbose: ON' } else { 'Verbose: OFF' }); Description = 'Toggle paths, timings and track diagnostics.' }
        @{ Key = 'H'; Command = 'Help'; Group = 'TOOLS'; Title = 'Help & guide'; Description = 'Detailed instructions and command examples.' }
        @{ Key = '0'; Command = 'Exit'; Group = 'TOOLS'; Title = 'Exit'; Description = 'Close Music-Sync.' }
    )
}

function Show-MusicSyncHelp {
    $guide = @'

MUSIC-SYNC GUIDE

Choose S - Start:
  Configuration -> Preview & matching -> Review -> Convert & import -> Verify.
  Missing configuration is created and completed with guided prompts. Existing
  settings are reused. Apple Music's copy setting must be confirmed in setup.
  The run advances automatically, using one fixed playlist snapshot throughout.
  Uncertain matches and first-live-import approval require a decision. The final
  summary shows readable results; press Enter to continue when finished.
  Type IMPORT at that approval prompt to submit real music for the first time.
  Check capacity/selection in Apple Devices, then press Sync manually.

The menu adapts:
  Create config appears only when the file is missing; Edit config appears only
  when it exists. Advanced reveals individual steps and shortcut installation.
  Start checks incomplete existing configuration as well as missing files.

Configuration:
  By default: %LOCALAPPDATA%\Music-Sync\Music-Sync.Config.json
  All options are editable as JSON, with examples in the _help section, including
  the server URL/account, exact playlist name, SMB mapping, Apple Music folders,
  tool paths, wait time, matching tolerance, workers and report retention.
  Keep the readable credential file local and protected. The menu shows its
  location, never its contents. Option 9 changes the path for this session.
  Old template-style .ps1 settings are migrated as data; scripts are not run.
  Edit config opens Essentials and Advanced tabs inside this terminal. Select a
  field by number; blank keeps it, /clear clears optional fields, /cancel goes
  back. S saves edits from both tabs; D discards. Passwords stay hidden.

What live Sync does:
  Snapshot the playlist once; skip confirmed music; copy eligible FLACs locally;
  convert supported 16/24-bit audio to 16-bit/44.1 kHz ALAC with metadata/artwork;
  submit successful conversions as a batch; wait once (four minutes by default,
  or press Enter to skip the remaining wait and verify immediately);
  verify every import against managed media before recording success/cleanup.
  Import files keep source filenames and artist/album/disc folders. If automatic
  import stalls, import the listed files yourself and type DONE to verify, or
  press Enter to leave them pending. Start/Sync resumes existing pending files.
  Apple Devices sync is always manual. Device capacity is not checked here.

Recovery and review:
  E - Excluded tracks opens the saved skip list. Add selected failed tracks,
  restore selected songs, or restore all. Changes apply to future runs. Failed
  tracks can also be excluded at the end of Start/Sync. No music is deleted.
  Unconfirmed imports and their recovery artifacts stay available. A later run
  checks delayed imports without automatically resubmitting uncertain handoffs.
  Leave skipped review candidates unresolved. Do not delete state to force a
  retry: doing so can lose duplicate-prevention evidence. Confirmed Apple Music
  and iPod tracks are never automatically replaced or deleted.

Check for duplicates (D):
  A separate, read-only scan of the configured Apple Music managed-media folder,
  excluding the automatic import folder. Compare artist, album, title, duration
  and available track/disc numbers. Save potential duplicates and file paths to
  text/JSON reports for manual review. No files are removed or imported, no sync
  state is read or changed, and no Navidrome connection or source drive is needed.
  Only local downloaded files in that folder are scanned; cloud-only songs and
  files outside it are not included. Scan warnings mean results are incomplete.

Direct command equivalents (PowerShell 7):
  ./Music-Sync.ps1                           # This interactive menu
  ./Music-Sync.ps1 Start                     # Guided workflow, start to finish
  ./Music-Sync.ps1 Setup                     # Create/secure configuration
  ./Music-Sync.ps1 DryRun                    # Preview without importing
  ./Music-Sync.ps1 Reconcile                 # Save existing matches
  ./Music-Sync.ps1 Review                    # Review candidates in terminal
  ./Music-Sync.ps1 CheckDuplicates           # Standalone Apple Music scan
  ./Music-Sync.ps1 Exclusions                # Manage the saved track skip list
  ./Music-Sync.ps1 Sync                      # Normal live run
  ./Music-Sync.ps1 Sync -ApproveFirstImport  # Explicit first live import
  ./Music-Sync.ps1 Setup -InstallShortcut   # Install guided-Start shortcut
  ./Music-Sync.ps1 Help                      # This guide
  ./Music-Sync.ps1 -?                        # PowerShell parameter help
  ./Music-Sync.ps1 -Verbose                  # Menu with diagnostics enabled
  ./Music-Sync.ps1 Start -Verbose            # Guided workflow with diagnostics
  ./Music-Sync.ps1 DryRun -Verbose           # Diagnose without importing
  ./Music-Sync.ps1 -ConfigPath 'C:\MyConfig\Music-Sync.Config.json'

An action failure returns you to the menu so you can fix configuration or try
another action. Ctrl+C stops the current operation; journal recovery applies.
Menu V toggles verbose output for this session. Passwords and authentication
tokens are omitted. Full per-track reports are saved in either mode.
'@
    Write-SyncHeader 'Music-Sync guide' 'From your Navidrome playlist to your iPod.' 'MUSIC-SYNC GUIDE'
    foreach ($line in ($guide.Trim() -split '\r?\n' | Select-Object -Skip 1)) {
        if (-not $line.Trim()) { continue }
        if ($line -notmatch '^\s' -and $line.TrimEnd().EndsWith(':')) { Write-SyncSection $line.TrimEnd(':') }
        else { Write-SyncText $line.Trim() }
    }
}

function Show-MusicSyncMenu {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $ConfigPath,
        [Parameter(Mandatory)] [scriptblock] $ExecuteAction,
        [bool] $VerboseMode = $false
    )
    $advanced = $false
    while ($true) {
        $exists = Test-Path -LiteralPath $ConfigPath -PathType Leaf
        $options = Get-MusicSyncMenuOptions -ConfigExists $exists -Advanced $advanced -VerboseMode $VerboseMode
        Write-SyncHeader 'Your music. Ready to go.' 'Navidrome  >  Apple Music  >  iPod'
        Write-SyncText $(if ($exists) { 'Configuration saved. Start checks connections and folders.' } else { 'Welcome. Start will guide you through setup and your first import.' })
        $group = ''
        foreach ($option in $options) {
            if ($option.Group -ne $group) {
                $group = $option.Group
                Write-SyncSection $group
            }
            # Utility shortcuts are self-explanatory; keep the home screen short.
            $description = if ($option.Command -in @('Start','Configure','EditConfig','DryRun','Reconcile','Review','Sync','FirstImport','CheckDuplicates')) { $option.Description } else { '' }
            Write-SyncOption $option.Key $option.Title $description -Primary:($option.Command -eq 'Start')
        }
        Write-Host ''
        Write-SyncRule
        Write-SyncText 'Sync your iPod manually in Apple Devices after preparation.'
        Write-SyncText ('Config: ' + $ConfigPath) DarkGray
        $choice = Read-MusicSyncInput "`n  Choose an option (0 to exit)"
        # End-of-input must not spin forever when stdin has been closed.
        if ($null -eq $choice) { return }
        $selected = @($options | Where-Object { $_.Key -ieq $choice.Trim() })
        if (-not $selected.Count) { Write-Host 'Choose one of the listed numbers, H for help, or 0 to exit.'; continue }
        $option = $selected[0]
        if ($option.Command -eq 'Exit') { return }
        if ($option.Command -eq 'VerboseMode') { $VerboseMode = -not $VerboseMode; continue }
        if ($option.Command -eq 'Advanced') { $advanced = -not $advanced; continue }
        if ($option.Command -eq 'Help') { Show-MusicSyncHelp; continue }
        if ($option.Command -eq 'ConfigPath') {
            $path = Read-MusicSyncInput 'Configuration path (blank keeps the current path)'
            if (-not [string]::IsNullOrWhiteSpace($path)) {
                try {
                    $ConfigPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path.Trim().Trim('"'))
                    if ([IO.Path]::GetExtension($ConfigPath) -ieq '.ps1') { $ConfigPath = [IO.Path]::ChangeExtension($ConfigPath, '.json') }
                }
                catch { Write-Host 'Invalid file path. The configuration path was not changed.' -ForegroundColor Yellow }
            }
            continue
        }
        $request = @{ Command = $option.Command; ConfigPath = $ConfigPath; ApproveFirstImport = $false; InstallShortcut = $false; VerboseMode = $VerboseMode }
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
            Write-SyncFailure $_.Exception.Message
        }
        Wait-MusicSyncContinue
    }
}

Export-ModuleMember -Function Get-MusicSyncMenuOptions, Show-MusicSyncHelp, Show-MusicSyncMenu, Wait-MusicSyncContinue
