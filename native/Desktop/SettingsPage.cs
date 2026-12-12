using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using Microsoft.Win32;

namespace MusicSync;

public sealed class SettingsPage : UserControl
{
    private readonly string configPath;
    private readonly Action saved;
    private readonly Config config;
    private readonly bool readable;
    private StackPanel fields = null!;
    private readonly List<Action> read = [];
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) };
    private readonly ComboBox playlists = new() { Visibility = Visibility.Collapsed, MinWidth = 140, MaxWidth = 320 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBox playlistName;
    private string storedPassword;
    private bool dirty;
    private bool checking;

    public SettingsPage(string configPath, Action saved, Action chooseConfig)
    {
        this.configPath = configPath;
        this.saved = saved;
        string? loadError = null;
        try
        {
            var attributes = File.GetAttributes(configPath);
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException("Choose a JSON settings file.");
            config = Config.Load(configPath);
            readable = true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            config = new Config();
            readable = true;
        }
        catch (Exception ex)
        {
            config = new Config();
            loadError = ex.Message;
        }

        var layout = new DockPanel { MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Stretch };
        var header = new StackPanel();
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        AutomationProperties.SetName(tabs, "Settings sections");
        var body = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(body);
        Content = layout;

        var sections = new List<(Button Tab, StackPanel Fields)>();
        void Select(Button tab, StackPanel page)
        {
            foreach (var section in sections)
            {
                bool active = section.Tab == tab;
                section.Tab.SetResourceReference(StyleProperty, active ? "Primary" : "Link");
                AutomationProperties.SetItemStatus(section.Tab, active ? "Selected" : "");
            }

            if (body.Content != page)
            {
                body.Content = page;
                body.ScrollToTop();
            }
        }

        void Tab(string label)
        {
            var page = new StackPanel { Margin = new Thickness(0, 0, 12, 12) };
            var tab = new Button { Content = label, Margin = new Thickness(0, 2, 8, 2), MinWidth = 76 };
            tab.SetResourceReference(StyleProperty, "Link");
            tab.Click += (_, _) => Select(tab, page);
            sections.Add((tab, page));
            tabs.Children.Add(tab);
            fields = page;
        }
        Unloaded += (_, _) => lifetime.Cancel();
        bool setup = string.IsNullOrWhiteSpace(config.PlaylistName);
        header.Children.Add(Label(setup ? "Set up Music Sync" : "Settings", "Heading"));
        header.Children.Add(Label(configPath, "Caption"));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var save = Button("Save settings", Save);
        save.SetResourceReference(StyleProperty, "Primary");
        var check = Button("Check setup", async () => await CheckAsync(false));
        save.IsEnabled = check.IsEnabled = readable;
        actions.Children.Add(save);
        actions.Children.Add(check);
        var choose = Button("Choose config", chooseConfig);
        choose.SetResourceReference(StyleProperty, "Link");
        actions.Children.Add(choose);
        header.Children.Add(actions);
        header.Children.Add(status);
        header.Children.Add(tabs);
        if (loadError is not null)
            SetStatus(loadError, error: true);
        else if (setup)
            SetStatus("Test the server and select a playlist. You can save settings before setup is complete.");

        Tab("Server");
        Edit("Server URL", config.Navidrome.Url, value => config.Navidrome.Url = value);
        Edit("Username", config.Navidrome.Username, value => config.Navidrome.Username = value);
        storedPassword = config.Navidrome.Password;
        var password = new PasswordBox();
        var clear = new CheckBox { Content = "Clear stored password", Margin = new Thickness(0, 4, 0, 0) };
        password.PasswordChanged += (_, _) => dirty = true;
        clear.Checked += (_, _) => { dirty = true; password.IsEnabled = false; };
        clear.Unchecked += (_, _) => { dirty = true; password.IsEnabled = true; };
        Row("Password", password);
        fields.Children.Add(clear);
        if (config.Navidrome.Password.Length != 0)
            Caption("Leave the password field blank to keep the stored password.");
        read.Add(() =>
        {
            if (clear.IsChecked == true)
                config.Navidrome.Password = "";
            else
                config.Navidrome.Password = password.Password.Length == 0 ? storedPassword : password.Password;
        });

        playlistName = Edit("Exact playlist name", config.PlaylistName, value => config.PlaylistName = value);
        var playlistTools = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(playlists, "Available playlists");
        playlists.SelectionChanged += (_, _) =>
        {
            if (playlists.SelectedItem is string name)
                playlistName.Text = name;
        };
        var connection = Button("Test connection and load playlists", async () => await CheckAsync(true));
        connection.IsEnabled = readable;
        playlistTools.Children.Add(connection);
        playlistTools.Children.Add(playlists);
        fields.Children.Add(playlistTools);
        Edit("Authentication mode", config.Navidrome.AuthMode, value => config.Navidrome.AuthMode = value);
        Toggle("Allow HTTP", config.Navidrome.AllowHttp, value => config.Navidrome.AllowHttp = value);
        Number("Request timeout (seconds)", config.Navidrome.TimeoutSeconds, value => config.Navidrome.TimeoutSeconds = value, 1);

        connectionFields.AddRange(read);
        Tab("Folders");
        Folder("Source library folder", config.Source.Root, value => config.Source.Root = value);
        Edit("API path prefix", config.Source.ApiPathPrefix, value => config.Source.ApiPathPrefix = value);
        Section("Apple Music");
        Folder("Apple Music media folder", config.AppleMusic.MediaFolder, value => config.AppleMusic.MediaFolder = value);
        Folder("Automatically Add to Apple Music folder", config.AppleMusic.ImportFolder, value => config.AppleMusic.ImportFolder = value);
        Toggle("I enabled Copy files to Media folder when adding to library",
            config.AppleMusic.CopySettingConfirmed, value => config.AppleMusic.CopySettingConfirmed = value);
        Caption("Find the media folder and copy setting in Apple Music > Settings > Files.");
        var launch = Edit("Apple Music launch target", config.AppleMusic.LaunchTarget, value => config.AppleMusic.LaunchTarget = value);
        fields.Children.Add(Button("Find Apple Music", () =>
        {
            try
            {
                string target = WindowsIntegration.DiscoverAppleMusic();
                if (target.Length == 0)
                    SetStatus("Apple Music could not be located. You can open it manually before an import.", error: true);
                else
                    launch.Text = target;
            }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        }));
        Edit("Apple Music process name", config.AppleMusic.ProcessName, value => config.AppleMusic.ProcessName = value);
        Number("Batch verification wait (seconds)", config.AppleMusic.WaitSeconds, value => config.AppleMusic.WaitSeconds = value, 180, 300);

        Tab("Advanced");
        Section("Tools");
        FilePicker("FFmpeg executable", config.Tools.FFmpeg, value => config.Tools.FFmpeg = value);
        FilePicker("FFprobe executable", config.Tools.FFprobe, value => config.Tools.FFprobe = value);
        Caption("Use an executable on PATH or choose its full path.");

        Section("Matching");
        Decimal("Duration tolerance (seconds)", config.Matching.DurationToleranceSeconds, value => config.Matching.DurationToleranceSeconds = value, 0, 10);
        string[] forms = ["FormC", "FormD", "FormKC", "FormKD"];
        var normalization = new ComboBox
        {
            ItemsSource = forms,
            SelectedItem = forms.FirstOrDefault(form => form.Equals(config.Matching.UnicodeNormalization, StringComparison.OrdinalIgnoreCase))
        };
        normalization.SelectionChanged += (_, _) => dirty = true;
        Row("Unicode normalization", normalization);
        read.Add(() =>
        {
            if (normalization.SelectedItem is not string form)
                throw new InvalidDataException("Choose FormC, FormD, FormKC, or FormKD normalization.");
            config.Matching.UnicodeNormalization = form;
        });
        Toggle("Ignore case", config.Matching.IgnoreCase, value => config.Matching.IgnoreCase = value);
        Toggle("Collapse whitespace", config.Matching.CollapseWhitespace, value => config.Matching.CollapseWhitespace = value);

        Tab("Storage");
        Edit("State file", config.Paths.StateFile, value => config.Paths.StateFile = value);
        Folder("Workspace", config.Paths.Workspace, value => config.Paths.Workspace = value);
        Folder("Reports", config.Paths.Reports, value => config.Paths.Reports = value);
        Edit("Shortcut path", config.Paths.Shortcut, value => config.Paths.Shortcut = value);
        Caption("Leave the shortcut path blank to use your Windows Desktop.");

        Section("Processing");
        Number("Copy workers", config.Processing.CopyWorkers, value => config.Processing.CopyWorkers = value, 1, 1);
        Number("Transcode workers", config.Processing.TranscodeWorkers, value => config.Processing.TranscodeWorkers = value, 1, 8);
        Number("Scan workers", config.Processing.ScanWorkers, value => config.Processing.ScanWorkers = value, 1, 8);
        Decimal("Additional free space (GiB)", config.Processing.ReserveGiB, value => config.Processing.ReserveGiB = value, 0);
        Number("Report retention (days)", config.Processing.ReportRetentionDays, value => config.Processing.ReportRetentionDays = value, 1);
        Select(sections[0].Tab, sections[0].Fields);
    }

    public bool CanLeave() => !dirty ||
        MessageBox.Show("Discard unsaved setting changes?", "Unsaved settings", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Save()
    {
        if (!readable || checking)
            return;
        try
        {
            Read();
            config.Save(configPath);
            storedPassword = config.Navidrome.Password;
            dirty = false;
            SetStatus("Settings saved.");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, error: true);
            return;
        }

        saved();
    }

    private async Task CheckAsync(bool connectionOnly)
    {
        if (!readable || checking)
            return;
        checking = true;
        try
        {
            SetStatus(connectionOnly ? "Connecting to Navidrome…" : "Checking the playlist, source, and tools…");
            Read(connectionOnly);
            var draft = config.Expanded();
            if (connectionOnly)
            {
                var names = await Navidrome.PlaylistsAsync(draft, lifetime.Token);
                playlists.ItemsSource = names;
                playlists.Visibility = names.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                SetStatus(names.Count == 0 ? "Connected. This account has no playlists." : "Connected. Choose the exact playlist from the list.");
            }
            else
            {
                var result = await Task.Run(async () =>
                {
                    draft.Validate();
                    var snapshot = await Navidrome.FetchAsync(draft, lifetime.Token);
                    if (snapshot.Entries.Count == 0)
                        return "The selected playlist is empty. Add a track to check source mapping.";
                    foreach (var entry in snapshot.Entries)
                    {
                        lifetime.Token.ThrowIfCancellationRequested();
                        try
                        {
                            if (File.Exists(await Paths.ResolveAsync(draft, entry, lifetime.Token)))
                                return "The playlist, an original FLAC, the tools, and the Apple Music folders are accessible.";
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { }
                    }
                    return "No track in the selected playlist mapped to an accessible original FLAC. Check the source folder and API path prefix.";
                }, lifetime.Token);
                SetStatus(result);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus(ex.Message, error: true); }
        finally { checking = false; }
    }

    private void Read(bool connectionOnly = false)
    {
        if (!connectionOnly)
        {
            foreach (var commit in read)
                commit();
            return;
        }
        foreach (var commit in connectionFields)
            commit();
    }

    private readonly List<Action> connectionFields = [];

    private void Section(string title)
    {
        var text = Label(title, "Section");
        text.Margin = new Thickness(0, 6, 0, 8);
        fields.Children.Add(text);
    }

    private void Caption(string text) => fields.Children.Add(Label(text, "Caption"));

    private static TextBlock Label(string text, string? style = null)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (style is not null)
            label.SetResourceReference(StyleProperty, style);
        return label;
    }

    private void SetStatus(string text, bool error = false)
    {
        status.Text = text;
        status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Error" : "Muted");
        if (FrameworkElementAutomationPeer.FromElement(status) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static Button Button(string title, Action action)
    {
        var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 8, 2) };
        button.Click += (_, _) => action();
        return button;
    }

    private void Row(string label, Control input, Button? browse = null)
    {
        fields.Children.Add(Label(label));
        AutomationProperties.SetName(input, label);
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 8) };
        if (browse is not null)
        {
            AutomationProperties.SetName(browse, "Browse for " + label);
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
        }
        row.Children.Add(input);
        fields.Children.Add(row);
    }

    private TextBox Edit(string label, string initial, Action<string> commit, Func<string?>? choose = null)
    {
        var input = new TextBox { Text = initial };
        input.TextChanged += (_, _) => dirty = true;
        read.Add(() => commit(input.Text));
        Row(label, input, choose is null ? null : Button("Browse…", () =>
        {
            if (choose() is string path)
                input.Text = path;
        }));
        return input;
    }

    private void Folder(string label, string value, Action<string> commit) => Edit(label, value, commit, () =>
    {
        var dialog = new OpenFolderDialog { Title = label };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    });

    private void FilePicker(string label, string value, Action<string> commit) => Edit(label, value, commit, () =>
    {
        var dialog = new OpenFileDialog { Title = label, CheckFileExists = true, Filter = "Windows executables (*.exe)|*.exe" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    });

    private void Toggle(string label, bool initial, Action<bool> commit)
    {
        var input = new CheckBox { Content = Label(label), IsChecked = initial, Margin = new Thickness(0, 6, 0, 8) };
        AutomationProperties.SetName(input, label);
        input.Checked += (_, _) => dirty = true;
        input.Unchecked += (_, _) => dirty = true;
        read.Add(() => commit(input.IsChecked == true));
        fields.Children.Add(input);
    }

    private void Number(string label, int initial, Action<int> commit, int min, int max = int.MaxValue)
    {
        Edit(label, initial.ToString(CultureInfo.CurrentCulture), text =>
        {
            if (!int.TryParse(text, out int value) || value < min || value > max)
                throw new InvalidDataException(min == max ? $"{label} must be {min}." :
                    $"{label} must be a whole number from {min} to {max}.");
            commit(value);
        });
    }

    private void Decimal(string label, double initial, Action<double> commit, double min, double max = double.MaxValue)
    {
        Edit(label, initial.ToString(CultureInfo.CurrentCulture), text =>
        {
            if (!double.TryParse(text, out double value) || !double.IsFinite(value) || value < min || value > max)
                throw new InvalidDataException(max == double.MaxValue ? $"{label} must be at least {min}." :
                    $"{label} must be between {min} and {max}.");
            commit(value);
        });
    }
}
