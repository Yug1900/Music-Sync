#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../src/MusicSync.Setup.psm1') -Force
$script:Assertions = 0
function Assert($Condition, [string] $Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
    $script:Assertions++
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../.test-work/setup-' + [Guid]::NewGuid().ToString('N'))))
$path = Join-Path $root 'Music-Sync.Config.json'
$entry = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../Music-Sync.ps1'))
function Set-Answers([object[]] $Values) {
    & (Get-Module MusicSync.Setup) {
        param($values)
        $script:Answers = [Collections.Generic.Queue[object]]::new()
        foreach ($value in $values) { $script:Answers.Enqueue($value) }
        function script:Read-SetupInput($Prompt, [switch] $Secret) {
            if (-not $script:Answers.Count) { throw 'Unexpected setup prompt.' }
            $script:Answers.Dequeue()
        }
    } $Values
}
try {
    $secret = "dollar`$ apostrophe' double`" backtick``"
    $text = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.json') -Raw
    $updated = Set-ConfigurationTextValue $text 'Navidrome.Password' $secret
    $updated = Set-ConfigurationTextValue $updated 'AppleMusic.CopySettingConfirmed' $true
    $config = $updated | ConvertFrom-Json -AsHashtable
    Assert ($config.Navidrome.Password -ceq $secret) 'Password characters survive literal serialization without execution'
    Assert $config.AppleMusic.CopySettingConfirmed 'Boolean config values round-trip'
    Assert ($config._help['Navidrome.Url'] -match 'Example:' -and $updated.Contains('%LOCALAPPDATA%')) 'Help examples and environment placeholders preserved'
    $errorText = ''
    try { [void](Set-ConfigurationTextValue $text 'Missing.Key' 'value') } catch { $errorText = $_.Exception.Message }
    Assert ($errorText -match 'cannot locate') 'Custom schema is never silently replaced'

    Initialize-MusicSync -ConfigPath $path -ScriptPath $entry -Quiet
    Save-SetupChanges $path @{
        'Navidrome.Url'='https://fixture.invalid';'Navidrome.Username'='fixture-user';'Navidrome.Password'=$secret
        'PlaylistName'='iPod';'Source.Root'='M:\Library';'AppleMusic.MediaFolder'='C:\fixture\media'
        'AppleMusic.ImportFolder'='C:\fixture\media\import';'AppleMusic.CopySettingConfirmed'=$true
    }
    $before = (Get-FileHash -LiteralPath $path).Hash
    Set-Answers @()
    $ready = Initialize-GuidedConfiguration $path $entry
    Assert $ready 'Complete config advances without prompts'
    Assert ((Get-FileHash -LiteralPath $path).Hash -ceq $before) 'Existing complete config is untouched'
    Assert-PrivateAcl $path
    Assert ((Read-Configuration $path).Navidrome.Password -ceq $secret) 'Protected config can be loaded'

    Save-SetupChanges $path @{ 'PlaylistName'=''; 'AppleMusic.CopySettingConfirmed'=$false; 'AppleMusic.LaunchTarget'='existing-launch-target' }
    Set-Answers @('new playlist','n')
    $ready = Initialize-GuidedConfiguration $path $entry
    $config = Read-Configuration $path
    Assert (-not $ready -and -not $config.AppleMusic.CopySettingConfirmed) 'Refusing copy-setting confirmation prevents continuation'
    Assert ($config.PlaylistName -eq 'new playlist' -and $config.Navidrome.Password -ceq $secret) 'Partial setup saves only edited fields'
    Set-Answers @('yes')
    Assert (Initialize-GuidedConfiguration $path $entry) 'Next Start resumes only the missing confirmation'

    # Exercise creation and every required prompt. Explicit suggestions are declined by supplied paths.
    $newPath = Join-Path $root 'new/Config.json'
    Set-Answers @('https://fixture.invalid','user',$secret,'playlist','M:\Library','/music/','C:\fixture\media','C:\fixture\media\import','y')
    $captured = & { $script:ready = Initialize-GuidedConfiguration $newPath $entry } 6>&1 | Out-String
    $config = Read-Configuration $newPath
    Assert ($script:ready -and $config.Source.ApiPathPrefix -eq '/music/') 'New config is created and filled by the wizard'
    Assert ($captured -match 'Step 1 of 7' -and $captured -match 'administrator access OFF' -and $captured -match 'Sign out' -and $captured -match 'Step 7 of 7') 'Setup teaches account creation, verification and all numbered preparation steps'
    Assert ($config.Navidrome.Password -ceq $secret -and -not $captured.Contains($secret)) 'Password is saved but never printed'
    Assert-PrivateAcl $newPath
    Assert (@(Get-ChildItem -LiteralPath $root -Recurse -Filter '*.tmp').Count -eq 0) 'No credential temp files remain'
    $literal = '$(Set-Content marker.txt hacked) %USERPROFILE%'
    Save-SetupChanges $path @{ 'Navidrome.Password'=$literal }
    Assert ((Read-Configuration $path).Navidrome.Password -ceq $literal) 'JSON credentials remain literal; variables and commands are never expanded'

    # Migrate supported legacy literals and the exact old default path expressions.
    $legacyPath = Join-Path $root 'legacy.ps1'
    $legacyJson = Join-Path $root 'legacy.json'
    $legacy = @'
@{
  Navidrome = @{ Url = 'https://legacy.invalid'; Username = 'sync'; Password = 'quoted''password'; AuthMode = 'TokenPassword'; AllowHttp = $false; TimeoutSeconds = 30 }
  Paths = @{
    StateFile = "$env:LOCALAPPDATA\Music-Sync\state\state.json"
    Workspace = "$env:LOCALAPPDATA\Music-Sync\work"
    Reports = "$env:LOCALAPPDATA\Music-Sync\reports"
    Shortcut = [IO.Path]::Combine([Environment]::GetFolderPath('Desktop'), 'Music Sync.lnk')
  }
}
'@
    [IO.File]::WriteAllText($legacyPath, $legacy); Set-PrivateAcl $legacyPath
    Initialize-MusicSync -ConfigPath $legacyJson -ScriptPath $entry -Quiet
    $migrated = Read-Configuration $legacyJson
    Assert ($migrated.Navidrome.Password -ceq "quoted'password" -and $migrated.Navidrome.AllowHttp -eq $false) 'Legacy literals migrate with credentials/booleans intact'
    Assert ($migrated.Paths.Workspace -eq (Join-Path $env:LOCALAPPDATA 'Music-Sync/work')) 'Known legacy environment defaults migrate without evaluation'
    Assert ((Get-Content -LiteralPath $legacyPath -Raw) -ceq $legacy) 'Original legacy config is preserved'
    $marker = Join-Path $root 'executed.txt'
    $hostilePath = Join-Path $root 'hostile.ps1'
    [IO.File]::WriteAllText($hostilePath, ("@{ Password = `$(Set-Content -LiteralPath '" + $marker + "' -Value hacked) }"))
    Set-PrivateAcl $hostilePath
    $errorText = ''
    try { [void](Convert-LegacyConfiguration $hostilePath) } catch { $errorText = $_.Exception.Message }
    Assert ($errorText -match 'script logic' -and -not (Test-Path -LiteralPath $marker)) 'Legacy scripts containing commands are rejected without execution'
    Write-Host "PASS: $script:Assertions setup assertions" -ForegroundColor Green
} finally {
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
    if ($root.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force }
    Remove-Module MusicSync.Setup,MusicSync -ErrorAction SilentlyContinue
}
