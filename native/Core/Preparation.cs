using System.Security.Cryptography;

namespace MusicSync;

public static class Preparation
{
    internal static async Task RunAsync(Config c, Journal state, List<Song> selected,
        IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var songs = selected.Where(song => song.Eligible).ToList();
        ct.ThrowIfCancellationRequested();
        progress?.Report(new("Preparing audio", 0, songs.Count, "tracks processed"));
        if (songs.Count == 0) return;
        if (c.Processing.TranscodeWorkers is < 1 or > 8)
            throw new InvalidDataException("Use 1–8 transcode workers.");

        AssertSpace(c, songs);
        Paths.Safe(c.Paths.Workspace);
        Directory.CreateDirectory(c.Paths.Workspace);
        var jobs = new Queue<(Song Song, Task<Conversion> Work)>();
        using var workers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var processed = 0;

        void Record(Song song, string stage, string reason = "")
        {
            song.Set(stage, reason);
            state.Save(c);
        }

        void Report(Song song) => progress?.Report(new("Preparing audio", ++processed, songs.Count, "tracks processed", song.Label));

        async Task FinishAsync()
        {
            var (song, work) = jobs.Peek();
            var result = await work.ConfigureAwait(false);
            jobs.Dequeue();
            if (result.SourceInvalid) song.CopyHash = "";
            song.OutputHash = result.Hash;
            Record(song, result.Hash.Length != 0 ? "TranscodeComplete" : "Failed", result.Reason);
            Report(song);
        }

        try
        {
            foreach (var song in songs)
            {
                ct.ThrowIfCancellationRequested();
                if (jobs.Count == c.Processing.TranscodeWorkers) await FinishAsync().ConfigureAwait(false);
                bool copyReady;
                bool outputReady;
                try
                {
                    var owned = OwnedPaths(c, song);
                    outputReady = owned && Imports.Intact(song.Output, song.OutputHash);
                    copyReady = !outputReady && owned && Imports.Intact(song.Copy, song.CopyHash);
                    if (!outputReady && (!owned || Exists(song.Output) || (!copyReady && Exists(song.Copy))))
                    {
                        var dir = Path.Combine(c.Paths.Workspace, Guid.NewGuid().ToString("N"));
                        if (Exists(dir)) throw new IOException("The new workspace directory already exists.");
                        song.Copy = Path.Combine(dir, "source.flac");
                        song.Output = Path.Combine(dir, "output.m4a");
                        song.CopyHash = "";
                        song.OutputHash = "";
                        copyReady = false;
                    }
                }
                catch (Exception ex) when (IsTrackFailure(ex))
                {
                    Record(song, "Failed", ex.Message);
                    Report(song);
                    continue;
                }

                if (outputReady)
                {
                    Record(song, "TranscodeComplete");
                    Report(song);
                    continue;
                }

                if (!copyReady)
                {
                    song.CopyHash = "";
                    song.OutputHash = "";
                    Record(song, "CopyInProgress");
                    try
                    {
                        song.CopyHash = await CopyAsync(c, song, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsTrackFailure(ex))
                    {
                        Record(song, "Failed", ex.Message);
                        Report(song);
                        continue;
                    }
                    Record(song, "CopyComplete");
                }
                song.OutputHash = "";
                Record(song, "TranscodeInProgress");
                jobs.Enqueue((song, ConvertAsync(c, song.Copy, song.Output, workers.Token)));
            }

            while (jobs.Count > 0) await FinishAsync().ConfigureAwait(false);
        }
        finally
        {
            workers.Cancel();
            try { await Task.WhenAll(jobs.Select(job => job.Work)).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private static bool OwnedPaths(Config c, Song song)
    {
        if (string.IsNullOrWhiteSpace(song.Copy) || string.IsNullOrWhiteSpace(song.Output)) return false;
        try
        {
            var folder = Path.GetDirectoryName(Paths.Full(song.Copy));
            if (folder is null || !Guid.TryParseExact(Path.GetFileName(folder), "N", out _) ||
                !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(folder), Paths.Full(c.Paths.Workspace)) ||
                !StringComparer.OrdinalIgnoreCase.Equals(Paths.Full(song.Copy), Path.Combine(folder, "source.flac")) ||
                !StringComparer.OrdinalIgnoreCase.Equals(Paths.Full(song.Output), Path.Combine(folder, "output.m4a")))
                return false;
            Paths.Safe(song.Copy);
            Paths.Safe(song.Output);
            return true;
        }
        catch (Exception ex) when (IsTrackFailure(ex) || ex is ArgumentException) { return false; }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static Task CheckDownloadAsync(Config c, Track track, CancellationToken ct) =>
        Navidrome.DownloadAsync(c, track, ct, (input, token) => TransferAsync(input, null, track.OriginalSize, token));

    private static async Task<string> TransferAsync(Stream input, FileStream? output, long? downloadSize, CancellationToken ct)
    {
        long length = downloadSize ?? input.Length;
        var buffer = new byte[output == null ? 4 : 1024 * 1024];
        int count = await input.ReadAtLeastAsync(buffer, 4, throwOnEndOfStream: false, cancellationToken: ct);
        if (downloadSize.HasValue && !buffer.AsSpan(0, count).StartsWith("fLaC"u8))
            throw new InvalidDataException("Expected an original FLAC file. Check the source and download permissions.");
        if (output == null) return "";
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (count != 0)
        {
            if (count > length - output.Position)
                throw new IOException("Original exceeds the expected file size.");
            sha.AppendData(buffer.AsSpan(0, count));
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            count = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
        }
        output.Flush(true);
        if (output.Length != length) throw new IOException("Original copy length differs from the expected file size.");
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static async Task<string> CopyAsync(Config c, Song song, CancellationToken ct)
    {
        string source = song.Source, destination = song.Copy;
        Paths.Safe(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        bool created = false;
        try
        {
            string hash;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                if (c.Source.DownloadFromNavidrome)
                    hash = await Navidrome.DownloadAsync(c, song.Track, ct, (input, token) =>
                        TransferAsync(input, output, song.Track.OriginalSize, token)).ConfigureAwait(false);
                else
                {
                    Imports.Check(source, c.Source.Root);
                    await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                        64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var length = input.Length;
                    var modified = File.GetLastWriteTimeUtc(source);
                    hash = await TransferAsync(input, output, null, ct).ConfigureAwait(false);
                    if (input.Length != length || File.GetLastWriteTimeUtc(source) != modified)
                        throw new IOException("Source changed during copy.");
                }
            }
            if (Imports.Hash(temporary) != hash)
                throw new IOException("Local source-copy SHA-256 verification failed.");
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            created = false;
            return hash;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    private sealed record Conversion(string Hash, string Reason, bool SourceInvalid = false);

    private static async Task<Conversion> ConvertAsync(Config c, string copy, string output, CancellationToken ct)
    {
        var temporary = output + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await Audio.ConvertAsync(c, copy, temporary, ct).ConfigureAwait(false);
            using (var file = File.Open(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) file.Flush(true);
            var hash = Imports.Hash(temporary);
            ct.ThrowIfCancellationRequested();
            Paths.Safe(output);
            File.Move(temporary, output);
            return new(hash, "");
        }
        catch (Exception ex) when (IsTrackFailure(ex))
        {
            return new("", ex.Message, ex is InvalidSourceAudioException);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool IsTrackFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or TimeoutException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException;

    private static void AssertSpace(Config c, List<Song> songs)
    {
        double workspace = 0, destination = 0;
        foreach (var song in songs)
        {
            long length = song.Track.OriginalSize;
            if (!c.Source.DownloadFromNavidrome)
            {
                Imports.Check(song.Source, c.Source.Root);
                length = new FileInfo(song.Source).Length;
            }
            // Bound target audio by uncompressed stereo PCM plus container, artwork and tags.
            var duration = double.IsFinite(song.Track.Duration) ? Math.Max(0, song.Track.Duration) : 0;
            var estimate = (Math.Ceiling(duration) + 1) * 44100 * 2 * 2 * 1.05 + length + 1024 * 1024;
            workspace += length + estimate;
            destination += estimate;
        }
        var reserve = c.Processing.ReserveGiB * 1024 * 1024 * 1024;
        var workDrive = new DriveInfo(Path.GetPathRoot(c.Paths.Workspace)!);
        var mediaDrive = new DriveInfo(Path.GetPathRoot(c.AppleMusic.MediaFolder)!);
        bool sameDrive = StringComparer.OrdinalIgnoreCase.Equals(workDrive.Name, mediaDrive.Name);
        if (workDrive.AvailableFreeSpace < workspace + reserve + (sameDrive ? destination : 0))
            throw new IOException("Insufficient workspace free space for the batch estimate and reserve.");
        if (!sameDrive && mediaDrive.AvailableFreeSpace < destination + reserve)
            throw new IOException("Insufficient Apple Music volume free space for the batch estimate and reserve.");
    }
}
