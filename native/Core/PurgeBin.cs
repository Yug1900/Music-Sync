using System.Text.Json;

namespace MusicSync;

public sealed class PurgeBin(string configPath)
{
    internal Func<PlaylistSync, Action<Media>, CancellationToken, Task> DeleteFromLibrary { get; init; } = ApplePlaylist.PurgeAsync;

    public static List<Song> Songs(Journal journal)
    {
        var selected = journal.Snapshots.SelectMany(s => s.SelectedIds).ToHashSet();
        var inUse = journal.Tracks.Values.Where(s => selected.Contains(s.Track.Id))
            .SelectMany(s => s.Stage == "Confirmed" ? [s.Destination] : s.Candidates.Append(s.Destination))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return journal.Tracks.Values.Where(s => s.PendingRemoval && s.Stage == "Confirmed" && !s.Excluded &&
            !string.IsNullOrEmpty(s.SubmittedUtc) && !string.IsNullOrEmpty(s.OutputHash) && !string.IsNullOrEmpty(s.Destination) &&
            !selected.Contains(s.Track.Id) && !inUse.Contains(s.Destination) && File.Exists(s.Destination)).ToList();
    }

    public sealed record Group(string Label, List<Song> Songs);

    static IEnumerable<(string Key, string Name)> Artists(Track track)
    {
        bool found = false;
        if (track.Extra?.GetValueOrDefault("artists") is { ValueKind: JsonValueKind.Array } credits)
        {
            foreach (var credit in credits.EnumerateArray())
            {
                if (credit.ValueKind != JsonValueKind.Object || !credit.TryGetProperty("id", out var id) ||
                    !credit.TryGetProperty("name", out var name) || string.IsNullOrWhiteSpace(name.ToString())) continue;
                found = true;
                yield return (id.ToString(), name.ToString());
            }
        }
        if (!found) yield return (track.Extra?.TryGetValue("artistId", out var primary) == true ? primary.ToString() : track.Artist, track.Artist);
    }

