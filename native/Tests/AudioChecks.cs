namespace MusicSync;

public static class AudioChecks
{
    public static async Task Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "music-sync-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var c = new Config();
            c.Tools.FFmpeg = Config.ResolveTool(c.Tools.FFmpeg, "FFmpeg");
            c.Tools.FFprobe = Config.ResolveTool(c.Tools.FFprobe, "FFprobe");
            c.AppleMusic.MediaFolder = Path.Combine(root, "Managed");
            c.AppleMusic.ImportFolder = Path.Combine(c.AppleMusic.MediaFolder, "Import");
            Directory.CreateDirectory(c.AppleMusic.ImportFolder);
            c.Source.Root = Path.Combine(root, "Source");
            Directory.CreateDirectory(c.Source.Root);

            var source = Path.Combine(c.Source.Root, "source with spaces.flac");
            var output = Path.Combine(c.AppleMusic.MediaFolder, "song.m4a");
            await Audio.RunAsync(c.Tools.FFmpeg,
                ["-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                 "sine=frequency=440:sample_rate=48000:duration=0.3", "-f", "lavfi", "-i",
                 "color=c=red:s=32x32:d=0.3", "-map", "0:a", "-c:a", "flac", "-sample_fmt", "s32",
                 "-bits_per_raw_sample", "24", "-map", "1:v", "-c:v", "mjpeg", "-frames:v", "1",
                 "-disposition:v", "attached_pic", "-metadata", "artist=RÜFÜS",
                 "-metadata", "artists=RÜFÜS;Hans Zimmer", "-metadata", "lyrics=First line\nCafé 日本語",
                 "-metadata", "track=01/12", "-metadata", "mood=Carefree", source], "Cannot synthesize FLAC fixture", default);

            await CheckVirtualPaths(c);
            var original = await Audio.ProbeAsync(c, source, default);
            Check(original.Bits == 24 && original.Rate == 48000 && original.Artwork, "Fixture depth, sample rate and artwork");
            var temporary = output + ".partial";
            await Audio.ConvertAsync(c, source, temporary, default);
            File.Move(temporary, output);
            var result = await Audio.ProbeAsync(c, output, default);
            Check(result.Codec == "alac" && result.Bits == 16 && result.Rate == 44100 && result.Channels == original.Channels,
                "Converted audio profile");
            Check(Mp4MetadataV2.ReadCover(output) is [0xff,0xd8,..], "Embedded cover can be read without launching tools");
            Check(result.Artwork && result.ArtworkCodec == "mjpeg", "Converted JPEG artwork");
            foreach (var key in new[] { "artist", "artists", "lyrics", "track", "mood" })
                Check((result.Tags.GetValueOrDefault(key) ?? Mp4MetadataV2.ReadFreeform(output, key)) == original.Tags[key],
                    $"Preserved audio tag {key}");

            Task<string> AudioHash() => Audio.RunAsync(c.Tools.FFmpeg,
                ["-v", "error", "-i", output, "-map", "0:a:0", "-f", "hash", "-hash", "sha256", "-"],
                "Cannot hash decoded audio", default);
            var audioBefore = await AudioHash();
            var coverBefore = Mp4MetadataV2.ReadCover(output);
            var tags = new Dictionary<string, string> { ["extra_fixture"] = "additional value" };
            Mp4MetadataV2.Append(output, tags);
            Check(Mp4MetadataV2.ReadFreeform(output, "extra_fixture") == "additional value", "Appended custom tag");
            Check(coverBefore.SequenceEqual(Mp4MetadataV2.ReadCover(output)), "Metadata preserves artwork bytes");
            Check(audioBefore == await AudioHash(), "Metadata preserves decoded audio");

            var fastStart = Path.Combine(root, "front-moov.m4a");
            await Audio.RunAsync(c.Tools.FFmpeg,
                ["-v", "error", "-i", output, "-c", "copy", "-movflags", "+faststart", fastStart],
                "Cannot create fast-start fixture", default);
            var before = File.ReadAllBytes(fastStart);
            try
            {
                Mp4MetadataV2.Append(fastStart, tags);
                throw new InvalidOperationException("Accepted a non-trailing moov atom.");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("trailing", StringComparison.Ordinal))
            {
                Check(before.SequenceEqual(File.ReadAllBytes(fastStart)), "Rejected layout remains unchanged");
            }

