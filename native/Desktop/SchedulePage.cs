using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MusicSync;

public sealed class SchedulePage : UserControl
{
    readonly WindowsIntegration windows;
    readonly Action changed;
    readonly TextBlock next = new();
    readonly TextBlock details = new();
    readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock legacy = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBox hours = new() { Width = 190 };
    readonly TextBox start = new() { Width = 190 };
    readonly CheckBox gameMode = new() { Content = "Game Mode", Margin = new Thickness(0, 24, 0, 0) };
    readonly Button pause = new() { Content = "Pause schedule" };
    readonly Button adopt = new() { Content = "Switch schedule to this app" };
    readonly Button adoptStartup = new() { Content = "Switch sign-in shortcut to this app" };
    readonly CheckBox tray = new() { Content = "Start in the tray at sign-in" };
    ScheduleInfo? schedule;
    bool loading;
    internal bool HasChanges => schedule == null ||
        (hours.Text != schedule.Hours.ToString(CultureInfo.InvariantCulture) ||
         start.Text != schedule.Start.ToString("HH:mm", CultureInfo.InvariantCulture) ||
         gameMode.IsChecked != schedule.GameMode);

    public SchedulePage(WindowsIntegration windows, Action changed)
    {
        this.windows = windows;
        this.changed = changed;
        var panel = new StackPanel { MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(Styled(new TextBlock { Text = "Schedule" }, "Heading"));
        var top = new DockPanel { Margin = new Thickness(0, 24, 0, 0), LastChildFill = true };
        pause.Margin = new Thickness(20, 0, 0, 0); pause.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(pause, Dock.Right); top.Children.Add(pause);
        var summary = new StackPanel();
        summary.Children.Add(Ui.Text("Next scheduled sync", "Caption"));
        next.SetResourceReference(StyleProperty, "Section"); next.Margin = new Thickness(0, 4, 0, 0); summary.Children.Add(next);
        top.Children.Add(summary); panel.Children.Add(top);
        legacy.SetResourceReference(StyleProperty, "Caption"); legacy.Margin = new Thickness(0, 14, 0, 0); panel.Children.Add(legacy);
        adopt.Margin = new Thickness(0, 10, 0, 0); adopt.HorizontalAlignment = HorizontalAlignment.Left; panel.Children.Add(adopt);
        var fields = new WrapPanel { Margin = new Thickness(0, 40, 0, 0) };
        fields.Children.Add(Field("Repeat every (hours)", hours));
        var timeField = Field("Start time (24-hour HH:mm)", start); timeField.Margin = new Thickness(28, 0, 0, 0); fields.Children.Add(timeField);
        panel.Children.Add(fields);
        details.SetResourceReference(StyleProperty, "Caption"); details.Margin = new Thickness(0, 18, 0, 0); details.TextWrapping = TextWrapping.Wrap; panel.Children.Add(details);
        panel.Children.Add(gameMode);
        var hint = Ui.Text("Delay scheduled syncs until Windows detects that your PC is idle. You can still use Sync now at any time.", "Caption", 6);
        AutomationProperties.SetHelpText(gameMode, hint.Text);
        panel.Children.Add(hint);
        var save = new Button { Content = "Save schedule", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 26, 0, 0) };
        save.SetResourceReference(StyleProperty, "Primary"); panel.Children.Add(save);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Error"); error.Margin = new Thickness(0, 12, 0, 0); panel.Children.Add(error);
        var signIn = new StackPanel { Margin = new Thickness(0, 50, 0, 0) };
        signIn.Children.Add(tray);
        var caption = Styled(new TextBlock { Text = "Keep the next sync visible in the Windows notification area.\nScheduled syncs still run when you quit the app while signed in.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) }, "Caption");
        signIn.Children.Add(caption); adoptStartup.HorizontalAlignment = HorizontalAlignment.Left; adoptStartup.Margin = new Thickness(0, 12, 0, 0); signIn.Children.Add(adoptStartup); panel.Children.Add(signIn);
        Content = new SmoothScrollViewer { Content = panel };
        hours.TextChanged += (_, _) => Describe(); start.TextChanged += (_, _) => Describe();
        save.Click += (_, _) => Save(); pause.Click += (_, _) => PauseOrResume();
        adopt.Click += (_, _) => AdoptSchedule(); adoptStartup.Click += (_, _) => AdoptStartup();
        tray.Checked += (_, _) => ChangeTray(true); tray.Unchecked += (_, _) => ChangeTray(false);
        Loaded += (_, _) => Refresh();
    }

    static TextBlock Styled(TextBlock text, string style) { text.SetResourceReference(StyleProperty, style); return text; }
    static StackPanel Field(string title, TextBox input)
    {
        var field = new StackPanel(); var label = new Label { Content = title, Target = input, Padding = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(input, title); field.Children.Add(label); field.Children.Add(input); return field;
    }
    void Describe() => details.Text = $"Every {hours.Text} hours, starting at {start.Text} local time.";
    void Refresh()
    {
        loading = true;
        try
        {
            error.Text = "";
            schedule = windows.GetSchedule();
            hours.Text = schedule.Hours.ToString(CultureInfo.InvariantCulture);
            start.Text = schedule.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
            gameMode.IsChecked = schedule.GameMode;
            next.Text = !schedule.Exists ? "Not scheduled" : !schedule.Enabled ? "Schedule paused" : schedule.NextRun is DateTime date ? date.ToString("f", CultureInfo.CurrentCulture) : "Pending";
            pause.Content = schedule.Enabled ? "Pause schedule" : "Resume schedule";
            pause.Visibility = schedule.Exists ? Visibility.Visible : Visibility.Collapsed;
            pause.IsEnabled = schedule.Exists && (!schedule.LegacyTarget || schedule.Enabled);
            legacy.Text = schedule.LegacyTarget ? "This schedule still runs the previous Music-Sync app. Switch it explicitly before changing or resuming it." : "";
            adopt.Visibility = schedule.LegacyTarget ? Visibility.Visible : Visibility.Collapsed;
            tray.IsChecked = windows.StartInTray;
            adoptStartup.Visibility = windows.LegacyStartup ? Visibility.Visible : Visibility.Collapsed;
            Describe();
        }
        catch (Exception ex)
        {
            adoptStartup.Visibility = Visibility.Collapsed;
            schedule = null; next.Text = "Schedule unavailable"; pause.IsEnabled = false; adopt.Visibility = Visibility.Collapsed;
            error.Text = ex.Message;
        }
        finally { loading = false; }
    }
    bool Values(out int interval, out TimeOnly time)
    {
        interval = 0; time = default;
        if (!int.TryParse(hours.Text, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval is < 1 or > 744)
        { error.Text = "Enter a whole number of hours from 1 to 744."; hours.Focus(); return false; }
        if (!TimeOnly.TryParseExact(start.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
        { error.Text = "Enter the start time as HH:mm using the 24-hour clock."; start.Focus(); return false; }
        return true;
    }
    void Save()
    {
        if (!Values(out int interval, out TimeOnly time)) return;
        try { windows.SaveSchedule(interval, time, gameMode.IsChecked == true); Refresh(); changed(); }
        catch (Exception ex) { error.Text = ex.Message; }
    }
    void PauseOrResume()
    {
        if (schedule is null) return;
        if (!schedule.Enabled) { Save(); return; }
        try { windows.PauseSchedule(); Refresh(); changed(); }
        catch (Exception ex) { error.Text = ex.Message; }
    }
    void ChangeTray(bool enabled)
    {
        if (loading) return;
        try { windows.StartInTray = enabled; adoptStartup.Visibility = Visibility.Collapsed; changed(); }
        catch (Exception ex) { Refresh(); error.Text = ex.Message; }
    }
    void AdoptSchedule()
    {
        if (MessageBox.Show("Switch the existing schedule to this app? Its current definition will be backed up, and its timing and paused state will be kept.", "Switch schedule", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { string backup = windows.AdoptSchedule(); Refresh(); changed(); MessageBox.Show("Previous schedule saved to:\n" + backup, "Schedule switched", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch (Exception ex) { error.Text = ex.Message; }
    }
    void AdoptStartup()
    {
        if (MessageBox.Show("Switch the existing sign-in shortcut to this app? The previous shortcut will be backed up.", "Switch sign-in shortcut", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { windows.AdoptStartup(); Refresh(); changed(); }
        catch (Exception ex) { error.Text = ex.Message; }
    }
}