    public static List<Group> Groups(List<Song> songs, SourceKind by)
    {
        static string Count(int n) => $"{n} song{(n == 1 ? "" : "s")}";
        IEnumerable<Group> groups = by switch
        {
            SourceKind.Song => songs.Select(s => new Group($"{s.Track.Title}   ·   {s.Track.Artist}   ·   {s.Track.Album}", [s])),
            SourceKind.Album => songs.GroupBy(s => s.Track.Extra?.TryGetValue("albumId", out var id) == true && !string.IsNullOrWhiteSpace(id.ToString())
                ? id.ToString() : $"{s.Track.Artist}\0{s.Track.Album}").Select(g =>
                {
                    var artists = g.Select(s => s.Track.Artist).Distinct().Take(2).ToList();
                    return new Group($"{g.First().Track.Album}   ·   {(artists.Count == 1 ? artists[0] : "Various artists")}   ·   {Count(g.Count())}", g.ToList());
                }),
            SourceKind.Artist => songs.SelectMany(s => Artists(s.Track).DistinctBy(a => a.Key).Select(a => (a.Key, a.Name, Song: s)))
                .GroupBy(x => x.Key).Select(g => new Group($"{g.First().Name}   ·   {Count(g.Count())}", g.Select(x => x.Song).ToList())),
            _ => throw new ArgumentOutOfRangeException(nameof(by))
        };
        return groups.OrderBy(g => g.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static List<Song> CheckSelection(Journal journal, List<Song> selection)
    {
        var pending = Songs(journal).ToDictionary(s => s.Track.Id);
        if (selection.Count == 0 || selection.Any(old => !pending.TryGetValue(old.Track.Id, out var song) ||
            song.Destination != old.Destination || song.OutputHash != old.OutputHash || song.SubmittedUtc != old.SubmittedUtc))
            throw new InvalidOperationException("The selection changed. Refresh the Purge bin and try again.");
        return selection.Select(s => pending[s.Track.Id]).ToList();
    }

    public void Keep(List<Song> selection)
    {
        var config = Config.Load(configPath);
        var c = config.Expanded();
        using var guard = Journal.Lock(c);
        var journal = Journal.Load(c);
        var songs = CheckSelection(journal, selection);
        config.IndividualSongs = config.IndividualSongs.Concat(songs.Select(s => s.Track.Selection())).DistinctBy(t => t.Id).ToList();
        config.Save(configPath);
        foreach (var song in songs) song.PendingRemoval = false;
        journal.Save(c);
    }

    public async Task RemoveAsync(List<Song> selection, string confirmation, CancellationToken ct)
    {
        if (confirmation != "REMOVE") throw new InvalidOperationException("Confirm removal in the Purge bin.");
        var c = Config.Load(configPath).Expanded();
        c.Validate();
        using var guard = Journal.Lock(c);
        var journal = Journal.Load(c);
        var songs = CheckSelection(journal, selection);
        var report = new RunReport();
        var sources = await Navidrome.ReadSourcesAsync(c, journal, report, ct);
        if (report.Partial) throw new InvalidOperationException("Some sources are unavailable. Check Sources and try again.");
        var index = await Audio.ScanAsync(c, null, ct);
        var match = new Matching(c);
        var byTitle = index.ToLookup(m => match.Normalize(m.Tags.GetValueOrDefault("title")));
        var selected = sources.SelectMany(s => s.Entries).DistinctBy(t => t.Id).ToList();
        var selectedIds = selected.Select(t => t.Id).ToHashSet();
        var selectedTitles = selected.ToLookup(t => match.Normalize(t.Title));
        var inUse = selected.Select(t => journal.Tracks.GetValueOrDefault(t.Id)?.Destination).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
        var tracks = new List<Media>();
        void Verify(Media media)
        {
            ct.ThrowIfCancellationRequested();
            c.CheckCurrent();
            Imports.Check(media.Path, c.AppleMusic.MediaFolder);
            if (Paths.Within(media.Path, c.AppleMusic.ImportFolder) || media.Path.Any(char.IsControl) ||
                !Imports.Intact(media.Path, files[media.Path].OutputHash))
                throw new IOException("The Apple Music file changed. Check the library before removing it.");
        }

        foreach (var song in songs)
        {
            string title = match.Normalize(song.Track.Title);
            var result = match.Find(song.Track, byTitle[title]);
            if (result.Kind != "Unique" || !string.Equals(result.Candidates[0].Path, song.Destination, StringComparison.OrdinalIgnoreCase) ||
                !files.TryAdd(song.Destination, song))
                throw new InvalidOperationException($"Cannot verify a unique copy of {song.Label}. Check the library first.");
            var media = result.Candidates[0];
            if (selectedIds.Contains(song.Track.Id) || inUse.Contains(media.Path) ||
                selectedTitles[title].Any(t => match.Find(t, [media]).Candidates.Count > 0))
                throw new InvalidOperationException($"{song.Label} may still be needed. Check matches again.");
            Verify(media);
            tracks.Add(media);
        }

        string name = $"Music-Sync purge {Guid.NewGuid():N}";
        var plan = new PlaylistSync(c, journal, new PlaylistLink { Name = name }, tracks, name);
        try
        {
            await DeleteFromLibrary(plan, Verify, ct);
            if (tracks.Any(m => File.Exists(m.Path))) throw new IOException("Apple Music did not remove every selected file.");
        }
        finally
        {
            // Apple Music can stop partway through a batch. Keep every remaining file available for review.
            var missing = tracks.Where(m => !File.Exists(m.Path)).ToList();
            if (missing.Count > 0)
            {
                var after = await Audio.ScanAsync(c, null, CancellationToken.None);
                foreach (var media in missing)
                    if (!File.Exists(media.Path)) files[media.Path].PendingRemoval = false;
                journal.Save(c);
                Library.Load(c).Refresh(c, journal, after, CancellationToken.None);
            }
        }
    }
}