            var shortSource = Path.Combine(c.Source.Root, "overstated-duration.flac");
            var bytes = File.ReadAllBytes(source);
            // STREAMINFO's 36-bit sample count claims 240,000 samples at 48 kHz.
            bytes[21] &= 0xf0;
            bytes[22] = 0;
            bytes[23] = 3;
            bytes[24] = 0xa9;
            bytes[25] = 0x80;
            File.WriteAllBytes(shortSource, bytes);
            try
            {
                await Audio.ConvertAsync(c, shortSource, temporary, default);
                throw new InvalidOperationException("Overstated FLAC duration was accepted.");
            }
            catch (InvalidSourceAudioException ex) when (ex.Message.Contains("Decoded duration", StringComparison.Ordinal))
            {
                Check(!File.Exists(temporary), "Truncated source was rejected before producing output");
            }

            await CheckPreparationAsync(c, root, source, shortSource);

            File.WriteAllText(Path.Combine(c.AppleMusic.ImportFolder, "ignored.m4a"), "invalid");
            c.Processing.ScanWorkers = 1;
            var serial = await Audio.ScanAsync(c, null, default);
            c.Processing.ScanWorkers = 4;
            var parallel = await Audio.ScanAsync(c, null, default);
            Check(serial.Count == 1 && parallel.Count == 1 && parallel[0].Path == serial[0].Path,
                "Managed scans agree and exclude the import folder");

            var broken = Path.Combine(c.AppleMusic.MediaFolder, "broken.m4a");
            File.WriteAllText(broken, "invalid");
            try
            {
                await Audio.ScanAsync(c, null, default);
                throw new InvalidOperationException("Incomplete managed scan was accepted.");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("scan is incomplete", StringComparison.Ordinal)) { }

            var warnings = new List<string>();
            var partial = await Audio.ScanAsync(c, null, default, warnings);
            Check(partial.Count == 1 && warnings.Count == 1, "Duplicate report receives partial results and a warning");

