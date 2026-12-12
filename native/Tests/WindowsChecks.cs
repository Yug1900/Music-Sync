namespace MusicSync;

public static class WindowsChecks
{
    public static void Run()
    {
        string config = Path.Combine(Path.GetTempPath(), "Music-Sync-check-" + Guid.NewGuid(), "config.json");
        var integration = new WindowsIntegration(config);
        if (!integration.StatusPath.EndsWith(Path.Combine("desktop", Path.GetFileName(Path.GetDirectoryName(integration.StatusPath)!), "status.json"))) throw new Exception("Invalid status path");
        if (WindowsIntegration.Quote("C:\\a b\\") != "\"C:\\a b\\\\\"") throw new Exception("Invalid command line quoting");
        try { integration.SaveSchedule(0, new TimeOnly(9, 0)); throw new Exception("Invalid interval accepted"); } catch (ArgumentOutOfRangeException) { }
    }
}
