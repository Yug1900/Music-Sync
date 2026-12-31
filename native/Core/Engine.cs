using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicSync;

public enum Mode { Sync, Preview, Reconcile, Duplicates }

public sealed record Summary(string Status, int Total, int Success, int Failed, int NeedsReview, int Pending, int Excluded)
{
    internal static Summary Calculate(Journal state, Mode mode, string fatal)
    {
        var songs = state.Current().ToList();
        var active = songs.Where(r => !r.Excluded).ToList();
        int success = active.Count(r => r.Stage == "Confirmed"), failed = active.Count(r => r.Stage == "Failed");
        int review = active.Count(r => r.Stage is "Review" or "Ambiguous");
        int pending = active.Count - success - failed - review;
        bool unresolved = state.Tracks.Values.Any(r => !r.Excluded && r.Stage != "Confirmed" && r.HandedOff);
        string status = fatal != "" || failed > 0 ? "Failed" :
            review > 0 || (mode != Mode.Preview && (pending > 0 || unresolved)) ? "Needs attention" :
            mode == Mode.Preview ? "Preview ready" : "Success";
        return new(status, songs.Count, success, failed, review, pending, songs.Count - active.Count);
    }
}

public sealed class RunReport
{
    public DateTimeOffset Utc { get; set; } = DateTimeOffset.UtcNow;
    public string Command { get; set; } = "";
    public string Playlist { get; set; } = "";
    public Summary Result { get; set; } = new("Starting",0,0,0,0,0,0);
    public string Fatal { get; set; } = "";
    public string NextAction { get; set; } = "";
    public sealed class Counters
    {
        public int Selected { get; set; }
        public int Submitted { get; set; }
        public int ImportsConfirmed { get; set; }
        public int InPurgeBin { get; set; }
        public List<string> Warnings { get; set; } = [];
    }
    public Counters Counts { get; set; } = new();
    public List<string> Diagnostics { get; set; } = [];
    internal bool Partial { get; set; }
    public void SourceIssue(string message)
    {
        Partial = true;
        Counts.Warnings.Add(message);
    }

    public string Describe() => Fatal != "" ? Fatal : $"{Result.Success} of {Result.Total} verified   ·   {Result.Failed} failed   ·   {Result.NeedsReview} to review   ·   {Result.Pending} pending   ·   {Result.Excluded} excluded";

    public static string Redact(Config c, string value)
    {
        foreach (var secret in new[] { c.Navidrome.Password, c.Navidrome.Username }.Where(s => !string.IsNullOrEmpty(s)).OrderByDescending(s => s.Length))
            value = value.Replace(secret, "[redacted]").Replace(Uri.EscapeDataString(secret), "[redacted]");
        return value;
    }

