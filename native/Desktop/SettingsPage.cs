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
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox playlists = new() { IsEditable = true, IsTextSearchEnabled = false };
    private readonly CancellationTokenSource lifetime = new();
    private string storedPassword;
    private bool dirty;
    internal bool HasChanges => dirty;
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

        var layout = new DockPanel { MaxWidth = 840 };
        var header = new StackPanel();
        var tabs = new WrapPanel { Margin = new Thickness(0, 10, 0, 16) };
        AutomationProperties.SetName(tabs, "Settings sections");
        var body = new SmoothScrollViewer();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var sections = new List<(Button Tab, StackPanel Fields)>();
        void Select(Button tab, StackPanel page)
        {
            foreach (var section in sections)
            {
                bool active = section.Tab == tab;
                section.Tab.SetResourceReference(ForegroundProperty, active ? "Accent" : "Muted");
                section.Tab.SetResourceReference(BackgroundProperty, active ? "Selected" : "Background");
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
            var page = new StackPanel { Margin = new Thickness(0, 0, 12, 8) };
            var tab = new Button { Content = label, Margin = new Thickness(0, 2, 6, 2) };
            tab.SetResourceReference(StyleProperty, "Link");
            tab.Padding = new Thickness(15, 7, 15, 7);
            tab.Click += (_, _) => Select(tab, page);
            sections.Add((tab, page));
            tabs.Children.Add(tab);
            fields = page;
        }

        void Options(string title, Action fill, bool expanded = false)
        {
            var parent = fields;
            fields = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
            var group = new Expander { Header = title, Content = fields, IsExpanded = expanded,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 2) };
            parent.Children.Add(group);
            fill();
            fields = parent;
        }

        Unloaded += (_, _) => lifetime.Cancel();
        bool setup = string.IsNullOrWhiteSpace(config.PlaylistName);
        header.Children.Add(Label(setup ? "Set up Music-Sync" : "Settings", "Heading"));
        header.Children.Add(tabs);

        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(body);
        Content = layout;
        var divider = new Border { Height = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "Border");
        footer.Children.Add(divider);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var actions = new WrapPanel();
        DockPanel.SetDock(actions, Dock.Right);
        var save = Button("Save settings", Save);
        save.SetResourceReference(StyleProperty, "Primary");
        var check = Button("Check setup", async () => await CheckAsync(false));
        save.IsEnabled = check.IsEnabled = readable;
        actions.Children.Add(check);
        actions.Children.Add(save);
        bar.Children.Add(actions);
        bar.Children.Add(status);
        footer.Children.Add(bar);
        if (loadError is not null)
            SetStatus(loadError, error: true);
        else if (setup)
            SetStatus("Connect to Navidrome, choose a playlist, then set up your folders.");

        Tab("Server");
        Section("Navidrome");
        Edit("Server URL", config.Navidrome.Url, value => config.Navidrome.Url = value);
        storedPassword = config.Navidrome.Password;
        var password = new PasswordBox();
        var clear = new CheckBox { Content = "Remove saved password", Margin = new Thickness(0, 6, 0, 6) };
        password.PasswordChanged += (_, _) => dirty = true;
        clear.Checked += (_, _) => { dirty = true; password.IsEnabled = false; };
        clear.Unchecked += (_, _) => { dirty = true; password.IsEnabled = true; };
        var server = fields;
        var credentials = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        server.Children.Add(credentials);
        fields = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        credentials.Children.Add(fields);
        Edit("Username", config.Navidrome.Username, value => config.Navidrome.Username = value);
        fields = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        credentials.Children.Add(fields);
        Row("Password", password);
        fields = server;
        if (storedPassword.Length != 0)
            Caption("Leave the password blank to keep your saved password.");
        read.Add(() => config.Navidrome.Password = clear.IsChecked == true ? "" :
            password.Password.Length == 0 ? storedPassword : password.Password);

        Section("Playlist");
        var connection = Button("Load playlists", async () => await CheckAsync(true));
        connection.IsEnabled = readable;
        playlists.Text = config.PlaylistName;
        playlists.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (playlists.IsLoaded) dirty = true; }));
        read.Add(() => config.PlaylistName = playlists.Text);
        Row("Choose a playlist or type its exact name", playlists, connection);

        Options("Connection options", () =>
        {
            const string token = "Username and password (token)";
            var auth = new ComboBox { ItemsSource = new[] { token },
                SelectedIndex = config.Navidrome.AuthMode.Equals("TokenPassword", StringComparison.OrdinalIgnoreCase) ? 0 : -1 };
            auth.SelectionChanged += (_, _) => dirty = true;
            Row("Authentication mode", auth);
            read.Add(() =>
            {
                if (auth.SelectedIndex != 0)
                    throw new InvalidDataException("Select token authentication under Server → Connection options.");
                config.Navidrome.AuthMode = "TokenPassword";
            });
            Toggle("Allow unencrypted HTTP on a trusted network", config.Navidrome.AllowHttp, value => config.Navidrome.AllowHttp = value);
            Number("Request timeout (seconds)", config.Navidrome.TimeoutSeconds, value => config.Navidrome.TimeoutSeconds = value, 1);
            if (storedPassword.Length != 0) fields.Children.Add(clear);
        }, !config.Navidrome.AuthMode.Equals("TokenPassword", StringComparison.OrdinalIgnoreCase));
        connectionFields.AddRange(read);

        Tab("Folders");
        Section("Original music");
        var mode = new ComboBox
        {
            ItemsSource = new[] { "SMB or local folder", "Navidrome (Subsonic)" },
            SelectedIndex = config.Source.DownloadFromNavidrome ? 1 : 0
        };
        Row("Download mode", mode);
        read.Add(() => config.Source.DownloadFromNavidrome = mode.SelectedIndex == 1);
        var folders = fields;
        var sourceFields = new StackPanel();
        void ShowSourceFields() => sourceFields.Visibility = mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSourceFields();
        mode.SelectionChanged += (_, _) => { dirty = true; ShowSourceFields(); };
        folders.Children.Add(sourceFields);
        fields = sourceFields;
        Folder("Source folder or network drive with your FLAC files", config.Source.Root, value => config.Source.Root = value);
        Options("Server path mapping", () =>
        {
            Caption("If Navidrome reports /music/Artist/Album, enter /music/ here. Leave blank for relative paths.");
            Edit("API path prefix (optional)", config.Source.ApiPathPrefix, value => config.Source.ApiPathPrefix = value);
        });
        fields = folders;
        var find = new Button { Content = "Find folders" };
        find.SetResourceReference(StyleProperty, "Link");
        Section("Apple Music", find);
        Caption("Check the media location in Apple Music → Settings → Files.");
        var media = Folder("Media folder", config.AppleMusic.MediaFolder, value => config.AppleMusic.MediaFolder = value);
        var import = Folder("Automatically Add to Apple Music", config.AppleMusic.ImportFolder, value => config.AppleMusic.ImportFolder = value);
        Toggle("I enabled “Copy files to Media folder when adding to library” in Apple Music",
            config.AppleMusic.CopySettingConfirmed, value => config.AppleMusic.CopySettingConfirmed = value);
        Toggle("Sync the Navidrome playlist in Apple Music (experimental)",
            config.AppleMusic.SyncPlaylist, value => config.AppleMusic.SyncPlaylist = value);
        Caption("Maintains a separate Music-Sync playlist. Requires Apple Music in English and an unlocked desktop. Its window may appear and music may play briefly before pausing.");

        find.Click += (_, _) =>
        {
            try
            {
                var pair = Config.AppleMusicSettings.FindFolders(media.Text, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
                if (import.Text.Length != 0 && !string.Equals(Environment.ExpandEnvironmentVariables(import.Text), pair.Import, StringComparison.OrdinalIgnoreCase)
                    && MessageBox.Show("Replace the import folder with " + pair.Import + "?", "Apple Music folders",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                media.Text = pair.Media;
                import.Text = pair.Import;
                SetStatus("Found both Apple Music folders. Check the paths before saving.");
            }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        };

        Tab("Advanced");
        Caption("The defaults work for most libraries. Expand a section to make changes.");
        Options("Settings file", () =>
        {
            Caption(configPath);
            fields.Children.Add(Button("Open another settings file…", chooseConfig));
        }, !readable);
        Options("Apple Music startup and verification", () =>
        {
            Caption("Leave the launch target blank if you open Apple Music yourself.");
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
            Caption("Music-Sync checks for imports as they arrive. After a successful sync, it closes Apple Music only if it opened it.");
            Number("Maximum import wait (seconds)", config.AppleMusic.WaitSeconds, value => config.AppleMusic.WaitSeconds = value, 180, 300);
        });
        Options("Audio tools", () =>
        {
            Caption("The installer includes both tools. Choose custom executables only if you need a different version.");
            var encoder = FilePicker("FFmpeg executable", config.Tools.FFmpeg, value => config.Tools.FFmpeg = value);
            var probe = FilePicker("FFprobe executable", config.Tools.FFprobe, value => config.Tools.FFprobe = value);
            fields.Children.Add(Button("Use default tools", () =>
            {
                var defaults = new Config.ToolSettings();
                encoder.Text = defaults.FFmpeg;
                probe.Text = defaults.FFprobe;
            }));
        });
        Options("Track matching", () =>
        {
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
        });
        Options("Local files and reports", () =>
        {
            Caption("The state file tracks prior imports. Changing it can cause duplicate submissions.");
            Edit("State file", config.Paths.StateFile, value => config.Paths.StateFile = value);
            Folder("Workspace", config.Paths.Workspace, value => config.Paths.Workspace = value);
            Folder("Reports", config.Paths.Reports, value => config.Paths.Reports = value);
            Edit("Shortcut path", config.Paths.Shortcut, value => config.Paths.Shortcut = value);
            Caption("Leave the shortcut path blank to use your Windows Desktop.");
        });
        Options("Processing", () =>
        {
            Number("Copy workers", config.Processing.CopyWorkers, value => config.Processing.CopyWorkers = value, 1, 1);
            Number("Transcode workers", config.Processing.TranscodeWorkers, value => config.Processing.TranscodeWorkers = value, 1, 8);
            Number("Scan workers", config.Processing.ScanWorkers, value => config.Processing.ScanWorkers = value, 1, 8);
            Decimal("Additional free space (GiB)", config.Processing.ReserveGiB, value => config.Processing.ReserveGiB = value, 0);
            Number("Report retention (days)", config.Processing.ReportRetentionDays, value => config.Processing.ReportRetentionDays = value, 1);
        });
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
                var previous = playlists.Text;
                playlists.ItemsSource = names;
                playlists.Text = previous;
                if (names.Count != 0 && playlists.IsVisible) playlists.IsDropDownOpen = true;
                SetStatus(names.Count == 0 ? "Connected. This account has no playlists." : "Connected. Choose the exact playlist from the list.");
            }
            else
            {
                var result = await Task.Run(async () =>
                {
                    draft.Validate();
                    var snapshot = await Navidrome.FetchAsync(draft, lifetime.Token);
                    if (snapshot.Entries.Count == 0)
                        return (Message: "The selected playlist is empty. Add a track to check the source.", Error: true);
                    if (draft.Source.DownloadFromNavidrome)
                    {
                        var sample = snapshot.Entries.FirstOrDefault(t => t.CanDownload);
                        if (sample == null) return (Message: "No FLAC original with a known file size in this playlist.", Error: true);
                        await Preparation.CheckDownloadAsync(draft, sample, lifetime.Token);
                        return (Message: "Navidrome downloads, tools and Apple Music folders are accessible.", Error: false);
                    }
                    foreach (var entry in snapshot.Entries)
                    {
                        lifetime.Token.ThrowIfCancellationRequested();
                        try
                        {
                            if (File.Exists(await Paths.ResolveAsync(draft, entry, lifetime.Token)))
                                return (Message: "Playlist, original FLAC, tools and Apple Music folders are accessible.", Error: false);
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { }
                    }
                    return (Message: "No original FLAC found. Check Folders → Source folder and Server path mapping.", Error: true);
                }, lifetime.Token);
                SetStatus(result.Message, result.Error);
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

    private void Section(string title, Button? action = null)
    {
        var text = Label(title, "Section");
        var row = new DockPanel { Margin = new Thickness(0, fields.Children.Count == 0 ? 0 : 14, 0, 6) };
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
        }
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text);
        fields.Children.Add(row);
    }

    private void Caption(string text)
    {
        var caption = Label(text, "Caption");
        caption.Margin = new Thickness(0, 0, 0, 9);
        fields.Children.Add(caption);
    }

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
            browse.Margin = new Thickness(10, 0, 0, 0);
            browse.Padding = new Thickness(14, 6, 14, 6);
            if (browse.Content is "Browse…") AutomationProperties.SetName(browse, "Browse for " + label);
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
        }
        row.Children.Add(input);
        fields.Children.Add(row);
    }

    private TextBox Edit(string label, string initial, Action<string> commit, Func<string, string?>? choose = null)
    {
        var input = new TextBox { Text = initial };
        if (choose is not null)
        {
            input.VerticalContentAlignment = VerticalAlignment.Center;
            input.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = input });
        }
        input.TextChanged += (_, _) => dirty = true;
        read.Add(() => commit(input.Text));
        Row(label, input, choose is null ? null : Button("Browse…", () =>
        {
            try { if (choose(input.Text) is string path) input.Text = path; }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        }));
        return input;
    }

    private TextBox Folder(string label, string value, Action<string> commit) => Edit(label, value, commit, current =>
    {
        var start = Environment.ExpandEnvironmentVariables(current);
        if (start.Length == 2 && start[1] == ':') start += @"\";
        var dialog = new OpenFolderDialog { Title = label, InitialDirectory = start };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FolderName : null;
    });

    private TextBox FilePicker(string label, string value, Action<string> commit) => Edit(label, value, commit, _ =>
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
