#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
try {
    & (Get-Module MusicSync) {
        # Exercise reflow in one session, including shrinking after wide output.
        foreach ($columns in @(120, 80, 40, 20, 80)) {
            $script:FixtureColumns = $columns
            function script:Get-SyncConsoleWidth { $script:FixtureColumns - 1 }
            $records = & {
                Write-SyncHeader 'Your music. Ready to go.' 'Navidrome > Apple Music > iPod'
                Write-SyncOption 'S' 'Start' 'Check settings, match, convert and import.' -Primary
                Write-SyncText ('C:\Music\' + ('long-folder-' * 15) + '\report.txt')
                foreach ($status in @('Success','Failed','Needs attention','Preview ready')) {
                    Write-RunStatusBanner $status @{ Success=120; Failed=2; NeedsReview=3; Pending=4; Excluded=1 }
                }
            } 6>&1
            $line = ''
            foreach ($record in $records) {
                $line += $record.MessageData.Message
                if (-not $record.MessageData.NoNewLine) {
                    if ($line.Length -ge $columns) { throw "Overflow at $columns columns: $line" }
                    $line = ''
                }
            }
            $output = $records | Out-String
            if ($output -notmatch 'Status:') { throw 'Result status lost during reflow.' }
            Write-Host "PASS: console layout at $columns columns"
        }
    }
} finally { Remove-Module MusicSync -ErrorAction SilentlyContinue }
