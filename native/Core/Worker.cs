using System.Text.Json;

namespace MusicSync;

public enum TrayState { Ready, Syncing, Success, Attention, Failed }

public record Status(bool Running = false, string Stage = "", int? Current = null, int? Total = null,
    string Unit = "", string Result = "", string Detail = "", string Finished = "", DateTimeOffset? Started = null)
{
    public bool CompletedSince(string? lastFinished) =>
        !Running && lastFinished != null && !string.IsNullOrEmpty(Finished) && Finished != lastFinished;

    public TrayState Tray() => Running ? TrayState.Syncing : Result switch
    {
        "Failed" => TrayState.Failed,
        "Needs attention" => TrayState.Attention,
        "Success" => TrayState.Success,
        _ => TrayState.Ready
    };

    public string Activity() => Running
        ? Stage + (Total > 0 ? $" · {Current ?? 0}/{Total}" : "")
        : string.IsNullOrEmpty(Result) ? "Ready" : Result;
}

public sealed class Worker(string configPath, WindowsIntegration windows) : IProgress<SyncProgress>
{
    readonly string path = windows.StatusPath;
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    Status current = new();
    long lastUpdate;
    Config? config;

    void Write(Status status)
    {
        current = status;
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(status, Json));
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, path, true); break; }
            catch (Exception e) when (i < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(30); }
        }
    }

    public Status Read()
    {
        Status Load()
        {
            if (!File.Exists(path)) return new();
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Status>(file, Json) ?? new();
        }
        var state = Load();
        if (!state.Running) return state;
        using var guard = windows.TryLock("run.lock");
        if (guard != null)
        {
            state = Load();
            if (state.Running)
            {
                state = new(Result: "Needs attention", Detail: "The last run stopped unexpectedly. Check matches before continuing.",
                    Finished: DateTimeOffset.Now.ToString("O"));
                Write(state);
            }
        }
        return state;
    }

    public void Report(SyncProgress p)
    {
        long now = Environment.TickCount64;
        if (current.Stage == p.Stage && p.Current > 1 && p.Current < p.Total && now - lastUpdate < 240) return;
        lastUpdate = now;
        Write(new(true, p.Stage, p.Current, p.Total, p.Unit, Detail: config == null ? p.Detail : RunReport.Redact(config,p.Detail), Started: current.Started));
    }

    public bool DetailedReports
    {
        get => File.Exists(path + ".verbose");
        set
        {
            if (value) File.WriteAllText(path + ".verbose", "");
            else File.Delete(path + ".verbose");
        }
    }

    public void VerifyNow() => File.WriteAllText(path + ".verify", "");
    bool ConsumeSkip()
    {
        if (!File.Exists(path + ".verify")) return false;
        File.Delete(path + ".verify");
        return true;
    }

    public async Task<int> RunAsync(Mode mode, Func<Summary,int,bool>? approve = null)
    {
        using var guard = windows.TryLock("run.lock");
        if (guard == null) return 0;
        config = null;
        string result, detail;
        try
        {
            ConsumeSkip();
            Write(new(true, "Starting", Started: DateTimeOffset.Now));
            config = Config.Load(configPath).Expanded();
            if (mode == Mode.Duplicates)
            {
                string report = await Duplicates.RunAsync(config, this, default);
                bool partial = File.ReadLines(report).Take(3).Any(l => l.StartsWith("INCOMPLETE"));
                result = partial ? "Needs attention" : "Duplicate scan complete";
                detail = File.ReadLines(report).Skip(1).FirstOrDefault() + " Open History for the report.";
            }
            else
            {
                var report = await new Engine(config, this).RunAsync(mode, approve, ConsumeSkip, verbose: DetailedReports);
                result = report.Result.Status;
                detail = report.Fatal != "" ? report.Fatal : report.Describe() + "\n" +
                    (report.Counts.Warnings.FirstOrDefault() ?? report.NextAction);
            }
        }
        catch (Exception e)
        {
            result = "Failed";
            detail = config == null ? e.Message : RunReport.Redact(config, e.Message);
        }
        Write(new(Result: result, Detail: detail, Finished: DateTimeOffset.Now.ToString("O")));
        return result == "Failed" ? 1 : 0;
    }
}