    internal void Save(Config c, Journal state, Mode mode)
    {
        Result = Summary.Calculate(state, mode, Fatal);
        if (Partial && Fatal == "" && Result.Failed == 0) Result = Result with { Status = "Needs attention" };
        NextAction = Fatal != "" ? "Resolve the error, then try again." :
            mode == Mode.Preview ? $"{Counts.Selected} ready for import. No audio or journal was changed." :
            Partial ? "Check Sources and Review. Available sources were processed. Retry on the next sync." :
            Result.Status == "Success" && Counts.InPurgeBin > 0 ? $"Review the Purge bin ({Counts.InPurgeBin}). No library songs were deleted." :
            Result.Status == "Success" ? "Check your device capacity and selection in Apple Devices before syncing manually." :
            "Open Review for pending handoffs, failures and uncertain matches.";
        var membership = state.Membership();
        foreach (var source in state.Snapshots)
        {
            var ids = source.Entries.Select(t => t.Id).Distinct().ToList();
            string detail = source.Unavailable ? "Unavailable · last selection retained" :
                $"{ids.Count(id => state.Tracks.TryGetValue(id, out var song) && song.Stage == "Confirmed")} of {ids.Count} verified · {source.Entries.Count} entries";
            Diagnostics.Add(Redact(c, $"{source.Name} — {detail}"));
        }
        var tracks = state.Tracks.Values.Where(r => r.Stage != "Confirmed" || r.Excluded).Select(r =>
            new { Id = Redact(c,r.Track.Id), Artist = Redact(c,r.Track.Artist), Title = Redact(c,r.Track.Title), r.Stage, r.Excluded,
                Sources = Redact(c, membership.GetValueOrDefault(r.Track.Id, "")), Reason = Redact(c,r.Reason), SourcePath = Redact(c,r.Source), Import = Redact(c,r.Import), Candidates = r.Candidates.Select(path => Redact(c,path)) }).ToList();
        var folder = Directory.CreateDirectory(c.Paths.Reports);
        string file = Path.Combine(folder.FullName, $"MusicSync-{Utc:yyyyMMddTHHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}");
        Counts.Warnings = Counts.Warnings.Select(s => Redact(c,s)).ToList();
        var json = new { Utc, Command, Playlist = Redact(c, Playlist), Result, Counts, Fatal, NextAction, Diagnostics, Tracks = tracks };
        File.WriteAllText(file + ".json", JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
        var lines = new List<string> { $"{Command}  ·  {json.Playlist}", Result.Status, Describe(), NextAction,
            $"{Counts.Selected} selected   ·   {Counts.Submitted} submitted   ·   {Counts.ImportsConfirmed} verified imports", "" };
        lines.AddRange(Counts.Warnings);
        foreach (var t in tracks)
        {
            lines.Add($"[{(t.Excluded ? "Excluded" : t.Stage)}] {t.Artist} — {t.Title}   {t.Reason}");
            if (t.Sources != "") lines.Add(t.Sources);
            if (t.Import != "") lines.Add(t.Import);
            lines.AddRange(t.Candidates);
        }
        lines.AddRange(Diagnostics);
        File.WriteAllLines(file + ".txt", lines);
        foreach (var old in folder.EnumerateFiles("MusicSync-*"))
            if (Regex.IsMatch(old.Name, @"^MusicSync-\d{8}T\d{9}-[a-f0-9]{8}\.(txt|json)$") &&
                (DateTime.UtcNow - old.LastWriteTimeUtc).TotalDays > c.Processing.ReportRetentionDays && !old.Attributes.HasFlag(FileAttributes.ReparsePoint))
                try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class Engine(Config c, IProgress<SyncProgress>? progress = null)
{
    internal Func<PlaylistSync, CancellationToken, Task> UpdatePlaylist { get; init; } = ApplePlaylist.UpdateAsync;
    public const string Waiting = "Waiting for Apple Music";

    async Task<List<Media>> WaitForImportsAsync(List<Song> submitted, List<Media> index, MediaChangeTracker tracker,
        Matching match, Func<bool>? verifyNow, CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + c.AppleMusic.WaitSeconds * 1000L;
        int checkedVersion = 0, matched = 0;
        progress?.Report(new(Waiting, matched, submitted.Count, "imports matched"));
        while (!tracker.Overflowed && Environment.TickCount64 < deadline && verifyNow?.Invoke() != true)
        {
            int version = tracker.Version;
            await Task.Delay(500, ct);
            if (version == checkedVersion || version != tracker.Version) continue;
            try
            {
                var after = await Audio.VerifyAsync(c, index, tracker, ct);
                int count = match.CountMatches(submitted, after);
                if (version != tracker.Version || tracker.Overflowed) continue;
                if (count == submitted.Count) return after;
                checkedVersion = version;
                if (count != matched)
                {
                    matched = count;
                    progress?.Report(new(Waiting, matched, submitted.Count, "imports matched"));
                }
            }
            catch (InvalidDataException ex) when (ex.InnerException is IOException or InvalidDataException)
            {
                // Retry incomplete audio when it changes. A writer can release a lock without another event.
                if (ex.InnerException is InvalidDataException) checkedVersion = version;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { } // Hash read raced a writer.
        }
        return await Audio.VerifyAsync(c, index, tracker, ct);
    }

    public async Task<RunReport> RunAsync(Mode mode, Func<Summary,int,bool>? approve = null, Func<bool>? verifyNow = null,
        CancellationToken ct = default, bool verbose = false)
    {
        progress?.Report(new("Checking settings"));
        c.Validate();
        using var guard = mode == Mode.Preview ? null : Journal.Lock(c);
        var journal = Journal.Load(c);
        var report = new RunReport { Command = mode == Mode.Preview ? "DryRun" : mode.ToString(), Playlist = c.SourceSummary };
        var match = new Matching(c);
        bool proven = journal.CopyBehaviorValidated;
        try
        {
            progress?.Report(new("Reading sources"));
            var sources = await Navidrome.ReadSourcesAsync(c, journal, report, ct);
            using var tracker = mode == Mode.Sync ? new MediaChangeTracker(c.AppleMusic.MediaFolder) : null;
            var index = await Audio.ScanAsync(c, progress, ct);
            journal.ReplaceSources(sources);
            report.Diagnostics.Add($"{index.Count} managed files scanned. {journal.ActiveTracks().Count()} distinct songs selected.");
            progress?.Report(new("Matching songs"));
            report.Counts.ImportsConfirmed = match.Reconcile(journal, index);
            report.Counts.InPurgeBin = PurgeBin.Songs(journal).Count;
            if (report.Counts.InPurgeBin > 0)
                report.Diagnostics.Add($"Purge bin after {(mode == Mode.Preview ? "a proposed sync" : "checking sources")} · {report.Counts.InPurgeBin} awaiting review. No music was deleted.");
            var mirrors = new List<Snapshot>();
            foreach (var source in sources.Where(s => !s.Unavailable && s.AppleName != null))
            {
                try { source.AppleName = PlaylistSync.DisplayName(source.AppleName!); }
                catch (InvalidDataException ex)
                {
                    source.Issue = ex.Message;
                    report.SourceIssue($"{source.Name} — {ex.Message}");
                    continue;
                }
                mirrors.Add(source);
            }
            foreach (var group in mirrors.GroupBy(s => s.AppleName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
            {
                report.SourceIssue($"Multiple playlists use “{group.Key}”. Choose distinct Apple Music names in Sources.");
                foreach (var conflict in group)
                {
                    conflict.Issue = "Choose a distinct Apple Music name.";
                    mirrors.Remove(conflict);
                }
            }

            var selected = new List<Song>();
            var eligible = journal.Current().Where(r => r.Eligible).ToList();
            bool preview = mode == Mode.Preview || (!proven && approve != null);
            var resolver = new Paths.SourceResolver(c);
            int checkedSources = 0;
            foreach (Song r in eligible)
            {
                ct.ThrowIfCancellationRequested();
                bool mappingFailure = r.Stage == "Failed" && string.IsNullOrEmpty(r.Source);
                if (mode == Mode.Reconcile && !mappingFailure) continue;
                try
                {
                    if (c.Source.DownloadFromNavidrome)
                    {
                        if (!r.Track.CanDownload)
                            throw new InvalidDataException("Navidrome downloads require a FLAC original with a known file size.");
                        r.Source = "Navidrome";
                    }
                    else r.Source = await resolver.ResolveAsync(r.Track, ct);
                    if (mappingFailure) r.Set("Eligible");
                    if (preview)
                    {
                        progress?.Report(new("Checking originals", checkedSources, eligible.Count, "sources checked", r.Label));
                        if (!c.Source.DownloadFromNavidrome)
                            Audio.ValidateSource(await Audio.ProbeAsync(c, r.Source, ct));
                    }
                    selected.Add(r);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { r.Set("Failed", RunReport.Redact(c, ex.Message)); }
                checkedSources++;
            }
            if (preview && eligible.Count != 0) progress?.Report(new("Checking originals", checkedSources, eligible.Count, "sources checked"));
            report.Counts.Selected = selected.Count;
            if (mode == Mode.Preview) return report;

            var library = Library.Load(c);
            library.Refresh(c, journal, index, ct);
            journal.Save(c);
            if (mode == Mode.Reconcile) return report;
            Imports.Cleanup(c, journal, report.Counts.Warnings);
            if (selected.Count == 0 && mirrors.Count == 0) return report;
            if (!c.AppleMusic.CopySettingConfirmed)
            {
                report.Counts.Warnings.Add("Enable copying in Apple Music, then confirm it in Settings.");
                return report;
            }
            if (!proven && selected.Count > 0)
            {
                if (approve == null)
                {
                    report.Counts.Warnings.Add("Open Music-Sync to review and approve the first import.");
                    return report;
                }
                var first = new RunReport { Command = "DryRun", Playlist = c.SourceSummary };
                first.Counts.Selected = selected.Count;
                first.Counts.Warnings.AddRange(report.Counts.Warnings);
                first.Partial = report.Partial;
                first.Save(c, journal, Mode.Preview);
                if (!approve(first.Result, selected.Count))
                {
                    report.Counts.Warnings.Add("First import cancelled. No new audio submitted.");
                    return report;
                }
            }
            if (selected.Count > 0) await Preparation.RunAsync(c, journal, selected, progress, ct);
            var ready = selected.Where(r => r.Stage == "TranscodeComplete").ToList();
            System.Diagnostics.Process? launched = null;
            async Task SubmitAsync()
            {
                progress?.Report(new("Starting Apple Music"));
                launched = await Imports.StartAsync(c, ct);
                foreach (var r in ready)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Imports.Submit(c, journal, r)) report.Counts.Submitted++;
                    progress?.Report(new("Submitting to Apple Music", report.Counts.Submitted, ready.Count, "tracks submitted", r.Label));
                }
                if (report.Counts.Submitted == 0) return;
                var submitted = ready.Where(r => r.Stage == "Submitted").ToList();
                index = await WaitForImportsAsync(submitted, index, tracker!, match, verifyNow, ct);
                progress?.Report(new("Verifying imports", 0, report.Counts.Submitted, "imports verified"));
                int verified = match.Reconcile(journal, index);
                report.Counts.ImportsConfirmed += verified;
                journal.Save(c);
                library.Refresh(c, journal, index, ct);
                progress?.Report(new("Verifying imports", submitted.Count(s => s.Stage == "Confirmed"), report.Counts.Submitted, "imports verified"));
                Imports.Cleanup(c, journal, report.Counts.Warnings);
            }

            try
            {
                if (ready.Count > 0) await SubmitAsync();
                if (mirrors.Count > 0)
                {
                    var files = index.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
                    bool started = ready.Count > 0;
                    foreach (var source in mirrors)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var plan = PlaylistSync.Prepare(c, journal, source, files, report);
                            if (plan == null) continue;
                            progress?.Report(new("Updating Apple Music playlist", Detail: plan.Name));
                            if (!started) launched = await Imports.StartAsync(c, ct);
                            started = true;
                            await UpdatePlaylist(plan, ct);
                            if (plan.Tracks.Count > 0 && plan.Link.AppleId == "")
                                throw new InvalidDataException("Apple Music playlist was not identified.");
                            report.Diagnostics.Add(RunReport.Redact(c, $"Verified {plan.Name} with {plan.Tracks.Count} entries."));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            source.Issue = RunReport.Redact(c, ex.Message);
                            report.SourceIssue($"{source.Name} — {ex.Message}");
                            journal.Save(c);
                        }
                    }
                }
                if (!report.Partial && launched != null && !ct.IsCancellationRequested && Summary.Calculate(journal, mode, report.Fatal).Status == "Success")
                    Imports.Close(launched, report.Counts.Warnings);
            }
            finally { launched?.Dispose(); }
        }
        catch (Exception ex)
        {
            report.Fatal = RunReport.Redact(c, ex.Message);
        }
        finally
        {
            if (verbose)
            {
                report.Diagnostics.Add($"Elapsed {DateTimeOffset.UtcNow - report.Utc:g}. {c.Processing.ScanWorkers} scan workers, {c.Processing.TranscodeWorkers} conversion workers.");
                foreach (var r in journal.Current())
                    report.Diagnostics.Add(RunReport.Redact(c, $"[{r.Stage}] {r.Label} | source {r.Source} | submitted {r.Import} | managed {r.Destination}"));
            }
            report.Save(c, journal, mode);
        }
        return report;
    }
}
