using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MusicSync;

internal sealed class PurgeBinPage : UserControl
{
    public PurgeBinPage(MainWindow host, Action saved)
    {
        var bin = new PurgeBin(App.ConfigPath);
        var songs = PurgeBin.Songs(Journal.Load(host.Config!));
        var layout = new DockPanel();
        Content = layout;
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(Ui.Text("Purge bin", "Heading"));
        header.Children.Add(Ui.Text("These Music-Sync imports lost their last source. They stay in Apple Music until you choose to remove them. Saving adds them to Individual Songs.", "Caption", 4));
        var tools = new WrapPanel { Margin = new Thickness(0,16,0,12) };
        header.Children.Add(tools);
        tools.Children.Add(Ui.Text("View by"));
        var view = new ComboBox { ItemsSource = new[] { SourceKind.Song, SourceKind.Album, SourceKind.Artist },
            SelectedIndex = 0, MinWidth = 120, Margin = new Thickness(10,0,16,4) };
        AutomationProperties.SetName(view, "View by");
        tools.Children.Add(view);
        tools.Children.Add(Ui.Action("Check sources again", () => host.Start(Mode.Reconcile), "Link"));
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var summary = Ui.Text("", "Caption", 10);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        footer.Children.Add(summary);
        var buttons = new WrapPanel { Margin = new Thickness(0,12,0,0) };
        footer.Children.Add(buttons);
        var list = new ListBox { DisplayMemberPath = "Label", SelectionMode = SelectionMode.Multiple };
        AutomationProperties.SetName(list, "Imports awaiting a decision");
        layout.Children.Add(list);

        List<Song> Selected() => list.SelectedItems.Cast<PurgeBin.Group>().SelectMany(g => g.Songs).DistinctBy(s => s.Track.Id).ToList();
        buttons.Children.Add(Ui.Action("Save as individual songs", () =>
        {
            using var guard = Lock();
            bin.Keep(Selected());
            saved();
            Reload();
        }, "Primary"));
        buttons.Children.Add(Ui.Action("Remove from Apple Music…", Remove));

        void Update()
        {
            var count = Selected().Count;
            buttons.IsEnabled = count > 0;
            summary.Text = songs.Count == 0 ? "No imports waiting for a decision." : $"Songs selected · {count} of {songs.Count}";
        }
        void Reload()
        {
            songs = PurgeBin.Songs(Journal.Load(host.Config!));
            Group();
        }
        void Group()
        {
            list.ItemsSource = PurgeBin.Groups(songs, (SourceKind)view.SelectedItem);
            Update();
        }
        view.SelectionChanged += (_, _) => Group();
        list.SelectionChanged += (_, _) => Update();
        Group();

        static IDisposable Lock() => App.Integration.TryLock("run.lock") ??
            throw new InvalidOperationException("Wait for the current sync to finish.");

        void Remove()
        {
            var selection = Selected();
            var names = string.Join("\n\n", selection.Select(s => $"{s.Label} · {s.Track.Album}\n{s.Destination}"));
            if (!Ui.Confirm($"Remove {selection.Count} song{(selection.Count == 1 ? "" : "s")} from Apple Music?",
                "This removes the selected imports from your library and playlists and can affect synced devices. Navidrome originals stay in place.\n\n" +
                "Leave Apple Music open, idle and in English. A temporary playlist can briefly play audio and replace your queue.\n\n" + names, "REMOVE")) return;
            using var guard = Lock();
            using var cancel = new CancellationTokenSource();
            var body = new StackPanel();
            var dialog = Ui.Dialog("Removing imports", body);
            body.Children.Add(Ui.Text("Checking sources and removing imports…", "Section"));
            var detail = Ui.Text("Leave Apple Music idle until verification finishes.", "Caption", 10);
            body.Children.Add(detail);
            void Stop()
            {
                cancel.Cancel();
                detail.Text = "Stopping. Review any open Apple Music prompts before continuing.";
            }
            var stop = Ui.Action("Stop remaining removals", Stop);
            stop.Margin = new Thickness(0,16,0,0);
            body.Children.Add(stop);
            bool running = true;
            dialog.Closing += (_, e) => { if (running) { e.Cancel = true; Stop(); } };
            dialog.Loaded += async (_, _) =>
            {
                try { await Task.Run(() => bin.RemoveAsync(selection, "REMOVE", cancel.Token)); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (Exception ex) { Ui.Error(ex); }
                finally { running = false; dialog.Close(); }
            };
            dialog.ShowDialog();
            Reload();
        }
    }
}
