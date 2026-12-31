using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace MusicSync;

internal sealed class SourcesPage : UserControl
{
    Config config = Config.Load(App.ConfigPath);
    readonly Action saved;
    readonly StackPanel rows = new();
    readonly TextBlock status = Ui.Text("", "Caption", 10);
    readonly CancellationTokenSource lifetime = new();
    readonly Journal journal;
    readonly Button add;
    readonly Dictionary<SourceKind, Button> tabs = [];
    List<PlaylistSource> selected;
    SourceKind kind;

    public SourcesPage(Config expanded, Action saved)
    {
        this.saved = saved;
        journal = Journal.Load(expanded);
        selected = config.Selections(journal).ToList();
        var layout = new DockPanel();
        Content = layout;
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(Ui.Text("Sources", "Heading"));
        header.Children.Add(Ui.Text("Selections are saved for the next scheduled sync or Sync now.", "Caption", 4));
        var actions = new WrapPanel { Margin = new Thickness(0,18,0,0) };
        foreach (var tab in Enum.GetValues<SourceKind>())
        {
            tabs[tab] = Ui.Action(tab == SourceKind.Song ? "Individual Songs" : $"{tab}s", () => Show(tab));
            actions.Children.Add(tabs[tab]);
        }
        add = Ui.Action("Add playlist", () => { if (kind == SourceKind.Playlist) LoadPlaylists(); else Search(); }, "Primary");
        actions.Children.Add(add);
        header.Children.Add(actions);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        header.Children.Add(status);
        layout.Children.Add(new SmoothScrollViewer { Content = rows, Margin = new Thickness(0,12,0,0) });
        Unloaded += (_, _) => lifetime.Cancel();
        Show(SourceKind.Playlist);
        if (selected.Any(p => p.Id == "")) Loaded += (_, _) => LoadPlaylists(resolveOnly: true);
    }

    void Show(SourceKind tab)
    {
        kind = tab;
        add.Content = kind == SourceKind.Playlist ? "Add playlist" : "Search Navidrome";
        foreach (var (key, button) in tabs)
        {
            bool active = key == kind;
            button.SetResourceReference(BackgroundProperty, active ? "Selected" : "Background");
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Muted");
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
        rows.Children.Clear();
        if (kind is SourceKind.Album or SourceKind.Artist)
        {
            status.Text = kind == SourceKind.Artist
                ? "Each sync checks the artist’s albums and tracks credited to them, including guest appearances."
                : "Each sync checks the album for new songs. You can change how removals work for each album.";
            foreach (var item in config.Collections.Where(s => s.Kind == kind))
            {
                var previous = journal.Snapshots.FirstOrDefault(s => s.CollectionKey == item.Key);
                string detail = item.CountRemovals ? "Counting removals" : "Keeping removed songs selected";
                if (previous != null)
                {
                    detail += $"  ·  {previous.SelectedIds.Count()} selected";
                    if (previous.Issue != "") detail += $"  ·  {previous.Issue}";
                }
                string name = previous?.Name.Split(" · ", 2).Last() ?? item.Name;
                Row(name, detail, () => Save(collections: config.Collections.Where(s => s != item).ToList()), () => Edit(item, name));
            }
        }
        else if (kind == SourceKind.Song)
        {
            status.Text = "Individual songs go straight to your library. Remove a selection to stop syncing it here.";
            var missing = journal.Snapshots.FirstOrDefault(s => s.PlaylistId == "" && s.CollectionKey == "")?.UnavailableSongs.ToHashSet() ?? [];
            foreach (var track in config.IndividualSongs)
                Row(track.Title, $"{track.Artist}  ·  {track.Album}" + (missing.Contains(track.Id) ? "  ·  Unavailable last sync" : ""), () =>
                    Save(tracks: config.IndividualSongs.Where(t => t.Id != track.Id).ToList()));
        }
        else
        {
            status.Text = "All selected playlists add songs to the library. Auto-add also maintains a matching Apple Music playlist.";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in selected)
            {
                var previous = journal.Snapshots.FirstOrDefault(s => s.PlaylistId == item.Id && item.Id != "");
                var source = item with { Name = previous?.Name ?? item.Name };
                string detail = "Library only";
                if (source.AutoAdd)
                {
                    try
                    {
                        string name = PlaylistSync.DisplayName(source.Target);
                        detail = names.Add(name) ? $"Auto-add  ·  {name}" : "Choose a distinct Apple Music name";
                    }
                    catch (InvalidDataException ex) { detail = ex.Message; }
                }
                if (!string.IsNullOrEmpty(previous?.Issue)) detail += $"  ·  Last check — {previous.Issue}";
                Row(source.Name, detail, () => Save(selected.Where(p => p != item).ToList()),
                    () => Edit(source, item));
            }
        }
        if (rows.Children.Count == 0)
            rows.Children.Add(Ui.Text($"No {tabs[kind].Content.ToString()!.ToLowerInvariant()} selected", "Section", 14));
    }

