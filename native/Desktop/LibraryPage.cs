using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MusicSync;

internal sealed class LibraryPage : UserControl
{
    public LibraryPage(MainWindow host)
    {
        var panel = new DockPanel();
        Content = panel;
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        header.Children.Add(Ui.Text("Library", "Heading"));
        var summary = Ui.Text("Reading library history…", "Caption", 4);
        header.Children.Add(summary);
        var tools = new DockPanel { Margin = new Thickness(0,16,0,12) };
        header.Children.Add(tools);
        var refresh = Ui.Action("Refresh library", () => host.Start(Mode.Reconcile));
        DockPanel.SetDock(refresh, Dock.Right);
        tools.Children.Add(refresh);
        var filter = new ComboBox { ItemsSource = new[] { "All songs", "Synced", "Unlinked", "Missing" },
            SelectedIndex = 0, MinWidth = 130, Margin = new Thickness(8,0,12,4) };
        AutomationProperties.SetName(filter, "Library filter");
        DockPanel.SetDock(filter, Dock.Right);
        tools.Children.Add(filter);
        var label = Ui.Text("Search");
        label.Margin = new Thickness(0,0,8,4);
        tools.Children.Add(label);
        var search = new TextBox { Margin = new Thickness(0,0,0,4), ToolTip = "Search local songs, artists or albums" };
        AutomationProperties.SetName(search, "Search local songs");
        tools.Children.Add(search);
        var details = Ui.Text("", "Caption", 12);
        DockPanel.SetDock(details, Dock.Bottom);
        panel.Children.Add(details);
        var list = new ListBox { DisplayMemberPath = "Label" };
        AutomationProperties.SetName(list, "Local library songs");
        panel.Children.Add(list);

        Loaded += async (_, _) =>
        {
            try
            {
                var config = host.Config!;
                var (library, members) = await Task.Run(() =>
                    (Library.Load(config), Journal.Load(config).Membership()));
                if (!IsLoaded) return;
                var rows = library.Files.Select(file =>
                {
                    string names = string.Join(", ", file.TrackIds.Where(members.ContainsKey).Select(id => members[id]).Distinct());
                    string title = file.Title.Length == 0 ? System.IO.Path.GetFileName(file.Path) : file.Title;
                    string origin = file.Submitted ? "Music-Sync import" : file.TrackIds.Count > 0 ? "Matched existing copy" : "Unlinked";
                    string state = file.MissingSince != null ? "Missing" : names.Length > 0 ? "Synced" : origin;
                    return new { File = file, Sources = names, Origin = origin, State = state,
                        Label = $"{title}   ·   {file.Artist}   ·   {file.Album}   ·   {state}" };
                }).OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
                var visible = rows;
                void Filter()
                {
                    visible = rows.Where(r => (filter.SelectedIndex == 0 || r.State == filter.SelectedItem as string) &&
                        r.Label.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
                    list.ItemsSource = visible;
                    summary.Text = library.Scanned == null ? "Refresh to scan the Apple Music Media folder without importing." :
                        $"{visible.Count:N0} of {rows.Count:N0} {(rows.Count == 1 ? "song" : "songs")}   ·   Last scan {library.Scanned.Value.ToLocalTime():g}";
                    if (visible.Count > 0) list.SelectedIndex = 0;
                }
                list.SelectionChanged += (_, _) =>
                {
                    if (list.SelectedIndex < 0 || list.SelectedIndex >= visible.Count) { details.Text = ""; return; }
                    var row = visible[list.SelectedIndex];
                    var file = row.File;
                    details.Text = $"{row.Origin}   ·   {(row.Sources.Length == 0 ? "No current source" : row.Sources)}\n" +
                        $"First seen {file.FirstSeen.ToLocalTime():g}   ·   Last seen {file.LastSeen.ToLocalTime():g}" +
                        (file.MissingSince is DateTime date ? $"   ·   Missing since {date.ToLocalTime():g}" : "") +
                        $"\n{file.Path}";
                };
                filter.SelectionChanged += (_, _) => Filter();
                search.TextChanged += (_, _) => Filter();
                Filter();
            }
            catch (Exception ex) { summary.Text = ex.Message; }
        };
    }
}
