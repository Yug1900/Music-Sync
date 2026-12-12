using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MusicSync;

public partial class MainWindow
{
    static readonly Version CurrentVersion = typeof(App).Assembly.GetName().Version!;
    const string PreferencesKey = @"HKEY_CURRENT_USER\Software\Music-Sync";
    const string InstallKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\Music-Sync.Wpf_is1";
    static bool Installed => Registry.GetValue(InstallKey, "InstallLocation", null) is string folder &&
        string.Equals(Path.Combine(folder, "Music-Sync.exe"), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    readonly bool installed = Installed;
    bool automatic = Registry.GetValue(PreferencesKey, "AutomaticUpdates", 1) is not 0;
    DateTime nextCheck = DateTime.UtcNow.AddSeconds(10);
    CancellationTokenSource? checking;
    UpdateRelease? ready;
    string updateMessage = "Checks on startup and daily while running.";
    TextBlock? updateInfo;
    Button? updateButton;
    string SetupPath => App.Integration.StatusPath + ".update.exe";

    void AddUpdates(StackPanel panel)
    {
        panel.Children.Add(Ui.Text($"Updates  ·  Version {CurrentVersion.ToString(3)}", "Section", 24));
        if (!installed)
        {
            panel.Children.Add(Ui.Text("Automatic updates are available in the installed version.", "Caption", 8));
            return;
        }
        var toggle = new CheckBox { Content = "Automatically update while idle in the tray",
            IsChecked = automatic, Margin = new Thickness(0, 12, 0, 0) };
        toggle.Click += (_, _) =>
        {
            try
            {
                bool enabled = toggle.IsChecked == true;
                Registry.SetValue(PreferencesKey, "AutomaticUpdates", enabled ? 1 : 0);
                automatic = enabled;
                if (enabled) nextCheck = DateTime.UtcNow;
                else checking?.Cancel();
                ShowUpdate(enabled ? "Automatic updates are on." : "Automatic updates are off.");
            }
            catch (Exception e) { toggle.IsChecked = automatic; Ui.Error(e); }
        };
        panel.Children.Add(toggle);
        updateInfo = Ui.Text("", "Caption", 8);
        panel.Children.Add(updateInfo);
        updateButton = Ui.Action("", () =>
        {
            if (ready != null) InstallUpdate();
            else _ = CheckUpdatesAsync();
        });
        updateButton.HorizontalAlignment = HorizontalAlignment.Left;
        updateButton.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(updateButton);
        ShowUpdate(!automatic && ready == null && checking == null ? "Automatic updates are off." : updateMessage);
    }

    void ShowUpdate(string message)
    {
        updateMessage = message;
        if (updateInfo == null || updateButton == null) return;
        updateInfo.Text = message;
        updateButton.IsEnabled = checking == null;
        updateButton.Content = ready == null ? "Check for updates" : $"Install {ready.Version} and restart";
    }

    void UpdateTick()
    {
        if (!installed || !automatic || quitting || checking != null || localRun || state.Running ||
            DateTime.UtcNow < nextCheck) return;
        if (ready == null) _ = CheckUpdatesAsync();
        else if (!IsVisible && !IsActive && OwnedWindows.Count == 0 &&
            Page.Content is not SettingsPage { HasChanges: true } and not SchedulePage { HasChanges: true })
            InstallUpdate();
    }

    async Task CheckUpdatesAsync()
    {
        if (checking != null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        checking = timeout;
        nextCheck = DateTime.UtcNow.AddHours(24);
        ShowUpdate("Checking GitHub for a new version…");
        try
        {
            File.Delete(SetupPath);
            var release = await Updates.LatestAsync(CurrentVersion, timeout.Token);
            if (release == null) { ShowUpdate("Music-Sync is up to date."); return; }
            ShowUpdate($"Downloading Music-Sync {release.Version} ({release.Size / 1_000_000} MB)…");
            await Updates.DownloadAsync(release, SetupPath, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            ready = release;
            nextCheck = DateTime.UtcNow;
            ShowUpdate(automatic ? "Verified. Close to the tray to update when idle." : "Verified and ready to install.");
        }
        catch (OperationCanceledException) when (!automatic || quitting)
        {
            ShowUpdate("Update check cancelled.");
        }
        catch (Exception ex)
        {
            nextCheck = DateTime.UtcNow.AddHours(1);
            ShowUpdate(ex is InvalidDataException ? ex.Message : "Couldn’t check or download updates. Try again later.");
        }
        finally
        {
            checking = null;
            ShowUpdate(updateMessage);
        }
    }

    void InstallUpdate()
    {
        if (ready == null || quitting) return;
        nextCheck = DateTime.UtcNow.AddMinutes(1);
        try
        {
            if (localRun || App.Runner.Read().Running)
            {
                ShowUpdate("Waiting for the current run to finish.");
                return;
            }
            // Hold a read-only handle through launch so the verified file cannot be replaced.
            using var setup = File.OpenRead(SetupPath);
            if (Convert.ToHexStringLower(SHA256.HashData(setup)) != ready.Digest)
                throw new InvalidDataException("Installer changed after download.");
            var start = new ProcessStartInfo(SetupPath) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=" + (IsVisible ? "window" : "tray"),
                                        "/PROFILE=" + App.ConfigPath }) start.ArgumentList.Add(arg);
            if (!((App)Application.Current).StartInstaller(start))
            {
                ShowUpdate("Waiting for other Music-Sync windows and workers to exit.");
                return;
            }
            Quit();
        }
        catch (Exception)
        {
            ready = null;
            nextCheck = DateTime.UtcNow.AddHours(1);
            ShowUpdate("Couldn’t start the verified update. Check for updates again.");
        }
    }
}
