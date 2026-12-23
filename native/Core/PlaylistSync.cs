using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicSync;

public sealed class PlaylistLink
{
    public required string Name { get; set; }
    public string AppleId { get; set; } = "";
    public string VerifiedHash { get; set; } = "";
}

internal sealed class PlaylistSync(Config config, Journal journal, PlaylistLink link, List<Media> tracks, string hash)
{
    internal PlaylistLink Link => link;
    internal List<Media> Tracks => tracks;
    internal string Name { get; } = DisplayName(journal.LastSnapshot!.Name);

    internal static string DisplayName(string source)
    {
        string name = string.Join("_", source.Split(Path.GetInvalidFileNameChars()));
        if (name.Length > 80) name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
        name = name.TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(name) || System.Text.RegularExpressions.Regex.IsMatch(name,
            @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Choose a playlist name that Windows can use as a file name.");
        return name;
    }

    internal static PlaylistSync? Prepare(Config c, Journal journal, List<Media> index, RunReport report)
    {
        var snapshot = journal.LastSnapshot!;
        var files = index.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
        var tracks = new List<Media>();
        foreach (var entry in snapshot.Entries)
        {
            var song = journal.Tracks[entry.Id];
            if (song.Excluded || song.Stage != "Confirmed" || !files.TryGetValue(song.Destination, out var media)) continue;
            Imports.Check(media.Path, c.AppleMusic.MediaFolder);
            if (Paths.Within(media.Path, c.AppleMusic.ImportFolder) || media.Path.Any(char.IsControl) ||
                !Path.IsPathFullyQualified(media.Path) || !File.Exists(media.Path))
                throw new InvalidDataException("A playlist path is no longer safe or available. Check matches again.");
            tracks.Add(media);
        }
        int missing = snapshot.Entries.Count - tracks.Count;
        if (missing > 0)
        {
            report.Counts.Warnings.Add($"Apple Music playlist has {tracks.Count} verified entries. Skipped {missing} unavailable entries.");
            if (tracks.Count == 0) return null;
        }
        string name = DisplayName(snapshot.Name);
        if (!journal.ApplePlaylists.TryGetValue(snapshot.PlaylistId, out var link))
        {
            if (tracks.Count == 0) return null;
            link = new() { Name = name };
            journal.ApplePlaylists.Add(snapshot.PlaylistId, link);
        }
        if (link.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || string.IsNullOrWhiteSpace(link.Name))
            throw new InvalidDataException("Invalid managed playlist name.");
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(tracks.Select(m => m.Path))));
        if (link.AppleId == "") link.Name = name;
        if (link.Name == name && link.VerifiedHash == hash)
        {
            report.Diagnostics.Add("Apple Music playlist unchanged.");
            return null;
        }
        // Invalidate the last receipt before any edits, even if a later run reverts to the old order.
        link.VerifiedHash = "";
        journal.Save(c);
        return new(c, journal, link, tracks, hash);
    }

    internal void Remember(string appleId)
    {
        link.AppleId = appleId;
        link.Name = Name;
        journal.Save(config);
    }

    internal void Complete()
    {
        if (string.IsNullOrEmpty(link.AppleId)) throw new InvalidDataException("Apple Music playlist was not identified.");
        link.VerifiedHash = hash;
        journal.Save(config);
    }

    internal string WriteBatch(IEnumerable<Media> batch)
    {
        string dir = Path.Combine(config.Paths.Workspace, Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, Name + ".m3u8");
        Imports.Check(path, config.Paths.Workspace);
        Directory.CreateDirectory(dir);
        try
        {
            using var output = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false));
            output.WriteLine("#EXTM3U");
            foreach (var media in batch) output.WriteLine(media.Path);
            return path;
        }
        catch
        {
            File.Delete(path);
            Directory.Delete(dir);
            throw;
        }
    }
}
