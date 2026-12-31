using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MusicSync;

internal static class HistoryView
{
    public static FrameworkElement Create(MainWindow host)
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text("History", "Heading"));
        body.Children.Add(Ui.Text("Open a run to inspect its results, retained files and next steps.", "Caption", 8));
        var tools = new WrapPanel { Margin = new Thickness(0,20,0,20) };
        tools.Children.Add(Ui.Action("Check for duplicates", () => host.Start(Mode.Duplicates)));
        tools.Children.Add(Ui.Action("Open reports folder", () =>
        {
            var path = host.Config?.Paths.Reports;
            if (!Directory.Exists(path)) throw new IOException("No reports yet. Run a preview first.");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }, "Link"));
        body.Children.Add(tools);
        Populate(body, host.Config, false);
        return new SmoothScrollViewer { Content = body };
    }

    public static async void Populate(StackPanel panel, Config? c, bool recent)
    {
        try
        {
            var reports = await Task.Run(() =>
            {
                var result = new List<(string path, RunReport? run, DateTime date)>();
                if (c == null || !Directory.Exists(c.Paths.Reports)) return result;
                Paths.Safe(c.Paths.Reports);
                var files = new DirectoryInfo(c.Paths.Reports).EnumerateFiles("MusicSync-*.json").OrderByDescending(f => f.LastWriteTimeUtc);
                foreach (var file in files)
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (file.Name.StartsWith("MusicSync-Duplicates-"))
                    {
                        if (!recent) result.Add((file.FullName, null, file.LastWriteTime));
                        continue;
                    }
                    try
                    {
                        using var stream = file.OpenRead();
                        var run = JsonSerializer.Deserialize<RunReport>(stream);
                        if (run?.Result == null || run.Counts == null || (recent && run.Command is not ("Sync" or "Start"))) continue;
                        result.Add((file.FullName, run, run.Utc.LocalDateTime));
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { continue; }
                    if (recent && result.Count == 3) break;
                }
                return result;
            });
            if (reports.Count == 0) panel.Children.Add(Ui.Text(recent ? "Your first sync will appear here." : "No reports yet. Start with a preview.", "Caption", 8));
            foreach (var (path, run, date) in reports.OrderByDescending(r => r.date))
            {
                var grid = new Grid();
                foreach (double ratio in new[] { 1.15, 1.12, .78 }) grid.ColumnDefinitions.Add(new() { Width = new GridLength(ratio, GridUnitType.Star) });
                bool ok = run?.Result.Status is "Success" or "Preview ready";
                var title = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Ui.Text(run == null ? "\uE8C8" : ok ? "\uE930" : "\uE7BA");
                icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                icon.SetResourceReference(TextBlock.ForegroundProperty, ok || run == null ? "Accent" : "Error");
                icon.Margin = new Thickness(0,0,12,0);
                title.Children.Add(icon);
                title.Children.Add(Ui.Text(recent ? Ui.When(date) : date.ToString("g")));
                grid.Children.Add(title);
                var detail = Ui.Text(run == null ? "Duplicate scan" : recent ? $"{run.Result.Success} songs verified" : run.Command == "DryRun" ? "Preview" : run.Command, "Caption");
                Grid.SetColumn(detail,1);
                grid.Children.Add(detail);
                var value = Ui.Text((run == null ? "Report" : !recent || !ok ? run.Result.Status :
                    run.Counts.ImportsConfirmed > 0 ? $"{run.Counts.ImportsConfirmed} added" :
                    run.Counts.InPurgeBin > 0 ? $"{run.Counts.InPurgeBin} in bin" : "No changes") + "     ›", "Caption");
                Grid.SetColumn(value,2);
                grid.Children.Add(value);
                var button = Ui.Action("", () => Open(path));
                button.Template = (ControlTemplate)Application.Current.FindResource("HistoryRow");
                button.Content = grid;
                button.Margin = new Thickness(0);
                System.Windows.Automation.AutomationProperties.SetName(button, $"View report {date:g} {run?.Result.Status}");
                panel.Children.Add(button);
            }
        }
        catch (Exception ex) { panel.Children.Add(Ui.Text(ex.Message, "Caption")); }
    }

    static void Open(string json)
    {
        string txt = Path.ChangeExtension(json,".txt");
        string path = File.Exists(txt) ? txt : json;
        Paths.Safe(path);
        var panel = new StackPanel();
        var dialog = Ui.Dialog("Run details", panel, 760);
        panel.Children.Add(Ui.Text("Run details","Heading"));
        var text = new TextBox { Text = File.ReadAllText(path), TextWrapping = TextWrapping.Wrap, IsReadOnly = true,
            Margin = new Thickness(0,18,0,18), MaxHeight = SystemParameters.WorkArea.Height * .55, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(text);
        var actions = new WrapPanel();
        actions.Children.Add(Ui.Action("Show in Explorer", () => Ui.Reveal(path)));
        actions.Children.Add(Ui.Action("Close", dialog.Close, "Primary"));
        panel.Children.Add(actions);
        dialog.ShowDialog();
    }
}
