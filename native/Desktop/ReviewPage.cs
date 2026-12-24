using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MusicSync;

public sealed class ReviewPage : UserControl
{
    readonly MainWindow host;
    readonly Config? config;
    readonly StackPanel panel = new();
    readonly StackPanel details = new();
    readonly List<Song> queue = [];
    readonly Dictionary<string,string> membership = [];
    int index;

    public ReviewPage(MainWindow window)
    {
        host = window;
        config = host.Config;
        Content = new SmoothScrollViewer { Content = panel };
        panel.Children.Add(Ui.Text("Review matches", "Heading"));
        var actions = new WrapPanel { Margin = new Thickness(0,16,0,10) };
        actions.Children.Add(Ui.Action("Check matches again", () => host.Start(Mode.Reconcile)));
        panel.Children.Add(actions);
        if (config == null) { panel.Children.Add(Ui.Text("Save your settings first.", "Caption")); return; }
        var journal = Journal.Load(config);
        membership = journal.Membership();
        foreach (var source in journal.Snapshots.Where(s => !string.IsNullOrEmpty(s.Issue)))
            panel.Children.Add(Ui.Text($"{source.Name} — {source.Issue}", "Caption", 6));
        var excluded = journal.Tracks.Values.Where(s => s.Excluded).ToList();
        var current = journal.Current().ToHashSet();
        queue.AddRange(journal.Tracks.Values.Where(s => !s.Excluded && s.Stage != "Confirmed" && (current.Contains(s) || s.HandedOff)));
        if (excluded.Count > 0)
        {
            actions.Children.Add(Ui.Action($"Excluded tracks ({excluded.Count})", () => ShowExcluded(excluded), "Link"));
        }
        panel.Children.Add(details);
        ShowSong();
    }

    void ShowExcluded(List<Song> excluded)
    {
        var body = new StackPanel();
        var dialog = Ui.Dialog("Excluded tracks", body, 630);
        body.Children.Add(Ui.Text("Excluded tracks","Section"));
        body.Children.Add(Ui.Text("Restore songs to make them eligible for the next sync.", "Caption", 8));
        var list = new ListBox { ItemsSource = excluded, DisplayMemberPath = "Label", MaxHeight = 320,
            SelectionMode = SelectionMode.Multiple, Margin = new Thickness(0,16,0,16) };
        body.Children.Add(list);
        var buttons = new WrapPanel();
        void Restore(IEnumerable<Song> rows)
        {
            var ids = rows.Select(s => s.Track.Id).ToList();
            if (ids.Count == 0) return;
            Review.Exclude(config!, ids, false);
            dialog.Close();
            host.Go("Review");
        }
        buttons.Children.Add(Ui.Action("Restore selected", () => Restore(list.SelectedItems.Cast<Song>()), "Primary"));
        buttons.Children.Add(Ui.Action("Restore all", () => Restore(excluded)));
        body.Children.Add(buttons);
        dialog.ShowDialog();
    }

    void ShowSong()
    {
        details.Children.Clear();
        if (queue.Count == 0)
        {
            details.Children.Add(Ui.Text("No tracks waiting for review", "Section", 32));
            details.Children.Add(Ui.Text("Check matches to refresh the library without copying or importing music.", "Caption", 8));
            return;
        }
        var r = queue[index];
        void Move(int offset)
        {
            index = (index + offset + queue.Count) % queue.Count;
            ShowSong();
        }
        var bar = new DockPanel { Margin = new Thickness(0,6,0,4) };
        var paging = new WrapPanel();
        paging.Children.Add(Ui.Action("‹ Previous", () => Move(-1), "Link"));
        paging.Children.Add(Ui.Action("Skip for now ›", () => Move(1), "Link"));
        DockPanel.SetDock(paging, Dock.Right);
        if (queue.Count > 1) bar.Children.Add(paging);
        bar.Children.Add(Ui.Text($"{index+1} of {queue.Count}   ·   {r.Stage}", "Caption"));
        details.Children.Add(bar);
        if (membership.TryGetValue(r.Track.Id, out var names)) details.Children.Add(Ui.Text(names, "Caption"));
        details.Children.Add(Ui.Text(r.Label, "Section", 4));
        details.Children.Add(Ui.Text(string.IsNullOrWhiteSpace(r.Reason) ? "Ready to continue with Sync now." : r.Reason, "Caption", 6));
        if (r.Candidates.Length != 0)
        {
            var comparison = new StackPanel();
            if (r.Candidates.Length > 1)
            {
                var options = new ComboBox { ItemsSource = r.Candidates, SelectedIndex = 0, Margin = new Thickness(0,12,0,0) };
                System.Windows.Automation.AutomationProperties.SetName(options, "Candidate file");
                options.SelectionChanged += (_,_) => Compare(r, (string)options.SelectedItem, comparison);
                details.Children.Add(options);
            }
            details.Children.Add(comparison);
            Compare(r, r.Candidates[0], comparison);
            return;
        }
        var buttons = new WrapPanel { Margin = new Thickness(0,20,0,0) };
        if (r.HandedOff)
        {
            if (File.Exists(r.Import))
            {
                details.Children.Add(Ui.Text("Prepare a named copy, drag only that file into Apple Music, then check matches again. Your submitted file stays intact until verified.", null, 16));
                buttons.Children.Add(Ui.Action("Prepare manual copy", () =>
                    Ui.Reveal(Review.PrepareManual(config!,r.Track.Id)), "Primary"));
            }
            else if (File.Exists(r.Output))
            {
                buttons.Children.Add(Ui.Action("Restore deleted submission", () =>
                {
                    if (!Ui.Confirm("Restore this track?", "Only proceed if you deleted this song from Apple Music. A delayed import can cause a duplicate.\n\n" + r.Label, "RESTORE")) return;
                    Review.Restore(config!,r.Track.Id,"RESTORE");
                    host.Go("Review");
                }));
            }
        }
        else if (r.Stage == "Failed")
        {
            buttons.Children.Add(Ui.Action("Exclude from future syncs", () =>
            {
                Review.Exclude(config!, [r.Track.Id], true);
                host.Go("Review");
            }));
            buttons.Children.Add(Ui.Action("Open settings", () => host.Go("Settings"), "Link"));
        }
        if (r.Eligible) buttons.Children.Add(Ui.Action("Sync eligible tracks", () => host.Start(Mode.Sync), "Primary"));
        details.Children.Add(buttons);
    }