            using var tracker = new MediaChangeTracker(c.AppleMusic.MediaFolder);
            var album = Path.Combine(c.AppleMusic.MediaFolder, "New album");
            Directory.CreateDirectory(album);
            var imported = Path.Combine(album, "new.m4a");
            File.Copy(output, imported);
            using (File.Open(imported, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                try
                {
                    await Audio.VerifyAsync(c, parallel, tracker, default);
                    throw new InvalidOperationException("Managed audio still open for writing was accepted.");
                }
                catch (InvalidDataException ex) when (ex.InnerException is IOException) { }
            }
            var verified = await Audio.VerifyAsync(c, parallel, tracker, default);
            Check(verified.Count == 2 && verified.Contains(parallel[0]) && verified.Any(item => item.Path == imported),
                "Incremental verification retains the baseline and adds new files");
            File.Delete(output);
            verified = await Audio.VerifyAsync(c, parallel, tracker, default);
            Check(verified.Count == 1 && verified[0].Path == imported,
                "Incremental verification detects changes while ignoring unchanged paths");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task CheckPreparationAsync(Config c, string root, string source, string shortSource)
    {
        c.Paths.Workspace = Path.Combine(root, "work");
        c.Paths.StateFile = Path.Combine(root, "state", "state.json");
        c.Navidrome.Url = "https://fixture.invalid";
        c.Processing.ReserveGiB = 0;

        var state = Journal.Load(c);
        var good = new Song { Track = new() { Id = "good", Duration = 0.3 }, Stage = "SourceResolved", Source = source };
        var repair = new Song { Track = new() { Id = "repair", Duration = 5 }, Stage = "SourceResolved", Source = shortSource };
        state.Tracks.Add(good.Track.Id, good);
        state.Tracks.Add(repair.Track.Id, repair);
        await Preparation.RunAsync(c, state, [good, repair], null, default);
        Check(good.Stage == "TranscodeComplete" && Imports.Intact(good.Copy, good.CopyHash) &&
            Imports.Intact(good.Output, good.OutputHash), "Preparation records verified copy and output");
        Check(repair.Stage == "Failed" && repair.CopyHash.Length == 0 && File.Exists(repair.Copy) && !File.Exists(repair.Output),
            "Failed decode retains the source copy and invalidates its hash");

        state = Journal.Load(c);
        good = state.Tracks["good"];
        repair = state.Tracks["repair"];
        var priorOutput = good.Output;
        var priorCopy = repair.Copy;
        await Preparation.RunAsync(c, state, [good], null, default);
        Check(good.Output == priorOutput && Imports.Intact(good.Output, good.OutputHash),
            "Verified output is reused across runs");

        File.Copy(source, shortSource, overwrite: true);
        File.WriteAllText(priorOutput, "changed");
        await Preparation.RunAsync(c, state, [good, repair], null, default);
        Check(good.Output != priorOutput && File.ReadAllText(priorOutput) == "changed" && Imports.Intact(good.Output, good.OutputHash),
            "Changed output remains untouched and is regenerated in a fresh directory");
        Check(repair.Stage == "TranscodeComplete" && repair.Copy != priorCopy && File.Exists(priorCopy) &&
            Imports.Intact(repair.Output, repair.OutputHash), "Repaired original is recopied and converted");
    }

    static async Task CheckVirtualPaths(Config c)
    {
        var previous = c.Source.ApiPathPrefix;
        c.Source.ApiPathPrefix = "/music/";
        var folder = Directory.CreateDirectory(Path.Combine(c.Source.Root, "Various Artists"));
        var file = Path.Combine(folder.FullName, "04 - Sample.flac");
        await Audio.RunAsync(c.Tools.FFmpeg,
            ["-v", "error", "-f", "lavfi", "-i", "sine=duration=1", "-metadata", "artist=Soloist",
             "-metadata", "album=Suite: III", "-metadata", "title=Test: Song",
             "-metadata", "track=6/12", "-metadata", "disc=1", file], "Cannot create test original", default);
        var track = new Track
        {
            Artist = "Soloist", Album = "Suite: III", Title = "Test: Song", Duration = 1,
            Extra = new() { ["size"] = System.Text.Json.JsonSerializer.SerializeToElement(new FileInfo(file).Length) }
        };
        var recovery = Directory.CreateDirectory(Path.Combine(c.Source.Root, "lost+found"));
        var recovered = Path.Combine(recovery.FullName, "recovered.flac");
        File.Copy(file, recovered);
        var resolver = new Paths.SourceResolver(c);
        track.Path = "Soloist/Suite III/04 - Test Song.flac";
        Check(await resolver.ResolveAsync(track, default) == file, "Find compilation without counting a Linux recovery copy");
        File.Delete(recovered);
        track.Path = "Soloist/Suite: III/04 - Test: Song.flac";
        Check(await resolver.ResolveAsync(track, default) == file, "Colons in virtual album and title");
        foreach (var invalid in new[] { "/music/A/B/file:stream.flac", "A/../file.flac", "C:/B/file.flac" })
        {
            track.Path = invalid;
            try { await resolver.ResolveAsync(track, default); throw new InvalidOperationException(invalid); }
            catch (InvalidDataException) { }
        }
        track.Path = "Soloist/Suite: III/04 - Test: Song.flac";
        track.Title = "Different";
        try { await resolver.ResolveAsync(track, default); throw new InvalidOperationException("Accepted mismatched tags"); }
        catch (FileNotFoundException) { }
        track.Title = "Test: Song";
        var copy = Path.Combine(c.Source.Root, "duplicate.flac");
        File.Copy(file, copy);
        try { await new Paths.SourceResolver(c).ResolveAsync(track, default); throw new InvalidOperationException("Accepted duplicate"); }
        catch (InvalidDataException e) when (e.Message.Contains("Multiple matching originals")) { }
        var artist = Directory.CreateDirectory(Path.Combine(c.Source.Root, "Soloist"));
        var preferred = Path.Combine(artist.FullName, "preferred.flac");
        File.Move(copy, preferred);
        Check(await new Paths.SourceResolver(c).ResolveAsync(track, default) == preferred,
            "Prefer a unique artist-folder match over an identical copy elsewhere");
        File.Delete(preferred);
        Check(await new Paths.SourceResolver(c).ResolveAsync(track, default) == file,
            "Fall back when the artist folder exists but has no match");

        track.Path = "Soloist/Suite III/01-06 - Test Song.flac";
        track.Number = "6";
        track.DiscNumber = "1";
        Check(await resolver.ResolveAsync(track, default) == file, "Matching FLAC tags override a stale filename number");
        var media = await Audio.ProbeAsync(c, file, default);
        Check(new Matching(c).Find(track, [media]).Kind == "Missing", "Managed files still require consistent filenames");
        foreach (var (number, disc) in new[] { ("5", "1"), ("6", "2"), ("", "1") })
        {
            track.Number = number;
            track.DiscNumber = disc;
            try { await resolver.ResolveAsync(track, default); throw new InvalidOperationException("Ignored conflicting numbering"); }
            catch (FileNotFoundException) { }
        }
        File.Delete(file);
        c.Source.ApiPathPrefix = previous;
    }

    private static void Check(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
    }
}