    void Row(string title, string detail, Action remove, Action? edit = null)
    {
        var row = new DockPanel { Margin = new Thickness(0,10,8,10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        void Button(string name, Action action)
        {
            var button = Ui.Action(name, action, "Link");
            AutomationProperties.SetName(button, $"{name} {title}");
            actions.Children.Add(button);
        }
        if (edit != null) Button("Edit", edit);
        Button("Remove", () =>
        {
            if (MessageBox.Show($"Stop syncing “{title}” from this source? Unneeded imports go to the Purge bin for review. Nothing is deleted automatically.",
                "Remove source", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes) remove();
        });
        var text = new StackPanel();
        text.Children.Add(Ui.Text(title, "Section"));
        text.Children.Add(Ui.Text(detail, "Caption", 3));
        row.Children.Add(text);
        rows.Children.Add(row);
    }

    void Save(List<PlaylistSource>? sources = null, List<Track>? tracks = null, List<CollectionSource>? collections = null)
    {
        if (App.Runner.Read().Running) throw new InvalidOperationException("Wait for the sync to finish before editing sources.");
        sources ??= selected;
        if (sources.Any(p => p.Id == ""))
            throw new InvalidOperationException("Use Add playlist to identify your previous playlist or remove its selection first.");
        config = config.SaveSources(App.ConfigPath, sources, tracks ?? config.IndividualSongs, collections);
        selected = sources;
        saved();
        Show(kind);
    }

    async void LoadPlaylists(bool resolveOnly = false)
    {
        add.IsEnabled = false;
        status.Text = "Loading Navidrome playlists…";
        try
        {
            var available = await Navidrome.PlaylistsAsync(config, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            var pending = selected.FirstOrDefault(p => p.Id == "");
            if (pending != null)
            {
                var matches = available.Where(p => p.Name == pending.Name).ToList();
                if (matches.Count == 1) selected = [pending with { Id = matches[0].Id }];
                else { status.Text = "Previous playlist name is missing or ambiguous. Remove its selection and choose the correct playlist."; return; }
            }
            Show(kind);
            if (resolveOnly || kind != SourceKind.Playlist) return;
            var choices = available.Where(p => !selected.Any(s => s.Id == p.Id)).OrderBy(p => p.Name).ToList();
            if (choices.Count == 0) { status.Text = "No additional playlists available."; return; }
            var body = new StackPanel();
            var dialog = Ui.Dialog("Add playlist", body);
            body.Children.Add(Ui.Text("Navidrome playlists", "Section"));
            var list = new ListBox { MaxHeight = 320, Margin = new Thickness(0,12,0,16) };
            AutomationProperties.SetName(list, "Available playlists");
            var counts = choices.CountBy(p => p.Name).ToDictionary();
            foreach (var p in choices) list.Items.Add(counts[p.Name] > 1 ? $"{p.Name}  ·  {p.Id}" : p.Name);
            body.Children.Add(list);
            var choose = Ui.Action("Continue", () => dialog.DialogResult = true, "Primary");
            choose.IsEnabled = false;
            list.SelectionChanged += (_, _) => choose.IsEnabled = list.SelectedIndex >= 0;
            body.Children.Add(choose);
            if (dialog.ShowDialog() == true) Edit(choices[list.SelectedIndex], null);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { add.IsEnabled = true; }
    }

    void Edit(PlaylistSource source, PlaylistSource? original)
    {
        var body = new StackPanel();
        var dialog = Ui.Dialog(original == null ? "Add playlist" : "Edit playlist", body);
        body.Children.Add(Ui.Text(source.Name, "Section"));
        var toggle = new CheckBox { Content = "Auto-add playlist to Apple Music", IsChecked = source.AutoAdd, Margin = new Thickness(0,18,0,6) };
        body.Children.Add(toggle);
        body.Children.Add(Ui.Text("Requires an unlocked desktop and idle Apple Music in English. Playback may start briefly.", "Caption"));
        body.Children.Add(Ui.Text("Apple Music name (optional)", null, 18));
        var field = new TextBox { Text = source.AppleName, Margin = new Thickness(0,6,0,0) };
        AutomationProperties.SetName(field, "Apple Music name (optional)");
        body.Children.Add(field);
        var preview = Ui.Text("", "Caption", 8);
        body.Children.Add(preview);
        var save = Ui.Action(original == null ? "Add playlist" : "Save changes", () =>
        {
            var item = source with { AutoAdd = toggle.IsChecked == true, AppleName = field.Text.Trim() };
            Save(original == null ? [.. selected, item] : selected.Select(p => p == original ? item : p).ToList());
            dialog.Close();
        }, "Primary");
        save.Margin = new Thickness(0,18,0,0);
        body.Children.Add(save);
        void Preview()
        {
            field.IsEnabled = toggle.IsChecked == true;
            save.IsEnabled = true;
            if (!field.IsEnabled) { preview.Text = "Library only. Existing Apple Music playlists stay unchanged."; return; }
            try
            {
                string name = PlaylistSync.DisplayName(string.IsNullOrWhiteSpace(field.Text) ? source.Name : field.Text.Trim());
                if (selected.Any(p => p != original && p.AutoAdd && PlaylistSync.DisplayName(p.Target).Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Another source uses this name. Choose a different Apple Music name.");
                preview.Text = $"Appears as “{name}”. Leave blank to follow Navidrome.";
            }
            catch (InvalidDataException ex) { preview.Text = ex.Message; save.IsEnabled = false; }
        }
        toggle.Click += (_, _) => Preview();
        field.TextChanged += (_, _) => Preview();
        Preview();
        dialog.ShowDialog();
    }

    static CheckBox RemovalOption(StackPanel body, bool enabled)
    {
        var option = new CheckBox { Content = "Count removals", IsChecked = enabled, Margin = new Thickness(0,12,0,4) };
        body.Children.Add(option);
        body.Children.Add(Ui.Text("When songs leave this source, stop syncing them here. Imports no other source needs go to the Purge bin for review. Turn this off to keep syncing past selections.", "Caption"));
        return option;
    }

    void Edit(CollectionSource item, string name)
    {
        var body = new StackPanel();
        var dialog = Ui.Dialog($"Edit {kind.ToString().ToLowerInvariant()}", body);
        body.Children.Add(Ui.Text(name, "Section"));
        var option = RemovalOption(body, item.CountRemovals);
        var save = Ui.Action("Save changes", () =>
        {
            Save(collections: config.Collections.Select(s => s == item ? s with { CountRemovals = option.IsChecked == true } : s).ToList());
            dialog.Close();
        }, "Primary");
        save.Margin = new Thickness(0,18,0,0);
        body.Children.Add(save);
        dialog.ShowDialog();
    }

    void Search()
    {
        using var cancel = new CancellationTokenSource();
        var body = new StackPanel();
        var dialog = Ui.Dialog("Search Navidrome", body, 620);
        dialog.Closed += (_, _) => cancel.Cancel();
        string noun = kind.ToString().ToLowerInvariant();
        body.Children.Add(Ui.Text($"Search Navidrome for {noun}s", "Section"));
        var query = new TextBox { Margin = new Thickness(0,12,0,10) };
        AutomationProperties.SetName(query, kind == SourceKind.Song ? "Song, artist or album" : $"{kind} name");
        body.Children.Add(query);
        var hint = Ui.Text(kind == SourceKind.Song ? "Enter a song, artist or album." : $"Enter an {noun} name.", "Caption", 8);
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        var list = new ListBox { Height = 240, SelectionMode = SelectionMode.Extended, Margin = new Thickness(0,10,0,12) };
        AutomationProperties.SetName(list, "Search results");
        int offset = 0;
        string term = "";
        Button find = null!, more = null!;
        find = Ui.Action("Search", () => Find(false));
        more = Ui.Action("Load more", () => Find(true), "Link");
        var buttons = new WrapPanel();
        buttons.Children.Add(find);
        buttons.Children.Add(more);
        body.Children.Add(buttons);
        body.Children.Add(hint);
        body.Children.Add(list);
        var option = kind == SourceKind.Song ? null : RemovalOption(body, true);
        var submit = Ui.Action("Add", () =>
        {
            var chosen = list.SelectedItems.Cast<ListBoxItem>().Select(i => i.Tag);
            if (option == null)
                Save(tracks: config.IndividualSongs.Concat(chosen.Cast<Track>().Select(t => t.Selection())).DistinctBy(t => t.Id).ToList());
            else
                Save(collections: config.Collections.Concat(chosen.Cast<CollectionSource>()
                    .Select(s => s with { CountRemovals = option.IsChecked == true })).DistinctBy(s => s.Key).ToList());
            dialog.Close();
        }, "Primary");
        if (option != null) submit.Margin = new Thickness(0,16,0,0);
        submit.IsEnabled = more.IsEnabled = false;
        list.SelectionChanged += (_, _) => submit.IsEnabled = list.SelectedItems.Count > 0;
        body.Children.Add(submit);
        void Result(object item, string label, bool exists) => list.Items.Add(new ListBoxItem
            { Tag = item, IsEnabled = !exists, Content = label + (exists ? "   ·   Added" : "") });
        async void Find(bool append)
        {
            if (!find.IsEnabled) return;
            if (!append) { term = query.Text.Trim(); offset = 0; list.Items.Clear(); }
            find.IsEnabled = more.IsEnabled = query.IsEnabled = false;
            hint.Text = "Searching…";
            try
            {
                int count;
                if (kind == SourceKind.Song)
                {
                    var batch = await Navidrome.SearchAsync(config, term, offset, cancel.Token);
                    count = batch.Count;
                    foreach (var song in batch)
                        Result(song, $"{song.Title}   ·   {song.Artist}   ·   {song.Album}", config.IndividualSongs.Any(s => s.Id == song.Id));
                }
                else
                {
                    var batch = await Navidrome.SearchCollectionsAsync(config, kind, term, offset, cancel.Token);
                    count = batch.Count;
                    var names = batch.CountBy(s => s.Name).ToDictionary();
                    foreach (var item in batch)
                        Result(item, names[item.Name] > 1 ? $"{item.Name}   ·   {item.Id}" : item.Name,
                            config.Collections.Any(s => s.Key == item.Key));
                }
                offset += count;
                more.IsEnabled = count == Navidrome.PageSize;
                hint.Text = offset == 0 ? $"No {noun}s found." : $"Select one or more {noun}s to sync with your library.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { hint.Text = ex.Message; }
            finally { find.IsEnabled = query.IsEnabled = true; }
        }
        query.TextChanged += (_, _) =>
        {
            offset = 0;
            more.IsEnabled = false;
            list.Items.Clear();
        };
        query.KeyDown += (_, e) => { if (e.Key == Key.Enter) Find(false); };
        dialog.Loaded += (_, _) => query.Focus();
        dialog.ShowDialog();
    }
}
