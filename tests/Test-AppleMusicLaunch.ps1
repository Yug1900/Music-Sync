#Requires -Version 7.0
# Interactive Windows check. Opens, restores and closes the installed Apple Music app.
$ErrorActionPreference = 'Stop'
if (Get-Process AppleMusic -ErrorAction SilentlyContinue) { throw 'Close Apple Music before running this check.' }
$target = Get-StartApps | Where-Object Name -eq 'Apple Music' | Select-Object -First 1
if (!$target) { throw 'Apple Music is not installed.' }
Add-Type -Path "$PSScriptRoot/../src/AppleMusicLauncher.cs"
Add-Type -Name LaunchCheck -Namespace MusicSync -MemberDefinition @'
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr window, int command);
'@
function Start-TestPlayer {
    [MusicSync.AppleMusicLauncher]::StartAsync('AppleMusic', "shell:AppsFolder\$($target.AppID)",
        [Threading.CancellationToken]::None).GetAwaiter().GetResult()
}
$player = Start-TestPlayer
if (!$player) { throw 'Could not identify the launched player.' }
try {
    Start-Sleep -Seconds 3
    $player.Refresh()
    $window = $player.MainWindowHandle
    if (![MusicSync.LaunchCheck]::IsIconic($window)) { throw 'Apple Music did not stay minimized.' }
    [void][MusicSync.LaunchCheck]::ShowWindowAsync($window, 9) # SW_RESTORE
    Start-Sleep -Milliseconds 500
    if ([MusicSync.LaunchCheck]::IsIconic($window)) { throw 'Could not restore Apple Music.' }
    if (Start-TestPlayer) { throw 'Launcher claimed an existing player.' }
    Start-Sleep -Milliseconds 500
    if ([MusicSync.LaunchCheck]::IsIconic($window)) { throw 'Launcher minimized an existing player.' }
    'Minimized startup and existing window checks passed.'
} finally {
    if (!$player.HasExited) { [void]$player.CloseMainWindow() }
    $player.Dispose()
}
