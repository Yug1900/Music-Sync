using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MusicSync;

public sealed class Media
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Codec { get; set; } = "";
    public int Bits { get; set; }
    public int Rate { get; set; }
    public int Channels { get; set; }
    public double Duration { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Artwork { get; set; }
    public int ArtworkIndex { get; set; } = -1;
    public string ArtworkCodec { get; set; } = "";
}

public sealed class InvalidSourceAudioException(string message, Exception inner) : IOException(message, inner) { }

public static class Audio
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".m4a", ".mp3", ".aac", ".wav", ".aiff", ".aif", ".flac", ".mp4" };

    private static readonly HashSet<string> ToolTags = new(StringComparer.OrdinalIgnoreCase)
        { "encoder", "major_brand", "minor_version", "compatible_brands", "vendor", "vendor_id" };

    public static async Task<Media> ProbeAsync(Config c, string path, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        Paths.Safe(path);
        using var result = JsonDocument.Parse(await RunAsync(c.Tools.FFprobe,
            ["-v", "error", "-show_format", "-show_streams", "-of", "json", path], "Probe failed", ct).ConfigureAwait(false));
        var format = result.RootElement.GetProperty("format");
        var streams = result.RootElement.GetProperty("streams");
        var audio = streams.EnumerateArray().Where(s => Field(s, "codec_type") == "audio").ToArray();
        if (audio.Length != 1) throw new InvalidDataException("Exactly one audio stream is required.");

        var track = audio[0];
        var bits = Number(track, "bits_per_raw_sample");
        var durationText = Field(track, "duration");
        if (durationText.Length == 0) durationText = Field(format, "duration");
        if (!double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ||
            !double.IsFinite(duration) || duration < 0)
        {
            if (durationText.Length != 0) throw new InvalidDataException("Invalid duration reported by ffprobe.");
            duration = 0;
        }

        var art = streams.EnumerateArray().FirstOrDefault(s =>
            Field(s, "codec_type") == "video" && s.TryGetProperty("disposition", out var disposition) &&
            Number(disposition, "attached_pic") == 1);
        var media = new Media
        {
            Path = path,
            Size = new FileInfo(path).Length,
            Codec = Field(track, "codec_name"),
            Bits = bits > 0 ? bits : Number(track, "bits_per_sample"),
            Rate = Number(track, "sample_rate"),
            Channels = Number(track, "channels"),
            Duration = duration,
            Artwork = art.ValueKind != JsonValueKind.Undefined,
            ArtworkIndex = art.ValueKind == JsonValueKind.Undefined ? -1 : Number(art, "index"),
            ArtworkCodec = art.ValueKind == JsonValueKind.Undefined ? "" : Field(art, "codec_name")
        };

        foreach (var metadata in new[] { format, track })
        {
            if (!metadata.TryGetProperty("tags", out var tags)) continue;
            foreach (var tag in tags.EnumerateObject()) media.Tags[tag.Name.ToLowerInvariant()] = tag.Value.ToString();
        }
        return media;
    }

    public static async Task<List<Media>> ScanAsync(Config c, IProgress<SyncProgress>? progress,
        CancellationToken ct, List<string>? warnings = null)
    {
        var workers = c.Processing.ScanWorkers;
        if (workers is < 1 or > 8) throw new InvalidDataException("Processing.ScanWorkers must be an integer from 1 to 8.");

        var failures = new ConcurrentBag<string>();
        var paths = await Task.Run(() => CollectPaths(c, failures, ct), ct).ConfigureAwait(false);
        var index = new ConcurrentBag<Media>();
        var scanned = 0;
        var progressLock = new object();
        progress?.Report(new("Scanning library", 0, paths.Count, "songs scanned"));
        await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct },
            async (path, token) =>
            {
                try { index.Add(await ProbeAsync(c, path, token).ConfigureAwait(false)); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"Cannot inspect managed file: {path}");
                }
                lock (progressLock)
                {
                    progress?.Report(new("Scanning library", ++scanned, paths.Count, "songs scanned", Path.GetFileName(path)));
                }
            }).ConfigureAwait(false);

        if (!failures.IsEmpty)
        {
            if (warnings is null)
                throw new InvalidDataException($"Managed media scan is incomplete ({failures.Count} issues). {failures.Order(StringComparer.OrdinalIgnoreCase).First()}");
            warnings.AddRange(failures.Order(StringComparer.OrdinalIgnoreCase));
        }
        return index.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> CollectPaths(Config c, ConcurrentBag<string> failures, CancellationToken ct)
    {
        var paths = new List<string>();
        var directories = new Queue<string>();
        directories.Enqueue(c.AppleMusic.MediaFolder);
        while (directories.TryDequeue(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Paths.Safe(directory);
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsImportPath(c, entry.FullName)) continue;
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        failures.Add($"Skipped reparse point: {entry.FullName}");
                    else if (entry.Attributes.HasFlag(FileAttributes.Directory))
                        directories.Enqueue(entry.FullName);
                    else if (Extensions.Contains(entry.Extension))
                        paths.Add(entry.FullName);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"Cannot inspect managed directory: {directory}");
            }
        }
        return paths;
    }

    public static async Task<List<Media>> VerifyAsync(Config c, List<Media> baseline,
        MediaChangeTracker tracker, CancellationToken ct)
    {
        const string incomplete = "Import change tracking is incomplete. Start again to establish a fresh baseline. Artifacts retained.";
        if (tracker.Overflowed) throw new InvalidDataException(incomplete);
        await Task.Delay(200, ct).ConfigureAwait(false);
        var items = baseline.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
        var changed = new Queue<string>(tracker.Paths.Where(path => Paths.Within(path, c.AppleMusic.MediaFolder)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (changed.TryDequeue(out var path))
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(path) || IsImportPath(c, path)) continue;
            items.Remove(path);
            try
            {
                Paths.Safe(path);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    foreach (var child in items.Keys.Where(key => Paths.Within(key, path)).ToArray()) items.Remove(child);
                    continue;
                }
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    foreach (var child in Directory.EnumerateFileSystemEntries(path)) changed.Enqueue(child);
                }
                else if (Extensions.Contains(Path.GetExtension(path)))
                {
                    // A partially written file can already have readable tags and duration.
                    using var completed = File.OpenRead(path);
                    items[path] = await ProbeAsync(c, path, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidDataException($"Import verification scan is incomplete. Cannot inspect changed managed file: {path}", ex);
            }
        }
        if (tracker.Overflowed) throw new InvalidDataException(incomplete);
        return items.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void ValidateSource(Media source)
    {
        if (source.Codec != "flac" || source.Bits is not (16 or 24))
            throw new NotSupportedException("Unsupported or unclassifiable bit depth. Only 16/24-bit FLAC is accepted.");
        if (source.Channels is not (1 or 2))
            throw new NotSupportedException("Unsupported channel count for the target iPod.");
    }

    public static async Task ConvertAsync(Config c, string input, string output, CancellationToken ct)
    {
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        Paths.Safe(output);
        var source = await ProbeAsync(c, input, ct).ConfigureAwait(false);
        ValidateSource(source);
        try { await DecodeAsync(c, input, source.Duration, ct).ConfigureAwait(false); }
        catch (InvalidDataException ex)
        {
            throw new InvalidSourceAudioException(ex.Message, ex);
        }

        var dither = source.Bits == 24 ? "triangular" : "none";
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-n", "-i", input,
            "-map", "0:a:0", "-map_metadata", "0", "-c:a", "alac",
            "-af", $"aresample=44100:osf=s16:dither_method={dither}", "-sample_fmt", "s16p", "-ar", "44100"
        };
        if (source.Artwork)
            args.AddRange(["-map", $"0:{source.ArtworkIndex}", "-c:v", "mjpeg", "-q:v", "2", "-disposition:v:0", "attached_pic"]);
        else
            args.Add("-vn");
        args.AddRange(["-f", "ipod", output]);
        await RunAsync(c.Tools.FFmpeg, args, "Transcode failed", ct).ConfigureAwait(false);

        var converted = await ProbeAsync(c, output, ct).ConfigureAwait(false);
        var tags = source.Tags.Where(tag => !ToolTags.Contains(tag.Key)).OrderBy(tag => tag.Key, StringComparer.Ordinal).ToArray();
        var missing = tags.Where(tag => converted.Tags.GetValueOrDefault(tag.Key) != tag.Value)
            .ToDictionary(tag => tag.Key, tag => tag.Value);
        if (missing.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            Mp4MetadataV2.Append(output, missing);
            converted = await ProbeAsync(c, output, ct).ConfigureAwait(false);
        }

        if (converted.Codec != "alac" || converted.Bits != 16 || converted.Rate != 44100 || converted.Channels != source.Channels)
            throw new InvalidDataException("Transcoded output does not match the required ALAC audio profile.");
        if (Math.Abs(converted.Duration - source.Duration) > 0.1)
            throw new InvalidDataException("Transcoded duration differs from source.");
        foreach (var tag in tags)
        {
            if (converted.Tags.GetValueOrDefault(tag.Key) == tag.Value) continue;
            // Some ffprobe versions omit the iTunes freeform artists field.
            if (tag.Key == "artists" && Mp4MetadataV2.ReadFreeform(output, tag.Key) == tag.Value) continue;
            throw new InvalidDataException($"Metadata could not be preserved in M4A: {tag.Key}");
        }
        if (source.Artwork && (!converted.Artwork || converted.ArtworkCodec != "mjpeg"))
            throw new InvalidDataException("Embedded JPEG artwork was not preserved.");
        await DecodeAsync(c, output, converted.Duration, ct).ConfigureAwait(false);
    }

    private static async Task DecodeAsync(Config c, string path, double expectedDuration, CancellationToken ct)
    {
        var report = await RunAsync(c.Tools.FFmpeg,
            ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-nostats", "-progress", "pipe:1",
                "-i", path, "-map", "0:a:0", "-f", "null", "-"], "Audio decode validation failed", ct).ConfigureAwait(false);
        if (expectedDuration <= 0) return;

        const string timeKey = "out_time_us=";
        double? duration = null;
        foreach (var line in report.Split('\n'))
        {
            if (line.StartsWith(timeKey, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(timeKey.Length).TrimEnd(), NumberStyles.None, CultureInfo.InvariantCulture, out var micros))
                duration = micros / 1_000_000d;
        }
        if (duration is null) throw new InvalidDataException("Audio decode validation did not report a duration.");
        if (Math.Abs(duration.Value - expectedDuration) > 0.1)
            throw new InvalidDataException(FormattableString.Invariant(
                $"Decoded duration ({duration:F3} s) differs from the declared duration ({expectedDuration:F3} s)."));
    }

    internal static async Task<string> RunAsync(string executable, IEnumerable<string> arguments, string failure, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(failure);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            throw;
        }

        var error = await stderr.ConfigureAwait(false);
        var result = await stdout.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidDataException($"{failure}: {error.Trim()}");
        return result;
    }

    private static bool IsImportPath(Config c, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(c.AppleMusic.ImportFolder),
            StringComparison.OrdinalIgnoreCase) || Paths.Within(path, c.AppleMusic.ImportFolder);

    private static string Field(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ToString() : "";

    private static int Number(JsonElement element, string name) =>
        int.TryParse(Field(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
