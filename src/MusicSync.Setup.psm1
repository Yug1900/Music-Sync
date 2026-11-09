#Requires -Version 7.0
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

function Read-SetupInput([string] $Prompt, [switch] $Secret) {
    if ($Secret) {
        if ([Console]::IsInputRedirected) { throw 'Enter the password in an interactive terminal, or edit your protected configuration script.' }
        $secure = Read-Host $Prompt -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }
    } elseif ([Console]::IsInputRedirected) {
        Write-Host ($Prompt + ': ') -NoNewline
        [Console]::ReadLine()
    } else { Read-Host $Prompt }
}

function Read-SetupValue([string] $Label, [string] $Example = '', [string] $Suggestion = '', [switch] $Optional, [switch] $Secret) {
    if ($Example) { Write-Host "    Example: $Example" -ForegroundColor DarkGray }
    $prompt = $Label
    if ($Suggestion) { $prompt += " [$Suggestion]" }
    while ($true) {
        $value = Read-SetupInput $prompt -Secret:$Secret
        if ($null -eq $value) { throw 'Setup cancelled: input closed. Configuration can be completed on the next Start.' }
        if (-not $Secret) { $value = $value.Trim() }
        if (-not $value -and $Suggestion) { return $Suggestion }
        if ($value -or $Optional) { return $value }
        Write-Host 'A value is required. Ctrl+C cancels setup.' -ForegroundColor Yellow
    }
}

function Set-ConfigurationTextValue([string] $Text, [string] $Key, $Value) {
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput($Text, [ref]$null, [ref]$errors)
    if ($errors.Count) { throw 'Configuration syntax must be repaired in the editor before guided setup.' }
    $table = $ast.Find({ param($node) $node -is [Management.Automation.Language.HashtableAst] }, $true)
    $segments = $Key.Split('.')
    for ($i = 0; $i -lt $segments.Count; $i++) {
        if (-not $table) { throw 'Guided setup requires the example hashtable layout. Use Edit config for custom scripts.' }
        $segment = $segments[$i]
        $pairs = @($table.KeyValuePairs | Where-Object { $_.Item1.SafeGetValue() -eq $segment })
        if ($pairs.Count -ne 1) { throw "Guided setup cannot locate configuration key $Key. Use Edit config." }
        $valueAst = $pairs[0].Item2
        if ($i -lt $segments.Count - 1) {
            $table = $valueAst.Find({ param($node) $node -is [Management.Automation.Language.HashtableAst] }, $true)
        }
    }
    $literal = $(if ($Value -is [bool]) { if ($Value) { '$true' } else { '$false' } } else { "'" + ([string]$Value).Replace("'", "''") + "'" })
    $Text.Substring(0, $valueAst.Extent.StartOffset) + $literal + $Text.Substring($valueAst.Extent.EndOffset)
}

function Save-SetupChanges([string] $ConfigPath, [hashtable] $Changes) {
    if (-not $Changes.Count) { return }
    Assert-PrivateAcl $ConfigPath
    $text = Get-Content -LiteralPath $ConfigPath -Raw
    foreach ($key in $Changes.Keys) { $text = Set-ConfigurationTextValue $text $key $Changes[$key] }
    $temp = $ConfigPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        # Restrict the empty file BEFORE writing credentials to it.
        [IO.File]::WriteAllBytes($temp, [byte[]]::new(0))
        Set-PrivateAcl $temp
        $stream = [IO.FileStream]::new($temp, 'Open', 'Write', 'None')
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes($text)
            $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true)
        } finally { $stream.Dispose() }
        [IO.File]::Replace($temp, $ConfigPath, [NullString]::Value)
        Assert-PrivateAcl $ConfigPath
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
}

