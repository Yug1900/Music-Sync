using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync;

public sealed class Song
{
    public required Track Track { get; set; }
    public string Playlist { get; set; } = "";
    public required string Stage { get; set; }
    public string Reason { get; set; } = "";
    public string UpdatedUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public bool Excluded { get; set; }
    public string Source { get; set; } = "";
    public string Copy { get; set; } = "";
    public string CopyHash { get; set; } = "";
    public string Output { get; set; } = "";
    public string OutputHash { get; set; } = "";
    public string Import { get; set; } = "";
    public string SubmittedUtc { get; set; } = "";
    public string Destination { get; set; } = "";
    public string[] Candidates { get; set; } = [];
    public object? MatchEvidence { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ImportRenameFrom { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ManualImport { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool MissingDestination { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PendingRemoval { get; set; }
    [JsonExtensionData] public Dictionary<string,JsonElement> Extra { get; set; } = [];

    [JsonIgnore] public bool HandedOff => !string.IsNullOrEmpty(Import) || !string.IsNullOrEmpty(SubmittedUtc);
    [JsonIgnore] public bool Eligible => !Excluded && !HandedOff && Stage is not ("Confirmed" or "Ambiguous" or "Review" or "Unresolved");
    [JsonIgnore] public string Label => $"{Track.Artist} — {Track.Title}";

    internal void Set(string stage, string reason = "")
    {
        Stage = stage;
        Reason = reason;
        UpdatedUtc = DateTime.UtcNow.ToString("O");
    }

    internal void Confirm(Media media, string method)
    {
        Destination = media.Path;
        MatchEvidence = new { Method = method, media.Duration, media.Tags, ConfirmedUtc = DateTime.UtcNow };
        MissingDestination = false;
        Set("Confirmed");
    }
}

public sealed class Journal
{
    public required int SchemaVersion { get; set; }
    public required string Server { get; set; }
    public required string MediaRoot { get; set; }
    public required string ImportRoot { get; set; }
    public bool CopyBehaviorValidated { get; set; }
    public required Dictionary<string,Song> Tracks { get; set; }
    public List<Snapshot> Snapshots { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Snapshot? LastSnapshot { get; set; }
    private bool migrating;
    public Dictionary<string, PlaylistLink> ApplePlaylists { get; set; } = [];
    public bool Reconciled { get; set; }
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra { get; set; }

    internal IEnumerable<Track> ActiveTracks() => Snapshots.Where(s => !s.Unavailable)
        .SelectMany(s => s.Entries).DistinctBy(t => t.Id);

    public IEnumerable<Song> Current() => ActiveTracks().Select(t => Tracks[t.Id]);

    internal void ReplaceSources(List<Snapshot> sources)
    {
        // Failed requests and unavailable individual songs still reserve their IDs.
        var selected = sources.SelectMany(s => s.SelectedIds).ToHashSet();
        foreach (var id in Snapshots.SelectMany(s => s.SelectedIds).Except(selected))
            if (Tracks.TryGetValue(id, out var song) && !string.IsNullOrEmpty(song.SubmittedUtc))
                song.PendingRemoval = true;
        foreach (var id in selected)
            if (Tracks.TryGetValue(id, out var song)) song.PendingRemoval = false;
        Snapshots = sources;
    }

    public Dictionary<string,string> Membership() => Snapshots
        .SelectMany(s => s.Entries.Select(t => (t.Id, Name: s.Unavailable ? s.Name + " (unavailable)" : s.Name))
            .Concat(s.UnavailableSongs.Select(id => (Id: id, Name: s.Name + " (unavailable)"))))
        .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.Name).Distinct()));

    internal static IDisposable Lock(Config c)
    {
        string path = c.Paths.StateFile + ".lock";
        Paths.Safe(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33)
        { throw new IOException("Another sync owns the library. Wait for it to finish.", e); }
    }

    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static Journal Load(Config c)
    {
        string path = c.Paths.StateFile, server = c.Navidrome.Url.TrimEnd('/');
        Paths.Safe(path);
        Journal? journal;
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            journal = JsonSerializer.Deserialize<Journal>(file, Json);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (File.Exists(path + ".bak") || File.Exists(path + ".v1.bak")) throw new InvalidDataException("The sync journal is missing. Restore its verified backup before continuing.");
            return new() { Server = server, SchemaVersion = 2, Tracks = [], MediaRoot = c.AppleMusic.MediaFolder, ImportRoot = c.AppleMusic.ImportFolder };
        }
        catch (JsonException e) { throw new InvalidDataException("Cannot read the sync journal. Restore a verified backup.", e); }
        if (journal?.SchemaVersion is not (1 or 2) || journal.Server != server ||
            !StringComparer.OrdinalIgnoreCase.Equals(journal.MediaRoot, c.AppleMusic.MediaFolder) ||
            !StringComparer.OrdinalIgnoreCase.Equals(journal.ImportRoot, c.AppleMusic.ImportFolder))
            throw new InvalidDataException("The sync journal belongs to another server, media folder or version. Check Settings before continuing.");
        if (journal.SchemaVersion == 1)
        {
            journal.Snapshots = journal.LastSnapshot == null ? [] : [journal.LastSnapshot];
            journal.LastSnapshot = null;
            journal.SchemaVersion = 2;
            journal.migrating = true;
        }
        if (journal.Tracks is null || journal.Snapshots == null || journal.ApplePlaylists == null ||
            journal.Snapshots.Any(s => s?.Entries == null || s.UnavailableSongs == null || s.UnavailableSongs.Any(string.IsNullOrWhiteSpace) ||
                s.Entries.Any(t => t == null || string.IsNullOrEmpty(t.Id) || !journal.Tracks.ContainsKey(t.Id))) ||
            journal.Tracks.Any(pair => string.IsNullOrEmpty(pair.Key) || pair.Value?.Track?.Id != pair.Key ||
            pair.Value.Candidates is null || pair.Value.Stage is not ("Confirmed" or "Review" or "Ambiguous" or "Unresolved" or
                "Eligible" or "Failed" or "CopyInProgress" or "CopyComplete" or "TranscodeInProgress" or "TranscodeComplete" or "Submitted" or "SubmissionInProgress") ||
            (pair.Value.Stage is "Submitted" or "SubmissionInProgress" && !pair.Value.HandedOff)))
            throw new InvalidDataException("Incomplete track records. Restore a verified journal before continuing.");
        return journal;
    }

    internal void Save(Config c)
    {
        Write(c.Paths.StateFile, this, migrating ? ".v1.bak" : ".bak");
        migrating = false;
    }

    internal static void Write<T>(string path, T data, string suffix = ".bak")
    {
        Paths.Safe(path);
        Paths.Safe(path + suffix);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(true);
            }
            if (!File.Exists(path)) { File.Move(temp, path); return; }
            for (int i = 0; ; i++)
            {
                try { File.Replace(temp, path, path + suffix, true); return; }
                catch (IOException ex) when (i < 20 && (ex.HResult & 0xffff) is 32 or 33 or 1175) { Thread.Sleep(100); }
            }
        }
        finally { File.Delete(temp); }
    }
}
