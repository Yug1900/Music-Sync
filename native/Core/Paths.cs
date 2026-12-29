using System.IO.Enumeration;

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

    static string Relative(Config c, string apiPath, bool virtualPath)
    {
        string path = apiPath.Replace('\\', '/');
        string prefix = c.Source.ApiPathPrefix.Replace('\\', '/');
        if (prefix.Length != 0)
        {
            prefix = prefix.TrimEnd('/') + "/";
            if (path.StartsWith(prefix, StringComparison.Ordinal)) path = path[prefix.Length..];
            else if (!virtualPath)
                throw new InvalidDataException($"Navidrome returned “{path}”. The configured prefix is “{prefix}”. Check Settings → Folders.");
        }
        if (string.IsNullOrWhiteSpace(path) || (!virtualPath && path.Contains(':')) || Path.IsPathRooted(path) || path.Split('/').Any(part => part is "" or "." or ".."))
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

    public sealed class SourceResolver(Config c)
    {
        // Build the shared fallback index only if the artist search misses.
        ILookup<long, FileInfo>? originals;

        static IEnumerable<FileInfo> Files(string folder, CancellationToken ct, bool skipInaccessible = false)
        {
            Safe(folder);
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = skipInaccessible };
            var files = new FileSystemEnumerable<FileInfo>(folder, (ref FileSystemEntry entry) => (FileInfo)entry.ToFileSystemInfo(), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && entry.FileName.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)
            };
            // Samba can report a network error when opening the Linux recovery directory.
            if (skipInaccessible)
                files.ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    !entry.FileName.SequenceEqual("lost+found") || !entry.Directory.SequenceEqual(folder);
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                yield return file;
            }
        }

        public async Task<string> ResolveAsync(Track track, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            long size = track.OriginalSize;
            bool virtualPath = size > 0 && c.Source.ApiPathPrefix.Replace('\\', '/').StartsWith('/') &&
                               !track.Path.Replace('\\', '/').StartsWith('/');
            string relative = Relative(c, track.Path, virtualPath);
            var parts = relative.Split('/');
            if (!virtualPath)
            {
                string direct = Mapped(c, relative);
                if (File.Exists(direct)) return direct;
                if (size <= 0 || parts.Length < 3)
                    throw new FileNotFoundException($"No source found at {direct}. Check the source folder and API path prefix.");
            }
            if (parts.Length < 3) throw new InvalidDataException("Expected a Navidrome artist, album and FLAC name.");

            // Only the artist component is a folder hint. Album and title may contain colons.
            string folder = Full(c.Source.Root);
            if (!virtualPath || (parts[0].IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                                 !parts[0].EndsWith('.') && !parts[0].EndsWith(' ')))
            {
                string artist = Mapped(c, parts[0]);
                if (!virtualPath || Directory.Exists(artist))
                {
                    var match = await FindAsync(track, artist, Files(artist, ct).Where(file => file.Length == size), ct);
                    if (match != null) return match;
                }
                if (!virtualPath) folder = artist;
            }

            if (virtualPath)
            {
                originals ??= Files(folder, ct, skipInaccessible: true).ToLookup(file => file.Length);
                var match = await FindAsync(track, folder, originals[size], ct);
                if (match != null) return match;
            }
            throw new FileNotFoundException($"Navidrome returned “{track.Path}”. No FLAC under {folder} matched its size, tags and duration.");
        }

        async Task<string?> FindAsync(Track track, string folder, IEnumerable<FileInfo> candidates, CancellationToken ct)
        {
            long size = track.OriginalSize;
            var matching = new Matching(c);
            string? found = null;
            foreach (var file in candidates)
            {
                ct.ThrowIfCancellationRequested();
                Safe(file.FullName);
                var media = await Audio.ProbeAsync(c, file.FullName, ct);
                if (media.Codec != "flac" || media.Size != size || matching.Find(track, [media], sourceFlac: true).Kind != "Unique") continue;
                if (found != null) throw new InvalidDataException($"Multiple matching originals under {folder}. No file selected.");
                found = file.FullName;
            }
            return found;
        }
    }
}