    async void Compare(Song song, string path, StackPanel container)
    {
        container.Children.Clear();
        var loading = Ui.Text("Reading the managed file…","Caption",16);
        container.Children.Add(loading);
        try
        {
            ImportsGuard(path);
            var c = config!;
            var media = await Task.Run(() =>
            {
                c.Validate(duplicatesOnly: true);
                return Audio.ProbeAsync(c, path, default);
            });
            if (!container.Children.Contains(loading)) return;
            container.Children.Clear();
            var rows = new StackPanel();
            var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                Padding = new Thickness(20,14,20,14), Child = rows, Margin = new Thickness(0,17,0,10) };
            card.SetResourceReference(Border.BackgroundProperty, "Surface");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            void Row(string field, string original, string copy, bool highlight = false)
            {
                var grid = new Grid { Margin = new Thickness(0,7,0,7) };
                foreach (double ratio in new[] { .72,1.08,1.1 }) grid.ColumnDefinitions.Add(new() { Width = new GridLength(ratio,GridUnitType.Star) });
                grid.Children.Add(Ui.Text(field,"Caption"));
                var left = Ui.Text(original);
                var right = Ui.Text(copy);
                left.Margin = new Thickness(0,0,12,0);
                right.FontWeight = left.FontWeight = FontWeights.SemiBold;
                if (highlight) right.SetResourceReference(TextBlock.ForegroundProperty, "Error");
                Grid.SetColumn(left,1);
                Grid.SetColumn(right,2);
                grid.Children.Add(left);
                grid.Children.Add(right);
                rows.Children.Add(grid);
            }
            var t = song.Track;
            string Tag(string name) => media.Tags.GetValueOrDefault(name, "—");
            static string Duration(double s) => $"{(int)s/60}:{(int)s%60:00}";
            Row("Track details", "Navidrome", "Apple Music");
            Row("Title",t.Title,Tag("title"),t.Title != Tag("title"));
            Row("Artist",t.Artist,Tag("artist"),t.Artist != Tag("artist"));
            Row("Album",t.Album,Tag("album"),t.Album != Tag("album"));
            Row("Length",Duration(t.Duration),Duration(media.Duration));
            Row("Disc / track",$"{t.DiscNumber} / {t.Number}",$"{Tag("disc")} / {Tag("track")}");
            container.Children.Add(card);
            container.Children.Add(Ui.Action("Show Apple Music file in Explorer", () => Ui.Reveal(path), "Link"));
            container.Children.Add(Ui.Text("Is this the same recording?", "Section", 14));
            var confirm = new Button { Content = "Confirm existing copy", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,10,0,0) };
            confirm.SetResourceReference(StyleProperty, "Primary");
            confirm.Click += async (_,_) =>
            {
                confirm.IsEnabled = false;
                try
                {
                    await Task.Run(() => Review.ConfirmAsync(c, t.Id, path));
                    host.Go("Review");
                }
                catch (Exception ex) { Ui.Error(ex); confirm.IsEnabled = true; }
            };
            container.Children.Add(confirm);
        }
        catch (Exception e) { loading.Text = e.Message; }
    }

    void ImportsGuard(string path)
    {
        if (!Paths.Within(path, config!.AppleMusic.MediaFolder) || Paths.Within(path, config.AppleMusic.ImportFolder))
            throw new InvalidDataException("The candidate is outside the managed library.");
        Paths.Safe(path);
    }
}
