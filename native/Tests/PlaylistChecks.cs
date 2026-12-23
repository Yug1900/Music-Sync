using MusicSync;

static class PlaylistChecks
{
    public static void Run(Config c, List<Media> files)
    {
        var state = Journal.Load(c);
        var snapshot = state.LastSnapshot!;
        var first = state.Tracks["existing"];
        var second = state.Tracks["new"];
        var missing = new Track { Id = "missing" };
        state.Tracks.Add(missing.Id, new() { Track = missing, Stage = "Review" });
        snapshot.Entries = Enumerable.Repeat(first.Track, 498).Append(missing).Append(second.Track).ToList();
        var report = new RunReport();
        var partial = PlaylistSync.Prepare(c, state, files, report)!;
        if (partial.Tracks.Count != 499 || !report.Counts.Warnings.Any(w => w.Contains("Skipped 1")))
            throw new Exception("Available occurrences must be preserved when one track is unavailable.");
        partial.Complete();

        var late = state.Tracks[missing.Id];
        late.Confirm(files[1], "Fixture");
        var full = PlaylistSync.Prepare(c, state, files, report)!;
        if (full.Tracks.Count != 500 || full.Tracks[498].Path != late.Destination)
            throw new Exception("The recovered song must be inserted at its original position.");

        snapshot.Entries = [second.Track, first.Track, second.Track];
        var reordered = PlaylistSync.Prepare(c, state, files, report)!;
        var file = reordered.WriteBatch(reordered.Tracks);
        if (!File.ReadAllLines(file).SequenceEqual(["#EXTM3U", second.Destination, first.Destination, second.Destination]) ||
            !Paths.Within(file, c.Paths.Workspace)) throw new Exception("The M3U8 must follow the snapshot, including repeats.");
        reordered.Complete();
        first.Excluded = true;
        snapshot.Entries = [first.Track];
        if (PlaylistSync.Prepare(c, state, files, report) != null) throw new Exception("Never clear a playlist on total match failure.");
        snapshot.Entries.Clear();
        if (PlaylistSync.Prepare(c, state, files, report)?.Tracks.Count != 0) throw new Exception("Mirror an explicitly empty playlist.");
    }
}
