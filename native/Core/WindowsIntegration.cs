using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace MusicSync;

public record ScheduleInfo(bool Enabled, int Hours, TimeOnly Start, DateTime? NextRun, bool LegacyTarget = false, bool Exists = true, bool GameMode = false);

public sealed class WindowsIntegration(string configPath)
{
    readonly string config = Path.GetFullPath(configPath);
    static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
    static string Normalize(string path) => Path.GetFullPath(path).Replace('/', '\\').ToLowerInvariant();
    static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    string Digest => Hash(Normalize(config));
    internal string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Music-Sync", "desktop", Digest);
    public string StatusPath => Path.Combine(DirectoryPath, "status.json");
    string TaskName => "Music-Sync-" + Hash((Environment.GetEnvironmentVariable("USERDOMAIN") ?? "").ToLowerInvariant() + "\\" + (Environment.GetEnvironmentVariable("USERNAME") ?? "").ToLowerInvariant() + "\0" + Normalize(config))[..24];
    string StartupPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Music-Sync-" + Digest[..20] + ".lnk");
    static dynamic Com(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;
    dynamic Folder() { dynamic service = Com("Schedule.Service"); service.Connect(); return service.GetFolder("\\"); }
    dynamic? Task(dynamic folder)
    {
        try { return folder.GetTask(TaskName); }
        catch (Exception e) when ((uint)e.HResult == 0x80070002) { return null; }
    }
    static bool Legacy(dynamic task)
    {
        dynamic actions = task.Definition.Actions;
        if (actions.Count != 1) return true;
        dynamic action = actions.Item(1);
        return !IsCurrentTarget((string)action.Path, Exe);
    }
    public ScheduleInfo GetSchedule()
    {
        dynamic folder = Folder();
        dynamic? task = Task(folder);
        if (task is null) return new(false, 24, new TimeOnly(9, 0), null, false, false);
        dynamic definition = task.Definition;
        dynamic trigger = definition.Triggers.Item(1);
        string interval = trigger.Repetition.Interval;
        int hours = string.IsNullOrEmpty(interval) ? 24 : checked((int)XmlConvert.ToTimeSpan(interval).TotalHours);
        DateTime boundary = DateTime.Parse((string)trigger.StartBoundary, System.Globalization.CultureInfo.InvariantCulture);
        DateTime next = task.NextRunTime;
        return new((bool)task.Enabled, hours, TimeOnly.FromDateTime(boundary), (bool)task.Enabled && next != DateTime.MinValue ? (DateTime?)next : null,
            Legacy(task), GameMode: (bool)definition.Settings.RunOnlyIfIdle);
    }
    internal dynamic CreateSchedule(int hours, TimeOnly start, bool gameMode)
    {
        if (hours is < 1 or > 744) throw new ArgumentOutOfRangeException(nameof(hours));
        if (start.Second != 0 || start.Millisecond != 0 || start.Ticks % TimeSpan.TicksPerMillisecond != 0) throw new ArgumentException("Start must use whole minutes.", nameof(start));
        dynamic definition = Com("Schedule.Service").NewTask(0);
        definition.RegistrationInfo.Description = "Periodic Music-Sync run for this user and configuration.";
        definition.Principal.UserId = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        definition.Principal.LogonType = 3; definition.Principal.RunLevel = 0;
        definition.Settings.Enabled = true; definition.Settings.StartWhenAvailable = true;
        definition.Settings.MultipleInstances = 2; definition.Settings.ExecutionTimeLimit = "PT0S";
        definition.Settings.DisallowStartIfOnBatteries = false; definition.Settings.StopIfGoingOnBatteries = false;
        dynamic trigger = definition.Triggers.Create(1);
        trigger.StartBoundary = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "T" + start.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ":00";
        trigger.Enabled = true; trigger.Repetition.Interval = $"PT{hours}H";
        if (gameMode)
        {
            definition.Settings.RunOnlyIfIdle = true;
            definition.Settings.IdleSettings.WaitTimeout = trigger.Repetition.Interval;
            // Returning to the PC must never interrupt an import in progress.
            definition.Settings.IdleSettings.StopOnIdleEnd = false;
        }
        dynamic action = definition.Actions.Create(0); action.Path = Exe; action.Arguments = Arguments("--worker"); action.WorkingDirectory = AppContext.BaseDirectory;
        return definition;
    }
    public void SaveSchedule(int hours, TimeOnly start, bool gameMode = false)
    {
        dynamic definition = CreateSchedule(hours, start, gameMode);
        dynamic folder = Folder();
        dynamic? existing = Task(folder);
        if (existing is not null && Legacy(existing)) throw new InvalidOperationException("Existing schedule targets another application; switch it over explicitly before saving.");
        folder.RegisterTaskDefinition(TaskName, definition, 1, null, null, 3, null);
        folder.RegisterTaskDefinition(TaskName, definition, 6, null, null, 3, null);
    }
    public void PauseSchedule()
    {
        dynamic? task = Task(Folder());
        if (task is null) return;
        if (Legacy(task))
        {
            dynamic action = task.Definition.Actions.Item(1);
            if (task.Definition.Actions.Count != 1 || !IsLegacyTarget((string)action.Path, (string)action.Arguments, "--worker", Exe))
                throw new InvalidOperationException("Cannot pause a task owned by another program.");
        }
        task.Enabled = false;
    }
    [DllImport("shell32.dll", SetLastError = true)]
    static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string commandLine, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    static bool IsCurrentTarget(string target, string executable) =>
        Path.IsPathFullyQualified(target) && Normalize(target) == Normalize(executable);

    internal bool IsLegacyTarget(string target, string arguments, string mode, string executable)
    {
        if (!Path.IsPathFullyQualified(target) || IsCurrentTarget(target, executable)) return false;
        string name = Path.GetFileName(target);
        bool python = string.Equals(name, "pythonw.exe", StringComparison.OrdinalIgnoreCase);
        if (!python && !string.Equals(name, "Music-Sync.exe", StringComparison.OrdinalIgnoreCase)) return false;
        IntPtr argv = CommandLineToArgvW("dummy " + arguments, out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var args = Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "").ToArray();
            int modeIndex = python ? 1 : 0;
            return args.Length == modeIndex + 3 &&
                (!python || string.Equals(Path.GetFileName(args[0]), "Music-Sync.pyw", StringComparison.OrdinalIgnoreCase)) &&
                args[modeIndex] == mode && args[modeIndex + 1] == "--config" &&
                Path.IsPathFullyQualified(args[modeIndex + 2]) && Normalize(args[modeIndex + 2]) == Normalize(config);
        }
        finally { LocalFree(argv); }
    }
    string BackupPath(string extension)
    {
        Directory.CreateDirectory(DirectoryPath);
        return Path.Combine(DirectoryPath, "cutover-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "-" + Guid.NewGuid().ToString("N") + extension);
    }
    public string AdoptSchedule()
    {
        dynamic folder = Folder(); dynamic? task = Task(folder);
        if (task is null) throw new InvalidOperationException("There is no schedule to adopt.");
        dynamic definition = task.Definition; dynamic actions = definition.Actions;
        if (actions.Count != 1) throw new InvalidOperationException("Schedule does not have the expected Music-Sync action.");
        dynamic action = actions.Item(1);
        if (!IsLegacyTarget((string)action.Path, (string)action.Arguments, "--worker", Exe))
            throw new InvalidOperationException("Schedule does not target a previous Music-Sync worker for this configuration.");
        string backup = BackupPath(".xml");
        File.WriteAllText(backup, (string)task.Xml);
        bool enabled = task.Enabled;
        action.Path = Exe; action.Arguments = Arguments("--worker"); action.WorkingDirectory = AppContext.BaseDirectory;
        folder.RegisterTaskDefinition(TaskName, definition, 1, null, null, 3, null);
        dynamic updated = folder.RegisterTaskDefinition(TaskName, definition, 6, null, null, 3, null);
        updated.Enabled = enabled;
        return backup;
    }
    public bool LegacyStartup
    {
        get
        {
            if (!File.Exists(StartupPath)) return false;
            dynamic shell = Com("WScript.Shell"); dynamic link = shell.CreateShortcut(StartupPath);
            return IsLegacyTarget((string)link.TargetPath, (string)link.Arguments, "--tray", Exe);
        }
    }
    public void AdoptStartup()
    {
        if (!LegacyStartup) throw new InvalidOperationException("Startup shortcut does not target a previous Music-Sync tray for this configuration.");
        File.Copy(StartupPath, BackupPath(".lnk"), false);
        Shortcut(StartupPath, "--tray", "Start Music-Sync in the system tray.");
    }
    string Arguments(string mode) => mode + " --config " + Quote(config);
    public static string Quote(string value)
    {
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
    void Shortcut(string path, string mode, string description)
    {
        dynamic shell = Com("WScript.Shell"); dynamic link = shell.CreateShortcut(path);
        link.TargetPath = Exe; link.Arguments = Arguments(mode); link.WorkingDirectory = AppContext.BaseDirectory; link.Description = description; link.Save();
    }
    public bool StartInTray
    {
        get => File.Exists(StartupPath);
        set
        {
            if (!value) { File.Delete(StartupPath); return; }
            if (File.Exists(StartupPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(StartupPath)!);
            Shortcut(StartupPath, "--tray", "Start Music-Sync in the system tray.");
        }
    }
    public void CreateShortcut(string shortcutPath)
    {
        if (string.IsNullOrEmpty(shortcutPath)) shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Music-Sync.lnk");
        if (File.Exists(shortcutPath)) throw new IOException("Shortcut already exists.");
        Shortcut(shortcutPath, "--sync", "Run Music-Sync.");
    }
    public IDisposable? TryLock(string name)
    {
        if (name != "run.lock" && name != "window.lock") throw new ArgumentException("Unknown lock name.", nameof(name));
        Directory.CreateDirectory(DirectoryPath);
        var stream = new FileStream(Path.Combine(DirectoryPath, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        try { stream.Lock(0, 1); return stream; }
        catch (IOException e) when ((e.HResult & 0xffff) is 33 or 36) { stream.Dispose(); return null; }
        catch { stream.Dispose(); throw; }
    }
    public void RequestWindow() { Directory.CreateDirectory(DirectoryPath); using var file = new FileStream(Path.Combine(DirectoryPath, "show.request"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); }
    public bool ConsumeWindowRequest() { string path = Path.Combine(DirectoryPath, "show.request"); if (!File.Exists(path)) return false; try { File.Delete(path); return true; } catch (FileNotFoundException) { return false; } }
    public void StartWorker() { var info = new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory, CreateNoWindow = true }; info.ArgumentList.Add("--worker"); info.ArgumentList.Add("--config"); info.ArgumentList.Add(config); Process.Start(info); }
    public static string DiscoverAppleMusic()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\AppleMusic.exe");
            if (key?.GetValue(null) is string path && File.Exists(path)) return path;
        }
        dynamic shell = Com("Shell.Application");
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        if (folder != null)
        {
            foreach (dynamic item in folder.Items())
            {
                string id = item.Path ?? "";
                if (id.StartsWith("AppleInc.AppleMusicWin_", StringComparison.OrdinalIgnoreCase) && id.Contains('!'))
                    return @"shell:AppsFolder\" + id;
            }
        }
        return "";
    }
}
