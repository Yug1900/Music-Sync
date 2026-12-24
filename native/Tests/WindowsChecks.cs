namespace MusicSync;

public static class WindowsChecks
{
    public static void Run()
    {
        string config = Path.Combine(Path.GetTempPath(), "Music-Sync check " + Guid.NewGuid(), "config.json");
        var integration = new WindowsIntegration(config);
        var active = new Status(true, "Scanning", 123, 700, Result: "Failed");
        if (active.Tray() != TrayState.Syncing || active.Activity() != "Scanning · 123/700")
            throw new Exception("An active run must override last run status.");
        var previous = new Status(Result: "Success", Finished: "2026-12-11T16:20:00Z");
        var current = new Status(Result: "Failed", Finished: "2026-12-11T16:21:00Z");
        if (previous.CompletedSince(null) || previous.CompletedSince(previous.Finished) ||
            active.CompletedSince(previous.Finished) || new Status().CompletedSince(previous.Finished))
            throw new Exception("Startup and worker handoff must not replay an old result.");
        if (!current.CompletedSince(previous.Finished) || !current.CompletedSince("") || current.CompletedSince(current.Finished))
            throw new Exception("Notify once even if a run finishes between polls.");
        foreach (var (result, expected) in new[] { ("Failed", TrayState.Failed), ("Needs attention", TrayState.Attention),
            ("Success", TrayState.Success), ("", TrayState.Ready) })
            if (new Status(Result: result).Tray() != expected) throw new Exception("Incorrect tray state: " + result);
        if (!integration.StatusPath.EndsWith(Path.Combine("desktop", Path.GetFileName(Path.GetDirectoryName(integration.StatusPath)!), "status.json"))) throw new Exception("Invalid status path");
        if (WindowsIntegration.Quote("C:\\a b\\") != "\"C:\\a b\\\\\"") throw new Exception("Invalid command line quoting");
        string portable = Path.Combine(Path.GetTempPath(), "Portable", "Music-Sync.exe");
        string installed = Path.Combine(Path.GetTempPath(), "Installed", "Music-Sync.exe");
        string python = Path.Combine(Path.GetTempPath(), "Python", "pythonw.exe");
        string launcher = WindowsIntegration.Quote(Path.Combine(Path.GetTempPath(), "Portable", "Music-Sync.pyw"));
        string configArg = " --config " + WindowsIntegration.Quote(config);
        foreach (string mode in new[] { "--worker", "--tray" })
        {
            string args = mode + configArg;
            if (!integration.IsLegacyTarget(portable, args, mode, installed) ||
                !integration.IsLegacyTarget(python, launcher + " " + args, mode, installed) ||
                integration.IsLegacyTarget(installed.ToUpperInvariant(), args, mode, installed) ||
                integration.IsLegacyTarget(portable, args + " --sync", mode, installed) ||
                integration.IsLegacyTarget(portable, "--sync" + configArg, mode, installed) ||
                integration.IsLegacyTarget(portable, mode + " --config " + WindowsIntegration.Quote(config + ".other"), mode, installed))
                throw new Exception("Incorrect recognition of Music-Sync " + mode + " target.");
        }
        try { integration.SaveSchedule(0, new TimeOnly(9, 0)); throw new Exception("Invalid interval accepted"); } catch (ArgumentOutOfRangeException) { }
        dynamic normal = integration.CreateSchedule(24, new TimeOnly(9, 0), false);
        dynamic game = integration.CreateSchedule(24, new TimeOnly(9, 0), true);
        if (normal.Settings.RunOnlyIfIdle || !game.Settings.RunOnlyIfIdle ||
            game.Settings.IdleSettings.StopOnIdleEnd || game.Settings.IdleSettings.RestartOnIdle ||
            game.Settings.IdleSettings.WaitTimeout != game.Triggers.Item(1).Repetition.Interval ||
            game.Actions.Item(1).Arguments != "--worker" + configArg)
            throw new Exception("Game Mode must only delay scheduled starts and let active imports finish.");
    }
}
