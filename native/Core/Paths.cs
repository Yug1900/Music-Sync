namespace MusicSync;

public static class Paths
{
    public static string Full(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new InvalidDataException("Windows device paths are unavailable here.");
        foreach (var part in full[(Path.GetPathRoot(full)?.Length ?? 0)..].Split(Path.DirectorySeparatorChar))
            if (part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':'))
                throw new InvalidDataException("Paths cannot contain ambiguous Windows names or alternate data streams.");
        return full;
    }

    public static bool Within(string path, string root)
    {
        string parent = Full(root);
        string child = Full(path);
        return !child.Equals(parent, StringComparison.OrdinalIgnoreCase) &&
               child.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    public static void Safe(string path)
    {
        for (string? current = Full(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Reparse points are unavailable in configured paths.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static string Relative(Config c, string apiPath, bool allowVirtual)
    {
        string path = apiPath.Replace('\\', '/');
        string prefix = c.Source.ApiPathPrefix.Replace('\\', '/');
        if (prefix.Length != 0)
        {
            prefix = prefix.TrimEnd('/') + "/";
            if (path.StartsWith(prefix, StringComparison.Ordinal)) path = path[prefix.Length..];
            else if (!allowVirtual || path.StartsWith('/') || !prefix.StartsWith('/'))
                throw new InvalidDataException($"Navidrome returned “{path}”. The configured prefix is “{prefix}”. Check Settings → Folders.");
        }
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException("The API path must map to a relative path below Source.Root.");
        if (!Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The source path must identify a FLAC file.");
        return path;
    }

    static string Mapped(Config c, string relative)
    {
        string mapped = Full(Path.Combine(c.Source.Root, relative));
        if (!Within(mapped, c.Source.Root))
            throw new InvalidDataException("The source path escapes the library root.");
        Safe(mapped);
        return mapped;
    }

    public static string Source(Config c, string apiPath) => Mapped(c, Relative(c, apiPath, false));

    public static async Task<string> ResolveAsync(Config c, Track track, CancellationToken ct)
    {
        long size = 0;
        bool sized = track.Extra?.TryGetValue("size", out var bytes) == true &&
                     long.TryParse(bytes.ToString(), out size) && size > 0;
        string relative = Relative(c, track.Path, sized);
        string direct = Mapped(c, relative);
        string prefix = c.Source.ApiPathPrefix.Replace('\\', '/');
        bool virtualPath = prefix.StartsWith('/') && !track.Path.Replace('\\', '/').StartsWith('/');
        if (!virtualPath && File.Exists(direct)) return direct;

        // Navidrome can synthesize Artist/Album/Disc-Track names from tags.
        // Only search that artist's subtree, and never pick by filename alone.
        var parts = relative.Split('/');
        if (!sized || parts.Length < 3)
            throw new FileNotFoundException($"No source found at {direct}. Check the source folder and API path prefix.");
        var artist = Mapped(c, parts[0]);
        if (!Directory.Exists(artist)) throw new DirectoryNotFoundException($"Cannot find the artist folder {artist}. Check Settings → Folders.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var matching = new Matching(c);
        string? found = null;
        foreach (var file in new DirectoryInfo(artist).EnumerateFiles("*.flac", options))
        {
            ct.ThrowIfCancellationRequested();
            if (file.Length != size) continue;
            var media = await Audio.ProbeAsync(c, file.FullName, ct);
            if (media.Codec != "flac" || media.Size != size || matching.Find(track, [media]).Kind != "Unique") continue;
            if (found != null) throw new InvalidDataException($"Multiple matching originals under {artist}. No file selected.");
            found = file.FullName;
        }
        return found ?? throw new FileNotFoundException($"Navidrome returned “{track.Path}”. No FLAC under {artist} matched its size, tags and duration.");
    }
}
