#Requires -Version 7.0
# Shared presentation only. Keep all output on the information stream so callers
# can still capture function results and redirect terminal output independently.
function Get-SyncConsoleWidth {
    $width = 80
    try { if ($Host.UI.RawUI.WindowSize.Width -gt 0) { $width = $Host.UI.RawUI.WindowSize.Width } } catch { }
    # Re-read on every render: the window can resize during a run. Leave the
    # final cell unused to avoid the terminal's automatic line wrap.
    [Math]::Max(4, $width - 1)
}

function Write-SyncLogo([string] $Word = 'MUSIC-SYNC', [ConsoleColor] $Color = 'Cyan') {
    $height = 30
    try { if ($Host.UI.RawUI.WindowSize.Height -gt 0) { $height = $Host.UI.RawUI.WindowSize.Height } } catch { }
    $font = @{
        A=@('╔═╗','╠═╣','╩ ╩'); C=@('╔═╗','║  ','╚═╝'); D=@('╔╦╗',' ║║','═╩╝')
        E=@('╔═╗','║╣ ','╚═╝'); F=@('╔═╗','╠╣ ','╚  '); G=@('╔═╗','║ ╦','╚═╝')
        I=@('╦','║','╩'); L=@('╦  ','║  ','╩═╝'); M=@('╔╦╗','║║║','╩ ╩')
        N=@('╔╗╔','║║║','╝╚╝'); P=@('╔═╗','╠═╝','╩  '); R=@('╦═╗','╠╦╝','╩╚═')
        S=@('╔═╗','╚═╗','╚═╝'); U=@('╦ ╦','║ ║','╚═╝'); V=@('╦ ╦','║ ║','╚═╝')
        W=@('╦ ╦','║║║','╚╩╝'); Y=@('╦ ╦','╚╦╝',' ╩ '); '-'=@('   ','───','   ')
    }
    $rows = @(foreach ($row in 0..2) { ($Word.ToUpperInvariant().ToCharArray() | ForEach-Object { $font[[string]$_][$row] }) -join ' ' })
    if ($height -ge 20 -and ($rows[0].Length + 2) -le (Get-SyncConsoleWidth)) {
        foreach ($row in $rows) { Write-SyncText $row $Color }
    } else { Write-SyncText $Word $Color }
}

function Write-SyncText([string] $Text = '', [ConsoleColor] $Color = 'Gray', [int] $Indent = 2) {
    $width = Get-SyncConsoleWidth
    $indentation = ' ' * [Math]::Min($Indent, $width - 1)
    $available = $width - $indentation.Length
    foreach ($paragraph in ($Text -split '\r?\n')) {
        # Metadata and paths must never inject terminal control sequences.
        $line = [regex]::Replace($paragraph, '[\x00-\x1F\x7F]', ' ')
        while ($line.Length -gt $available) {
            $cut = $line.LastIndexOf(' ', $available)
            if ($cut -lt [Math]::Floor($available / 2)) { $cut = $available }
            Write-Host ($indentation + $line.Substring(0, $cut)) -ForegroundColor $Color
            $line = $line.Substring($cut).TrimStart()
        }
        Write-Host ($indentation + $line) -ForegroundColor $Color
    }
}

function Write-SyncRule {
    Write-SyncText ('─' * ((Get-SyncConsoleWidth) - 2)) DarkGray
}

function Write-SyncHeader([string] $Title, [string] $Subtitle = '', [string] $Eyebrow = 'MUSIC-SYNC') {
    Write-Host ''
    if ($Eyebrow -eq 'MUSIC-SYNC') { Write-SyncLogo }
    else { Write-SyncText $Eyebrow Cyan }
    Write-SyncText $Title White
    if ($Subtitle) { Write-SyncText $Subtitle }
    Write-SyncRule
}

function Write-SyncSection([string] $Title) {
    Write-Host ''
    $color = switch -Regex ($Title) {
        'Next step|Workflow|Saved' { 'Cyan'; break }
        'attention|warning|review' { 'Yellow'; break }
        'result|This run' { 'Green'; break }
        'setting|account|library|Music|playlist' { 'Magenta'; break }
        default { 'White' }
    }
    Write-SyncText ('◆ ' + $Title.ToUpperInvariant()) $color
}

function Write-SyncOption([string] $Key, [string] $Title, [string] $Description = '', [switch] $Primary) {
    $color = if ($Primary) { 'Cyan' } else { 'White' }
    $Title = [regex]::Replace($Title, '[\x00-\x1F\x7F]', ' ')
    $Description = [regex]::Replace($Description, '[\x00-\x1F\x7F]', ' ')
    $prefix = '  [{0}] {1,-23} ' -f $Key, $Title
    if ((Get-SyncConsoleWidth) -ge 76 -and $Description -and ($prefix.Length + $Description.Length) -le (Get-SyncConsoleWidth)) {
        Write-Host $prefix -ForegroundColor $color -NoNewline
        Write-Host $Description -ForegroundColor Gray
    } else {
        Write-SyncText ('[{0}] {1}' -f $Key, $Title) $color
        if ($Description) { Write-SyncText $Description Gray 6 }
    }
}

function Write-SyncStage([int] $Number, [string] $Title, [string] $Description = '') {
    Write-SyncHeader $Title $Description "MUSIC-SYNC / STEP $Number OF 5"
}

function Write-SyncFailure([string] $Message) {
    Write-SyncHeader 'Run stopped' '' 'MUSIC-SYNC / RESULT'
    Write-SyncLogo 'FAILED' Red
    Write-SyncText 'Status: Failed' Red
    Write-SyncText $Message
    Write-SyncSection 'Next step'
    Write-SyncText 'Check the message above, edit configuration if needed, then try again.'
    Write-Host ''
}
