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
$path = Join-Path $root 'Music-Sync.Config.ps1'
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
    $text = Get-Content (Join-Path $PSScriptRoot '../Music-Sync.Config.example.ps1') -Raw
    $updated = Set-ConfigurationTextValue $text 'Navidrome.Password' $secret
    $updated = Set-ConfigurationTextValue $updated 'AppleMusic.CopySettingConfirmed' $true
    $config = & ([scriptblock]::Create($updated))
    Assert ($config.Navidrome.Password -ceq $secret) 'Password characters survive literal serialization without execution'
    Assert $config.AppleMusic.CopySettingConfirmed 'Boolean config values round-trip'
    Assert ($updated -match '# Example:' -and $updated.Contains('$env:LOCALAPPDATA')) 'Comments, examples and unrelated expressions preserved'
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
    $newPath = Join-Path $root 'new/Config.ps1'
    Set-Answers @('https://fixture.invalid','user',$secret,'playlist','M:\Library','/music/','C:\fixture\media','C:\fixture\media\import','y')
    $captured = & { $script:ready = Initialize-GuidedConfiguration $newPath $entry } 6>&1 | Out-String
    $config = Read-Configuration $newPath
    Assert ($script:ready -and $config.Source.ApiPathPrefix -eq '/music/') 'New config is created and filled by the wizard'
    Assert ($config.Navidrome.Password -ceq $secret -and -not $captured.Contains($secret)) 'Password is saved but never printed'
    Assert-PrivateAcl $newPath
    Assert (@(Get-ChildItem -LiteralPath $root -Recurse -Filter '*.tmp').Count -eq 0) 'No credential temp files remain'
    Write-Host "PASS: $script:Assertions setup assertions" -ForegroundColor Green
} finally {
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.test-work')).TrimEnd('\') + '\'
    if ($root.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force }
    Remove-Module MusicSync.Setup,MusicSync -ErrorAction SilentlyContinue
}
