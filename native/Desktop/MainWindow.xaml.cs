using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MusicSync;

public partial class MainWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    Forms.NotifyIcon? tray;
    System.Drawing.Icon? icon;
    TrayState trayState;
    readonly Forms.ToolStripMenuItem trayStatus = new() { Enabled = false };
    readonly Forms.ToolStripMenuItem traySchedule = new() { Enabled = false };
    Status state = new();
    string? lastFinished;
    string upcoming = "Checking…";
    string currentPage = "";
    DateTime checkSchedule;
    long nextRipple;
    bool localRun;
    bool quitting;
    public bool TrayAvailable => tray != null;
    public Config? Config { get; private set; }
    public string? ConfigError { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        ReadConfig();
        foreach (var nav in Navigation())
        {
            nav.CommandParameter = nav.ToolTip = nav.Content;
            System.Windows.Automation.AutomationProperties.SetName(nav, (string)nav.Content);
        }
        SizeChanged += (_,_) =>
        {
            bool narrow = ActualWidth < 850;
            Rail.Width = new GridLength(narrow ? 76 : 208);
            Brand.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            foreach (var nav in Navigation())
            {
                nav.Content = narrow ? "" : nav.CommandParameter;
            }
            Page.Margin = narrow ? new Thickness(18,24,16,18) : new Thickness(38,32,34,26);
        };
        Closing += (_,e) =>
        {
            if (quitting) return;
            e.Cancel = true;
            if (TrayAvailable) Hide(); else Quit();
        };
        Deactivated += (_, _) => IdleMotion(false);
        CreateTray();
        Go(Config == null ? "Settings" : Config.HasSources ? "Overview" : "Sources");
        timer.Tick += (_,_) => Tick();
        Tick();
        timer.Start();
        UpdateSchedule();
    }

    IEnumerable<Button> Navigation() => ((Grid)((Grid)Content).Children[0]).Children.OfType<StackPanel>()
        .SelectMany(x => x.Children.OfType<Button>());

    void ReadConfig()
    {
        ConfigError = null;
        Config = null;
        try { if (File.Exists(App.ConfigPath)) Config = MusicSync.Config.Load(App.ConfigPath).Expanded(); }
        catch (Exception ex) { ConfigError = ex.Message; }
    }

    public void Restore()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void CreateTray()
    {
        try
        {
            var menu = new Forms.ContextMenuStrip();
            void Item(string label, Action click) => menu.Items.Add(label, null, (_,_) => Dispatcher.Invoke(click));
            menu.Items.Add(trayStatus);
            menu.Items.Add(traySchedule);
            menu.Items.Add(new Forms.ToolStripSeparator());
            Item("Open Music-Sync", Restore);
            Item("Sync now", () => Start(Mode.Sync));
            Item("Schedule", () => { Restore(); Go("Schedule"); });
            Item("Settings", () => { Restore(); Go("Settings"); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            Item("Quit", Quit);
            trayState = TrayState.Ready;
            icon = TrayArtwork.Create(trayState);
            tray = new Forms.NotifyIcon { Text = "Music-Sync", Icon = icon, ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (_,_) => Dispatcher.Invoke(Restore);
        }
        catch { tray?.Dispose(); icon?.Dispose(); tray = null; }
    }

    void Quit()
    {
        if (localRun) { Restore(); MessageBox.Show(this, "Finish the interactive run before quitting. You can close to the tray.", "Music-Sync"); return; }
        if (Page.Content is SettingsPage settings && !settings.CanLeave()) return;
        quitting = true;
        checking?.Cancel();
        timer.Stop();
        tray?.Dispose();
        icon?.Dispose();
        Application.Current.Shutdown();
    }

    async void UpdateSchedule()
    {
        checkSchedule = DateTime.Now.AddMinutes(1);
        try
        {
            var schedule = await Task.Run(App.Integration.GetSchedule);
            upcoming = !schedule.Exists ? "Set schedule" : !schedule.Enabled ? "Paused" :
                schedule.NextRun is DateTime next ? Ui.When(next) : "Scheduled";
            if (schedule.Enabled && schedule.GameMode) upcoming += " · when\u00A0idle";
            if (schedule.NextRun > DateTime.Now && schedule.NextRun < checkSchedule) checkSchedule = schedule.NextRun.Value.AddSeconds(1);
        }
        catch { upcoming = "Unavailable"; }
        Refresh();
    }

    void Tick()
    {
        try
        {
            if (App.Integration.ConsumeWindowRequest()) Restore();
            if (checkSchedule <= DateTime.Now) UpdateSchedule();
            var latest = App.Runner.Read();
            // The worker can still report the previous run while the UI shows "Checking settings".
            bool finished = latest.CompletedSince(lastFinished);
            if (lastFinished == null || finished) lastFinished = latest.Finished;
            if (!localRun || latest.Running || finished) state = latest;
            if (finished)
            {
                if (currentPage is "Overview" or "Review" or "History" or "Library" or "Purge bin") Go(currentPage);
                if (!IsActive && tray != null) tray.ShowBalloonTip(4500, "Music-Sync", state.Result + "  " + state.Detail, Forms.ToolTipIcon.Info);
                UpdateSchedule();
            }
            Refresh();
            timer.Interval = TimeSpan.FromMilliseconds(state.Running || localRun ? 350 : 1200);
            UpdateTick();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            state = new(Result: "Needs attention", Detail: "Cannot read sync status. " + e.Message);
            Refresh();
        }
    }

    bool MotionAllowed => IsVisible && WindowState != WindowState.Minimized &&
        SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    void IdleMotion(bool idle)
    {
        // Use the existing status poll to space out short animations, with no continuous render loop.
        long now = Environment.TickCount64;
        if (idle ? now < nextRipple : nextRipple == 0) return;
        nextRipple = idle ? now + 6000 : 0;
        for (int i = 0; i < Waveform.Children.Count; i++)
        {
            var bar = Waveform.Children[i];
            var scale = new ScaleTransform();
            bar.RenderTransform = scale;
            if (idle)
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(
                    i == 2 ? .72 : 1.32, TimeSpan.FromMilliseconds(550))
                {
                    BeginTime = TimeSpan.FromMilliseconds(i * 135),
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    AutoReverse = true, FillBehavior = FillBehavior.Stop
                });
        }
        if (Page.Content is Overview overview)
            overview.Glint.BeginAnimation(TranslateTransform.XProperty, idle ? new DoubleAnimation(
                104, TimeSpan.FromMilliseconds(1650))
            {
                BeginTime = TimeSpan.FromMilliseconds(620),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            } : null);
    }

    void Refresh()
    {
        IdleMotion(IsActive && MotionAllowed && !state.Running && !localRun);
        if (Page.Content is Overview overview) overview.Show(state, upcoming);
        if (tray == null) return;
        if (trayState != state.Tray())
        {
            var previous = icon;
            trayState = state.Tray();
            icon = TrayArtwork.Create(trayState);
            tray.Icon = icon;
            previous?.Dispose();
        }
        string activity = state.Activity();
        string schedule = upcoming switch
        {
            "Set schedule" => "No schedule",
            "Paused" => "Schedule paused",
            "Unavailable" => "Schedule unavailable",
            _ => "Next sync · " + upcoming
        };
        trayStatus.Text = activity;
        traySchedule.Text = schedule;
        string text = "Music-Sync · " + activity + (state.Running ? "" : " · " + schedule);
        if (text.Length > 63) text = text[..62] + "…";
        if (tray.Text != text) tray.Text = text;
    }

    public async void Start(Mode mode)
    {
        try
        {
            var previous = App.Runner.Read();
            if (localRun || previous.Running) { Restore(); Go("Overview"); return; }
            if (Page.Content is SettingsPage settings && !settings.CanLeave()) return;
            ReadConfig();
            if (Config == null) { Restore(); Go("Settings"); return; }
            if (!Go("Overview", true)) return;
            lastFinished = previous.Finished;
            localRun = true;
            state = new(true, "Checking settings");
            Refresh();
            try
            {
                if (mode == Mode.Sync && await Task.Run(() => Journal.Load(Config).CopyBehaviorValidated))
                {
                    App.Integration.StartWorker();
                    for (int i = 0; i < 50; i++)
                    {
                        await Task.Delay(100);
                        var reported = App.Runner.Read();
                        if (reported.Running || reported.CompletedSince(previous.Finished)) break;
                        if (i == 49) throw new IOException("The worker did not report its status. Check History before retrying.");
                    }
                }
                else
                {
                    await Task.Run(() => App.Runner.RunAsync(mode, (summary,count) => Dispatcher.Invoke(() =>
                    {
                        Restore();
                        return Ui.Confirm("First Apple Music import",
                            $"{summary.Success} songs already verified. {count} ready to import. {summary.NeedsReview} need review and {summary.Failed} failed.\n\n" +
                            "This will submit real files to Apple Music. Review the saved preview in History before continuing if unsure.", "IMPORT");
                    })));
                }
            }
            finally { localRun = false; Tick(); }
        }
        catch (Exception ex) { Restore(); Ui.Error(ex); }
    }

    void Navigate(object sender, RoutedEventArgs e) => Go((string)((Button)sender).CommandParameter);

    internal bool Go(string name, bool force = false)
    {
        if (!force && Page.Content is SettingsPage old && !old.CanLeave()) return false;
        try
        {
            if (name is "Sources" or "Library" or "Purge bin" && Config == null) name = "Settings";
            if (name is "Settings" or "Sources" && (localRun || state.Running)) throw new InvalidOperationException("Wait for the current run to finish before changing the configuration.");
            FrameworkElement next = name switch
            {
                "Overview" => new Overview(this),
                "Sources" => new SourcesPage(Config!, ReadConfig),
                "Library" => new LibraryPage(this),
                "Settings" => new SettingsPage(App.ConfigPath, () => { ReadConfig(); Go(Config?.HasSources == true ? "Overview" : "Sources", true); }, ChooseConfig),
                "Schedule" => new SchedulePage(App.Integration, UpdateSchedule),
                "History" => HistoryView.Create(this),
                "Review" => new ReviewPage(this),
                "Purge bin" => new PurgeBinPage(this, ReadConfig),
                _ => HelpPage()
            };
            next.SetResourceReference(ForegroundProperty, "Text");
            var links = Navigation().ToList();
            if (MotionAllowed && currentPage != name)
            {
                int Index(string page) => links.FindIndex(b => (string)b.CommandParameter == page);
                var slide = new TranslateTransform();
                next.RenderTransform = slide;
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(
                    Index(name) > Index(currentPage) ? 14 : -14, 0, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
                next.BeginAnimation(OpacityProperty, new DoubleAnimation(.3, 1, TimeSpan.FromMilliseconds(150))
                    { FillBehavior = FillBehavior.Stop });
            }
            Page.Content = next;
            currentPage = name;
            foreach (var nav in links) nav.FontWeight = (string)nav.CommandParameter == name ? FontWeights.SemiBold : FontWeights.Normal;
            Refresh();
            return true;
        }
        catch (Exception e) { Ui.Error(e); return false; }
    }

    void ChooseConfig()
    {
        if (Page.Content is SettingsPage settings && !settings.CanLeave()) return;
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Open settings in another window", Filter = "Music-Sync settings|*.json" };
        if (pick.ShowDialog(this) != true) return;
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(pick.FileName);
        Process.Start(info);
    }

    FrameworkElement HelpPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(Ui.Text("Help & preferences","Heading"));
        AddUpdates(panel);
        panel.Children.Add(Ui.Text("Appearance","Section",26));
        var choices = new WrapPanel { Margin = new Thickness(0,12,0,0) };
        foreach (var theme in new[] { "System", "Light", "Dark" })
            choices.Children.Add(Ui.Action(theme, () =>
            {
                File.WriteAllText(App.Preferences, theme);
                App.SetPalette(theme);
                Go("Help");
            }, App.Palette == theme ? "Primary" : null));
        panel.Children.Add(choices);
        panel.Children.Add(Ui.Text("Prepare your iPod","Section",26));
        panel.Children.Add(Ui.Text("1. In Apple Music > Settings > Files, enable copying to the media folder. In Music-Sync Settings, check the server and folders. Choose playlists, songs, albums or artists in Sources.\n\n" +
            "2. Preview compares your selections with local files. Sync now prepares missing songs and waits for Apple Music. Review lists uncertain matches and pending imports.\n\n" +
            "3. After verification, check space and selections in Apple Devices. Press Sync there to transfer music to your iPod.", null, 12));
        panel.Children.Add(Ui.Text("Diagnostics","Section",24));
        var verbose = new CheckBox { Content = "Include track paths and timing in future run reports", Margin = new Thickness(0,10,0,0), IsChecked = App.Runner.DetailedReports };
        verbose.Click += (_,_) =>
        {
            try { App.Runner.DetailedReports = verbose.IsChecked == true; }
            catch (Exception ex) { verbose.IsChecked = App.Runner.DetailedReports; Ui.Error(ex); }
        };
        panel.Children.Add(verbose);
        panel.Children.Add(Ui.Text("Windows shortcuts","Section",26));
        panel.Children.Add(Ui.Text("Closing hides the window to the tray. Quit ends the tray session. A scheduled sync can run while you are signed in, even with the app closed.", "Caption", 8));
        var links = new WrapPanel { Margin = new Thickness(0,14,0,0) };
        links.Children.Add(Ui.Action("Create Sync now shortcut", () =>
        {
            if (Config == null) throw new InvalidOperationException("Save your settings first.");
            App.Integration.CreateShortcut(Config.Paths.Shortcut);
            MessageBox.Show(this, "Shortcut created at " + Config.Paths.Shortcut,"Music-Sync");
        }));
        links.Children.Add(Ui.Action("Quit Music-Sync", Quit, "Link"));
        panel.Children.Add(links);
        return new SmoothScrollViewer { Content = panel };
    }
}
