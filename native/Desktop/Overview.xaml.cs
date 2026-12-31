using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicSync;

public partial class Overview : UserControl
{
    readonly MainWindow window;
    string actionKey = "";
    string lastStage = "";
    DateTimeOffset stageStart;
    int stageBaseline;
    public Overview(MainWindow host)
    {
        InitializeComponent();
        window = host;
        SizeChanged += (_,_) =>
        {
            Art.Width = Art.Height = ActualWidth < 625 ? 68 : 104;
            Playlist.FontSize = Playlist.Text.Length > 28 ? 21 : ActualWidth < 625 ? 24 : 34;
        };
        var config = host.Config;
        Playlist.Text = config?.SourceSummary ?? "Set up Music-Sync";
        if (config?.Collections.Count > 0) Playlist.TextWrapping = TextWrapping.Wrap;
        Playlist.ToolTip = Playlist.Text;
        if (config != null) _ = LoadArtAsync(config);
        HistoryView.Populate(Recent, config, true);
    }

    async Task LoadArtAsync(Config config)
    {
        try
        {
            Cover.Source = await Task.Run(() =>
            {
                var source = Journal.Load(config).Current().FirstOrDefault(s => s.Stage == "Confirmed" &&
                    Paths.Within(s.Destination, config.AppleMusic.MediaFolder) && File.Exists(s.Destination))?.Destination;
                if (source == null) return null;
                Paths.Safe(source);
                using var bytes = new MemoryStream(Mp4MetadataV2.ReadCover(source));
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 232;
                bmp.StreamSource = bytes;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            });
        }
        catch { /* The illustrated cover remains when local artwork is unavailable. */ }
    }

    void Schedule(object sender, RoutedEventArgs e) => window.Go("Schedule");
    void History(object sender, RoutedEventArgs e) => window.Go("History");

    public void Show(Status state, string upcoming)
    {
        Upcoming.Text = upcoming + "   ›";
        bool setup = window.Config?.HasSources != true;
        bool waiting = state.Running && state.Stage == Engine.Waiting;
        bool counted = state.Running && state.Total > 0;
        string result = state.Result ?? "";
        string label = result switch { "Success" => "Up to date", "" => "Ready to sync", "Failed" => "Sync needs attention", _ => result };
        Stage.Text = state.Running ? state.Stage == "Scanning library" ? "Scanning Apple Music" : state.Stage :
            setup ? "Finish setting up" : label;
        StageIcon.Text = state.Running ? "\uE895" : setup || result is "Needs attention" or "Failed" ? "\uE7BA" : "\uE930";
        StageIcon.SetResourceReference(TextBlock.ForegroundProperty, !state.Running && result is ("Failed" or "Needs attention") ? "Error" : "Accent");
        Meter.Visibility = state.Running ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = state.Running && !counted;
        Progress.Value = counted ? Math.Clamp((double)(state.Current ?? 0) / state.Total!.Value * 100, 0, 100) : 0;
        Percent.Text = counted ? $"{Progress.Value:0}%" : "";
        var elapsed = DateTimeOffset.Now - (state.Started ?? DateTimeOffset.Now);
        Elapsed.Text = state.Started == null ? "" : $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00} elapsed";
        if (state.Stage != lastStage || !state.Running)
        {
            lastStage = state.Stage;
            stageStart = DateTimeOffset.Now;
            stageBaseline = state.Current ?? 0;
        }
        var interval = DateTimeOffset.Now - stageStart;
        if (counted && state.Current - stageBaseline >= 5 && state.Current < state.Total && interval.TotalSeconds >= 5)
        {
            var remaining = interval.TotalSeconds * (state.Total - state.Current) / (state.Current - stageBaseline);
            Elapsed.Text += remaining < 60 ? "   ·   <1 min left" : $"   ·   ~{Math.Ceiling(remaining!.Value / 60)} min left";
        }
        Counter.Text = counted ? $"{state.Current ?? 0} of {state.Total} {state.Unit}" : waiting ? state.Detail : state.Stage;
        string background = window.TrayAvailable ? "You can close this window. Sync will continue in the tray." : "Keep this window open until the run finishes.";
        Detail.Text = state.Running ? (!waiting && !string.IsNullOrEmpty(state.Detail) ? state.Detail : background) :
            setup ? window.ConfigError ?? "Choose playlists, songs, albums or artists in Sources." :
            !string.IsNullOrEmpty(state.Detail) ? state.Detail : "Preview your selections or sync missing songs to Apple Music.";
        var key = $"{state.Running}-{setup}-{waiting}-{result}";
        if (key == actionKey) return;
        actionKey = key;
        Actions.Children.Clear();
        if (waiting) Actions.Children.Add(Ui.Action("Verify now", App.Runner.VerifyNow));
        else if (!state.Running)
        {
            if (setup) Actions.Children.Add(Ui.Action("Choose sources", () => window.Go("Sources"), "Primary"));
            else
            {
                Actions.Children.Add(Ui.Action("Sync now", () => window.Start(Mode.Sync), "Primary"));
                Actions.Children.Add(Ui.Action("Preview", () => window.Start(Mode.Preview)));
                if (result is "Needs attention" or "Failed")
                    Actions.Children.Add(Ui.Action("Review issues", () => window.Go("Review"), "Link"));
            }
        }
        Actions.Visibility = Actions.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
