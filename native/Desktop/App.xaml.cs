using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MusicSync;

public partial class App : Application
{
    // The installer checks for any running window or worker before replacing the executable.
    const string Guard = @"Local\MusicSync.Desktop.Running";
    Mutex? installerGuard;

    internal bool StartInstaller(System.Diagnostics.ProcessStartInfo start)
    {
        installerGuard?.Dispose();
        installerGuard = null;
        bool started = false;
        try
        {
            if (Mutex.TryOpenExisting(Guard, out var other))
            {
                other.Dispose();
                return false;
            }
            using var installer = System.Diagnostics.Process.Start(start);
            started = installer != null;
            return started;
        }
        finally
        {
            if (!started) installerGuard = new Mutex(false, Guard);
        }
    }
    IDisposable? instance;
    public static string ConfigPath { get; private set; } = "";
    public static WindowsIntegration Integration { get; private set; } = null!;
    public static Worker Runner { get; private set; } = null!;
    public static string Preferences => Integration.StatusPath + ".theme";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool worker = e.Args.Contains("--worker");
        try
        {
            // A scheduled launch can coincide with setup replacing the bundled tools.
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (Mutex.TryOpenExisting(@"Local\MusicSync.Desktop.Setup", out var setup))
            {
                setup.Dispose();
                if (DateTime.UtcNow > deadline) throw new IOException("Close Music-Sync Setup and try again.");
                Thread.Sleep(500);
            }
            installerGuard = new Mutex(false, Guard);
            var args = e.Args.ToList();
            var i = args.IndexOf("--config");
            ConfigPath = i < 0 ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Music-Sync", "Music-Sync.Config.json") : Path.GetFullPath(args[i + 1]);
            Integration = new(ConfigPath);
            Runner = new(ConfigPath, Integration);
            if (worker)
            {
                Shutdown(Task.Run(() => Runner.RunAsync(Mode.Sync)).GetAwaiter().GetResult());
                return;
            }
            instance = Integration.TryLock("window.lock");
            if (instance == null)
            {
                if (!args.Contains("--tray")) Integration.RequestWindow();
                if (args.Contains("--sync")) Integration.StartWorker();
                Shutdown();
                return;
            }
            SetPalette(File.Exists(Preferences) ? File.ReadAllText(Preferences) : "System");
            var window = new MainWindow();
            MainWindow = window;
            if (!args.Contains("--tray") || !window.TrayAvailable) window.Show();
            if (args.Contains("--sync")) window.Start(Mode.Sync);
        }
        catch (Exception ex)
        {
            if (!worker) MessageBox.Show(ex.Message, "Music-Sync", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    public static string Palette { get; private set; } = "System";
    public static void SetPalette(string mode)
    {
        Palette = mode;
        bool light = mode == "Light" || (mode != "Dark" && Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 1);
#pragma warning disable WPF0001
        Current.ThemeMode = light ? System.Windows.ThemeMode.Light : System.Windows.ThemeMode.Dark;
#pragma warning restore WPF0001
        void Set(string key, string dark, string pale, Brush accessible)
        {
            Current.Resources[key] = SystemParameters.HighContrast ? accessible : new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? pale : dark));
        }
        Set("Background","#191A1D","#FAFAFC",SystemColors.WindowBrush);
        Set("Sidebar","#131417","#EFF0F3",SystemColors.WindowBrush);
        Set("Text","#F6F6F7","#17191D",SystemColors.WindowTextBrush);
        Set("Muted","#B2B4BE","#535764",SystemColors.WindowTextBrush);
        Set("Surface","#24252A","#FFFFFF",SystemColors.WindowBrush);
        Set("Border","#38393F","#D1D4DA",SystemColors.WindowTextBrush);
        Set("Selected","#2A2C2E","#DFE6DB",SystemColors.ControlBrush);
        Set("ControlFill","#303136","#FFFFFF",SystemColors.ControlBrush);
        Set("Accent","#CAED95","#326124",SystemColors.HotTrackBrush);
        Set("OnAccent","#1A2713","#FFFFFF",SystemColors.WindowBrush);
        Set("Error","#FFD491","#8B390C",SystemColors.WindowTextBrush);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        installerGuard?.Dispose();
        base.OnExit(e);
    }
}
