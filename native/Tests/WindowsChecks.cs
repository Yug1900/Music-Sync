namespace MusicSync;

public static class WindowsChecks
{
    public static void Run()
    {
        string config = Path.Combine(Path.GetTempPath(), "Music-Sync-check-" + Guid.NewGuid(), "config.json");
        var integration = new WindowsIntegration(config);
        var active = new Status(true, "Scanning", 123, 700, Result: "Failed");
        if (active.Tray() != TrayState.Syncing || active.Activity() != "Scanning · 123/700")
            throw new Exception("An active run must override last run status.");
        foreach (var (result, expected) in new[] { ("Failed", TrayState.Failed), ("Needs attention", TrayState.Attention),
            ("Success", TrayState.Success), ("", TrayState.Ready) })
            if (new Status(Result: result).Tray() != expected) throw new Exception("Incorrect tray state: " + result);
        if (!integration.StatusPath.EndsWith(Path.Combine("desktop", Path.GetFileName(Path.GetDirectoryName(integration.StatusPath)!), "status.json"))) throw new Exception("Invalid status path");
        if (WindowsIntegration.Quote("C:\\a b\\") != "\"C:\\a b\\\\\"") throw new Exception("Invalid command line quoting");
        try { integration.SaveSchedule(0, new TimeOnly(9, 0)); throw new Exception("Invalid interval accepted"); } catch (ArgumentOutOfRangeException) { }
    }
}
