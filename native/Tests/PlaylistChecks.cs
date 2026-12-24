using MusicSync;

static class PlaylistChecks
{
    static void Membership()
    {
        static Media Song(int i) => new() { Path = $"{i}.m4a", Tags = { ["title"] = $"Song {i}", ["artist"] = "Test", ["album"] = "Record" } };
        static string Row(int i) => $"Song {i} Test Record 1 minute";
        var rows = Enumerable.Range(0, 505).Select(Row).ToList();
        var tracks = Enumerable.Range(0, 505).Select(Song).ToList();
        var reversed = ApplePlaylist.Compare(rows, [.. tracks.AsEnumerable().Reverse()]);
        if (!reversed.Keep.SequenceEqual(tracks) || reversed.Add.Count != 0 || reversed.Remove.Count != 0)
            throw new Exception("A reordered 505-song source must leave Apple Music untouched.");

        var mixed = ApplePlaylist.Compare(rows, [.. Enumerable.Range(0, 7).Select(i => Song(i + 505)), .. tracks.Skip(7).Reverse()]);
        if (mixed.Rebuild || !mixed.Keep.SequenceEqual(tracks.Skip(7)) || !mixed.Remove.SequenceEqual(Enumerable.Range(0, 7)) ||
            !mixed.Add.Select(m => m.Path).SequenceEqual(Enumerable.Range(505, 7).Select(i => Song(i).Path)))
            throw new Exception("Keep 498 shared entries in Apple Music order and append just the seven new songs.");

        var repeats = ApplePlaylist.Compare([Row(2), Row(1), Row(1)], [tracks[1], tracks[2], tracks[2]]);
        if (!repeats.Keep.SequenceEqual([tracks[2], tracks[1]]) || !repeats.Add.SequenceEqual([tracks[2]]) ||
            !repeats.Remove.SequenceEqual([2])) throw new Exception("Count repeated songs individually.");
        if (ApplePlaylist.Compare(rows, tracks[9..]).Rebuild || !ApplePlaylist.Compare(rows, tracks[10..]).Rebuild ||
            !ApplePlaylist.Compare(rows, []).Rebuild || ApplePlaylist.Compare([], tracks).Rebuild)
            throw new Exception("Rebuild for ten or more removals, never for additions alone.");
        try
        {
            ApplePlaylist.Compare([Row(1), "AMP.Services.CommonModels.TrackLockup"], tracks);
            throw new Exception("Never plan a removal for an unreadable row.");
        }
        catch (IOException) { }
    }

    public static void Run(Config c, List<Media> files)
    {
        Membership();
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
        var staged = unchanged.Replacement(unchanged.Tracks);
        staged.Remember("replacement-id");
        var saved = Journal.Load(c);
        var retry = PlaylistSync.Prepare(c, saved, snapshot, index, new())!;
        if (retry.Link.AppleId != "fixture-id" || retry.Replacement(retry.Tracks).Name != staged.Name ||
            retry.Link.Replacement?.AppleId != "replacement-id" || staged.Name == retry.Name)
            throw new Exception("An interrupted rebuild must keep the original link and reuse the temporary playlist.");
        retry.AdoptReplacement();
        if (retry.Link.Replacement != null || retry.Link.Name != staged.Name || retry.Name != snapshot.Name)
            throw new Exception("Remember the replacement before renaming it to the original title.");
        retry.Remember(retry.Link.AppleId);
        if (Journal.Load(c).ApplePlaylists[snapshot.PlaylistId].AppleId != "replacement-id")
            throw new Exception("Persist the replacement playlist ID after deletion.");
        retry.Remember("");
        retry.Remember("recreated-id");
        if (Journal.Load(c).ApplePlaylists[snapshot.PlaylistId].AppleId != "recreated-id")
            throw new Exception("Persist the recreated playlist ID after manual deletion.");
        var first = state.Tracks["existing"];
        var second = state.Tracks["new"];
        var missing = new Track { Id = "missing" };
        state.Tracks.Add(missing.Id, new() { Track = missing, Stage = "Review" });
        snapshot.Entries = Enumerable.Repeat(first.Track, 498).Append(missing).Append(second.Track).ToList();
        var report = new RunReport();
        var partial = PlaylistSync.Prepare(c, state, snapshot, index, report)!;
        if (partial.Tracks.Count != 499 || !report.Counts.Warnings.Any(w => w.Contains("Skipped 1")))
            throw new Exception("Available occurrences must be preserved when one track is unavailable.");
        try
        {
            ApplePlaylist.Compare(["Unverified song"], partial.Tracks, partial.Complete);
            throw new Exception("Unverified source entries must block removals.");
        }
        catch (IOException) { }

        var late = state.Tracks[missing.Id];
        late.Confirm(files[1], "Fixture");
        var full = PlaylistSync.Prepare(c, state, snapshot, index, report)!;
        if (!full.Complete || full.Tracks.Count != 500 || full.Tracks[498].Path != late.Destination)
            throw new Exception("Include recovered songs in the source snapshot.");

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