function Initialize-GuidedConfiguration([string] $ConfigPath, [string] $ScriptPath) {
    $ConfigPath = Get-FullPath $ConfigPath
    Write-Host "`n  [1/5] Configuration" -ForegroundColor Cyan
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
        Initialize-MusicSync -ConfigPath $ConfigPath -ScriptPath $ScriptPath -Quiet
        Write-Host 'Created your protected configuration script. Let us fill in the required settings.'
    }
    $config = Read-Configuration $ConfigPath
    $changes = @{}
    try {
        foreach ($field in @(
            @{ Key='Navidrome.Url'; Label='Navidrome URL'; Example='https://music.example.net' },
            @{ Key='Navidrome.Username'; Label='Dedicated Navidrome username'; Example='' },
            @{ Key='Navidrome.Password'; Label='Navidrome password (hidden)'; Example='' },
            @{ Key='PlaylistName'; Label='Exact playlist name'; Example='iPod' }
        )) {
            $parts = $field.Key.Split('.')
            $current = $(if ($parts.Count -eq 1) { $config[$parts[0]] } else { $config[$parts[0]][$parts[1]] })
            if ([string]::IsNullOrWhiteSpace($current)) {
                $changes[$field.Key] = Read-SetupValue $field.Label $field.Example -Secret:($field.Key -eq 'Navidrome.Password')
            }
        }
        if ([string]::IsNullOrWhiteSpace($config.Source.Root)) {
            $changes['Source.Root'] = Read-SetupValue 'SMB library root' 'M:\Music'
            Write-Host 'API paths are joined to this root after removing the prefix below.'
            $changes['Source.ApiPathPrefix'] = Read-SetupValue 'API path prefix (blank for relative API paths)' '/music/' -Optional
        }
        $media = [string]$config.AppleMusic.MediaFolder
        if (-not $media) {
            $candidate = Join-Path $env:USERPROFILE 'Music/Apple Music/Media'
            if (-not (Test-Path -LiteralPath $candidate -PathType Container)) { $candidate = '' }
            $media = Read-SetupValue 'Apple Music managed-media folder' 'Check Apple Music > Settings > Files' $candidate
            $changes['AppleMusic.MediaFolder'] = $media
        }
        if (-not $config.AppleMusic.ImportFolder) {
            $candidate = Join-Path $media 'Automatically Add to Apple Music'
            if (-not (Test-Path -LiteralPath $candidate -PathType Container)) { $candidate = '' }
            $changes['AppleMusic.ImportFolder'] = Read-SetupValue 'Apple Music automatic-import folder' '' $candidate
        }
        if (-not $config.AppleMusic.LaunchTarget -and $changes.Count -gt 0) {
            $candidate = ''
            try {
                $apps = @(Get-StartApps | Where-Object Name -eq 'Apple Music')
                if ($apps.Count -eq 1) { $candidate = 'shell:AppsFolder\' + $apps[0].AppID }
            } catch { }
            if ($candidate) {
                $changes['AppleMusic.LaunchTarget'] = $candidate
                Write-Host 'Found Apple Music; it will be opened when needed.'
            } else { Write-Host 'Open Apple Music before importing; its launcher could not be discovered.' -ForegroundColor Yellow }
        }
        foreach ($tool in @('FFmpeg','FFprobe')) {
            if (-not (Get-Command $config.Tools[$tool] -CommandType Application -ErrorAction SilentlyContinue)) {
                $changes["Tools.$tool"] = Read-SetupValue "$tool executable path" "C:\Tools\ffmpeg\bin\$($tool.ToLowerInvariant()).exe"
            }
        }
        if (-not $config.AppleMusic.CopySettingConfirmed) {
            Write-Host 'In Apple Music > Settings > Files, enable copying added files to the Media folder.' -ForegroundColor Yellow
            $answer = Read-SetupInput 'Is that setting enabled? [y/N]'
            if ($answer -notmatch '^(?i:y|yes)$') {
                Write-Host 'Settings saved. Enable Apple Music copying, then choose Start again.'
                return $false
            }
            $changes['AppleMusic.CopySettingConfirmed'] = $true
        }
    } finally { Save-SetupChanges $ConfigPath $changes }
    Write-Host 'Configuration ready. Continuing automatically.'
    $true
}

Export-ModuleMember -Function Initialize-GuidedConfiguration, Set-ConfigurationTextValue, Save-SetupChanges
