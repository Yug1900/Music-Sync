using System.Text.Json;

namespace MusicSync;

public sealed class LibraryEntry
{
    public required string Path { get; set; }
    public required string Title { get; set; }
    public required string Artist { get; set; }
    public required string Album { get; set; }
    public long Size { get; set; }
    public double Duration { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public DateTime? MissingSince { get; set; }
    public bool Submitted { get; set; }
    public List<string> TrackIds { get; set; } = [];
}

public sealed class Library
{
    public required string MediaRoot { get; init; }
    public DateTime? Scanned { get; set; }
    public List<LibraryEntry> Files { get; init; } = [];

    static string Location(Config c) => c.Paths.StateFile + ".library.json";

    public static Library Load(Config c)
    {
        string path = Location(c);
        Paths.Safe(path);
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var library = JsonSerializer.Deserialize<Library>(stream, Journal.Json);
            if (library?.Files == null || !StringComparer.OrdinalIgnoreCase.Equals(library.MediaRoot, c.AppleMusic.MediaFolder) ||
                library.Files.Any(f => f?.TrackIds == null || !Paths.Within(f.Path, library.MediaRoot)))
                throw new InvalidDataException("Check the library history and configured media folder.");
            return library;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (File.Exists(path + ".bak")) throw new InvalidDataException("Library history is missing. Check its backup.");
            return new Library { MediaRoot = c.AppleMusic.MediaFolder };
        }
    }

    internal void Refresh(Config c, Journal journal, List<Media> index, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var paths = Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var links = journal.Tracks.Values.Where(s => s.Stage == "Confirmed")
            .ToLookup(s => s.Destination, StringComparer.OrdinalIgnoreCase);
        var currentPaths = index.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Files.Where(f => !currentPaths.Contains(f.Path))
            .ToLookup(f => (f.Size, f.Duration, f.Artist, f.Album, f.Title));
        var incoming = index.Where(m => !paths.ContainsKey(m.Path)).ToLookup(m => (m.Size, m.Duration,
            m.Tags.GetValueOrDefault("artist", ""), m.Tags.GetValueOrDefault("album", ""), m.Tags.GetValueOrDefault("title", "")));

        foreach (var media in index)
        {
            ct.ThrowIfCancellationRequested();
            string title = media.Tags.GetValueOrDefault("title", "");
            string artist = media.Tags.GetValueOrDefault("artist", "");
            string album = media.Tags.GetValueOrDefault("album", "");
            if (!paths.TryGetValue(media.Path, out var file))
            {
                var key = (media.Size, media.Duration, artist, album, title);
                // Only join a move when the old and new files match one to one.
                if (title.Length > 0 && artist.Length > 0 && media.Duration > 0 &&
                    missing[key].Count() == 1 && incoming[key].Count() == 1)
                {
                    file = missing[key].Single();
                    file.Path = media.Path;
                }
                else
                {
                    file = new LibraryEntry { Path = media.Path, Title = title, Artist = artist, Album = album, FirstSeen = now };
                    Files.Add(file);
                }
            }
            file.Title = title;
            file.Artist = artist;
            file.Album = album;
            file.Size = media.Size;
            file.Duration = media.Duration;
            file.LastSeen = now;
            file.MissingSince = null;
            foreach (var song in links[media.Path])
            {
                if (!file.TrackIds.Contains(song.Track.Id)) file.TrackIds.Add(song.Track.Id);
                file.Submitted |= song.HandedOff;
            }
        }
        foreach (var file in Files)
            if (!currentPaths.Contains(file.Path)) file.MissingSince ??= now;
        ct.ThrowIfCancellationRequested();
        Scanned = now;
        Journal.Write(Location(c), this);
    }
}
