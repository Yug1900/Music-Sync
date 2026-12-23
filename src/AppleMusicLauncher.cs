#nullable enable
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MusicSync;

public static class AppleMusicLauncher
{
    private const int SW_SHOWMINNOACTIVE = 7;

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    public static Task<Process?> StartAsync(string processName, string launchTarget, CancellationToken ct) =>
        StartAsync(processName, launchTarget, ct, minimized: true);

    public static async Task<Process?> StartAsync(string processName, string launchTarget, CancellationToken ct, bool minimized)
    {
        using var current = Process.GetCurrentProcess();
        Process? Running(out bool multiple)
        {
            var found = Process.GetProcessesByName(processName);
            var local = found.Where(p => p.SessionId == current.SessionId).ToList();
            multiple = local.Count > 1;
            var app = local.FirstOrDefault();
            foreach (var process in found)
                if (process != app) process.Dispose();
            return app;
        }
        using var existing = Running(out _);
        if (existing != null) return null;
        if (string.IsNullOrWhiteSpace(launchTarget))
            throw new InvalidOperationException("Open Apple Music and try again. Your converted files are ready.");
        using var app = Process.Start(new ProcessStartInfo(launchTarget)
        {
            UseShellExecute = true,
            WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
        });
        for (int i = 0; i < 200; i++)
        {
            await Task.Delay(100, ct);
            if (Running(out bool multiple) is not { } started) continue;
            // AppsFolder activation can return a shell process or no process at all.
            bool packaged = launchTarget.StartsWith(@"shell:AppsFolder\AppleInc.AppleMusicWin_", StringComparison.OrdinalIgnoreCase)
                && started.ProcessName.Equals("AppleMusic", StringComparison.OrdinalIgnoreCase);
            if (!multiple && (started.Id == app?.Id || packaged))
            {
                try
                {
                    // Keep the process handle so a recycled PID cannot target a different window.
                    _ = started.SafeHandle;
                    // Store activation can ignore WindowStyle and create the window later.
                    var window = started.MainWindowHandle;
                    if (window == IntPtr.Zero && i < 199)
                    {
                        started.Dispose();
                        continue;
                    }
                    if (minimized && window != IntPtr.Zero && !IsIconic(window))
                        ShowWindowAsync(window, SW_SHOWMINNOACTIVE);
                    return started;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            started.Dispose();
            return null;
        }
        throw new TimeoutException("Apple Music did not start. Nothing was submitted.");
    }
}
