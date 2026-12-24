using MusicSync;

static class PlaylistChecks
{
    public static void Run(Config c, List<Media> files)
    {
        var numbered = new Media { Tags = { ["title"] = "Track 8", ["artist"] = "Test", ["album"] = "Record", ["track"] = "2/10" } };
        if (!ApplePlaylist.Matches("Track 2 Track 8 Test Record 1 minute", numbered) ||
            !ApplePlaylist.Matches("Track 8 Test Record 1 minute", numbered) ||
            !ApplePlaylist.Matches("Track 2 Track 8 1 minute", numbered, album: true) ||
            ApplePlaylist.Matches("Track 3 Track 8 Test Record 1 minute", numbered) ||
            ApplePlaylist.Matches("Track 2 Other Test Record 1 minute", numbered) ||
            ApplePlaylist.Loaded("AMP.Services.CommonModels.TrackLockup") || ApplePlaylist.Loaded(""))
            throw new Exception("Verify numbered and unnumbered labels without accepting unrelated or unloaded rows.");
        if (PlaylistSync.DisplayName("Favorite Tracks") != "Favorite Tracks" ||
            PlaylistSync.DisplayName("a/b") != "a_b") throw new Exception("Use the source name without a prefix or suffix.");
        var state = Journal.Load(c);
        var snapshot = state.Snapshots.Single();
        var index = files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var link = state.ApplePlaylists[snapshot.PlaylistId];
        link.Name = "Music-Sync - iPod fixture [abcd1234]";
        var upgrade = PlaylistSync.Prepare(c, state, snapshot, index, new())!;
        if (upgrade.Name != snapshot.Name || upgrade.Link.AppleId != "fixture-id" || upgrade.Name == upgrade.Link.Name)
            throw new Exception("Existing playlists must migrate even when the song order is unchanged.");
        upgrade.Remember(upgrade.Link.AppleId);
        var unchanged = PlaylistSync.Prepare(c, Journal.Load(c), snapshot, index, new());
        if (unchanged?.Link.Name != snapshot.Name || unchanged.Link.AppleId != "fixture-id")
            throw new Exception("Check the saved ID even when the source is unchanged.");
        unchanged.Remember("");
        unchanged.Remember("replacement-id");
        if (Journal.Load(c).ApplePlaylists[snapshot.PlaylistId].AppleId != "replacement-id")
            throw new Exception("Persist the replacement playlist ID after deletion.");
        var first = state.Tracks["existing"];
        var second = state.Tracks["new"];
        var missing = new Track { Id = "missing" };
        state.Tracks.Add(missing.Id, new() { Track = missing, Stage = "Review" });
        snapshot.Entries = Enumerable.Repeat(first.Track, 498).Append(missing).Append(second.Track).ToList();
        var report = new RunReport();
        var partial = PlaylistSync.Prepare(c, state, snapshot, index, report)!;
        if (partial.Tracks.Count != 499 || !report.Counts.Warnings.Any(w => w.Contains("Skipped 1")))
            throw new Exception("Available occurrences must be preserved when one track is unavailable.");

        var late = state.Tracks[missing.Id];
        late.Confirm(files[1], "Fixture");
        var full = PlaylistSync.Prepare(c, state, snapshot, index, report)!;
        if (full.Tracks.Count != 500 || full.Tracks[498].Path != late.Destination)
            throw new Exception("The recovered song must be inserted at its original position.");

        snapshot.Entries = [second.Track, first.Track, second.Track];
        var reordered = PlaylistSync.Prepare(c, state, snapshot, index, report)!;
        var file = reordered.WriteBatch(reordered.Tracks);
        if (!File.ReadAllLines(file).SequenceEqual(["#EXTM3U", second.Destination, first.Destination, second.Destination]) ||
            !Paths.Within(file, c.Paths.Workspace)) throw new Exception("The M3U8 must follow the snapshot, including repeats.");
        first.Excluded = true;
        snapshot.Entries = [first.Track];
        if (PlaylistSync.Prepare(c, state, snapshot, index, report) != null) throw new Exception("Never clear a playlist on total match failure.");
        snapshot.Entries.Clear();
        if (PlaylistSync.Prepare(c, state, snapshot, index, report)?.Tracks.Count != 0) throw new Exception("Mirror an explicitly empty playlist.");
    }
}
