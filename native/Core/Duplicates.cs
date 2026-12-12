using System.Text;
using System.Text.Json;

namespace MusicSync;

public static class Duplicates
{
    public record Pair(string LeftPath, string RightPath, double DurationDifferenceSeconds);
    public record Group(string Artist, string Album, string Title, List<Media> Files, List<Pair> MatchingPairs);
    public record SkippedFile(string Path, string Reason);
    public record GroupResult(List<Group> Groups, List<SkippedFile> Skipped);
    static string Tag(Media m, string key) => m.Tags.GetValueOrDefault(key, "");

    public static GroupResult GroupFiles(Config c, IEnumerable<Media> items)
    {
        var matching = new Matching(c);
        var buckets = new Dictionary<(string, string, string), List<Media>>();
        var skipped = new List<SkippedFile>();
        foreach (var item in items)
        {
            if (new[] { "artist", "album", "title" }.Any(k => string.IsNullOrWhiteSpace(Tag(item, k))) || !double.IsFinite(item.Duration) || item.Duration <= 0)
            {
                skipped.Add(new(item.Path, "Missing identifying artist/album/title metadata or valid duration"));
                continue;
            }
            var key = (matching.Normalize(Tag(item, "artist"), true), matching.Normalize(Tag(item, "album")), matching.Normalize(Tag(item, "title")));
            if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = [];
            bucket.Add(item);
        }
        var groups = new List<Group>();
        foreach (var bucket in buckets.OrderBy(x => x.Key.Item1, StringComparer.Ordinal).ThenBy(x => x.Key.Item2, StringComparer.Ordinal).ThenBy(x => x.Key.Item3, StringComparer.Ordinal))
        {
            var nodes = bucket.Value.OrderBy(x => x.Duration).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            var neighbors = nodes.Select(_ => new List<int>()).ToArray();
            var pairs = nodes.Select(_ => new List<Pair>()).ToArray();
            for (int i = 0; i < nodes.Length; i++)
            {
                var left = nodes[i];
                var track = new Track { Artist = Tag(left, "artist"), Album = Tag(left, "album"), Title = Tag(left, "title"), Path = left.Path, Number = Tag(left, "track"), DiscNumber = Tag(left, "disc") };
                for (int j = i + 1; j < nodes.Length; j++)
                {
                    double difference = nodes[j].Duration - left.Duration;
                    if (difference > c.Matching.DurationToleranceSeconds) break;
                    if (!Matching.NumbersAgree(track, nodes[j])) continue;
                    neighbors[i].Add(j); neighbors[j].Add(i); pairs[i].Add(new(left.Path, nodes[j].Path, difference));
                }
            }
            var visited = new HashSet<int>();
            for (int i = 0; i < nodes.Length; i++)
            {
                if (neighbors[i].Count == 0 || !visited.Add(i)) continue;
                var queue = new Queue<int>(); queue.Enqueue(i);
                var files = new List<Media>(); var matchingPairs = new List<Pair>();
                while (queue.TryDequeue(out int current))
                {
                    files.Add(nodes[current]); matchingPairs.AddRange(pairs[current]);
                    foreach (int n in neighbors[current]) if (visited.Add(n)) queue.Enqueue(n);
                }
                groups.Add(new(Tag(nodes[i], "artist"), Tag(nodes[i], "album"), Tag(nodes[i], "title"), files.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList(), matchingPairs));
            }
        }
        return new(groups, skipped);
    }

    sealed class SafeText(Config config) : System.Text.Json.Serialization.JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(RunReport.Redact(config, value));
        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WritePropertyName(RunReport.Redact(config, value));
    }

    public static async Task<string> RunAsync(Config c, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        c.Validate(duplicatesOnly: true);
        var warnings = new List<string>(); var items = new List<Media>();
        try { items = await Audio.ScanAsync(c, progress, ct, warnings).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { warnings.Add("Scan stopped: " + ex.Message); }
        var result = GroupFiles(c, items);
        var complete = warnings.Count == 0 && result.Skipped.Count == 0;
        var report = new { Command = "CheckDuplicates", Utc = DateTime.UtcNow.ToString("O"), MediaRoot = c.AppleMusic.MediaFolder, ExcludedImportRoot = c.AppleMusic.ImportFolder,
            Complete = complete, FilesScanned = items.Count, GroupCount = result.Groups.Count, FilesInGroups = result.Groups.Sum(g => g.Files.Count), MatchingPairCount = result.Groups.Sum(g => g.MatchingPairs.Count),
            DurationToleranceSeconds = c.Matching.DurationToleranceSeconds, Scope = "Local managed audio only; cloud-only songs and files elsewhere are not scanned.",
            Method = "Groups connect potential pairs; not every pair in a group necessarily matches. Review manually in Apple Music.", Warnings = warnings, result.Skipped, result.Groups };
        var lines = new StringBuilder("Music-Sync — Apple Music duplicate check (report only)\n");
        lines.AppendLine($"Files scanned: {report.FilesScanned}; potential duplicate groups: {report.GroupCount}; files in groups: {report.FilesInGroups}; matching pairs: {report.MatchingPairCount}");
        if (!complete) lines.AppendLine("INCOMPLETE: scan warnings or missing metadata prevent a full duplicate check.");
        else if (report.GroupCount == 0) lines.AppendLine("No potential duplicates found among the scanned local files.");
        lines.AppendLine($"Media folder: {report.MediaRoot}\nExcluded import folder: {report.ExcludedImportRoot}\n{report.Scope}\n{report.Method}\nDuration tolerance: {report.DurationToleranceSeconds} seconds. No music files or sync state were changed.");
        foreach (var warning in warnings) lines.AppendLine("WARNING: " + warning);
        foreach (var skip in result.Skipped) lines.AppendLine($"SKIPPED: {skip.Path}: {skip.Reason}");
        int number = 0;
        foreach (var group in result.Groups)
        {
            lines.AppendLine($"\n[{++number}] {group.Artist} — {group.Album} — {group.Title}");
            foreach (var file in group.Files) lines.AppendLine($"  {file.Duration}s | {file.Path}\n    Artist: {Tag(file, "artist")}; album: {Tag(file, "album")}; title: {Tag(file, "title")}");
            foreach (var pair in group.MatchingPairs) lines.AppendLine($"  Potential pair: {pair.LeftPath} <-> {pair.RightPath} (duration difference: {pair.DurationDifferenceSeconds}s)");
        }
        Directory.CreateDirectory(c.Paths.Reports);
        string path = Path.Combine(c.Paths.Reports, "MusicSync-Duplicates-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..8]);
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Converters = { new SafeText(c) } });
        string text = RunReport.Redact(c, lines.ToString());
        await File.WriteAllTextAsync(path + ".json", json, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(path + ".txt", text, ct).ConfigureAwait(false);
        return path + ".txt";
    }
}
