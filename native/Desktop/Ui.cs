using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MusicSync;

internal static class Ui
{
    public static TextBlock Text(string value, string? style = null, double top = 0)
    {
        var label = new TextBlock { Text = value, Margin = new Thickness(0,top,0,0), VerticalAlignment = VerticalAlignment.Center };
        if (style != null) label.SetResourceReference(FrameworkElement.StyleProperty, style);
        return label;
    }

    public static Button Action(string label, Action click, string? style = null)
    {
        var button = new Button { Content = label, Margin = new Thickness(0,0,10,4) };
        if (style != null) button.SetResourceReference(FrameworkElement.StyleProperty, style);
        button.Click += (_,_) => { try { click(); } catch (Exception e) { Error(e); } };
        return button;
    }

    public static void Error(Exception e) => MessageBox.Show(e.Message, "Music-Sync", MessageBoxButton.OK, MessageBoxImage.Warning);
    public static void Reveal(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("This file is no longer present.");
        var info = new ProcessStartInfo("explorer.exe");
        info.ArgumentList.Add("/select,");
        info.ArgumentList.Add(path);
        Process.Start(info);
    }

    public static Window Dialog(string title, StackPanel panel, double width = 520)
    {
        var dialog = new Window { Owner = Application.Current.MainWindow, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title, SizeToContent = SizeToContent.Height, Width = width, MaxHeight = SystemParameters.WorkArea.Height * .9,
            ShowInTaskbar = false, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            FontFamily = new FontFamily("Segoe UI"), FontSize = 15 };
        dialog.SetResourceReference(Control.BackgroundProperty, "Background");
        dialog.SetResourceReference(Control.ForegroundProperty, "Text");
        panel.Margin = new Thickness(26);
        return dialog;
    }

    public static bool Confirm(string title, string message, string token)
    {
        var body = new StackPanel();
        var dialog = Dialog(title, body);
        body.Children.Add(Text(title, "Section"));
        body.Children.Add(Text(message, null, 12));
        body.Children.Add(Text($"Type {token} to continue.", "Caption", 16));
        var field = new TextBox { Margin = new Thickness(0,8,0,18) };
        System.Windows.Automation.AutomationProperties.SetName(field, "Type " + token);
        body.Children.Add(field);
        var buttons = new WrapPanel();
        var yes = Action("Continue", () => dialog.DialogResult = true, "Primary");
        yes.IsEnabled = false;
        field.TextChanged += (_,_) => yes.IsEnabled = field.Text == token;
        buttons.Children.Add(yes);
        buttons.Children.Add(Action("Cancel", () => dialog.DialogResult = false));
        body.Children.Add(buttons);
        dialog.Loaded += (_,_) => field.Focus();
        return dialog.ShowDialog() == true;
    }

    public static string When(DateTime time)
    {
        var day = time.Date == DateTime.Today ? "Today" : time.Date == DateTime.Today.AddDays(-1) ? "Yesterday" :
            time.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : time.ToString("MMM d");
        return $"{day}, {time:t}";
    }
}
