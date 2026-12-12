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

    public static string Source(Config c, string apiPath)
    {
        string relative = apiPath.Replace('\\', '/');
        string prefix = c.Source.ApiPathPrefix.Replace('\\', '/');
        if (prefix.Length != 0)
        {
            prefix = prefix.TrimEnd('/') + "/";
            if (!relative.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("The API path does not match the configured source prefix.");
            relative = relative[prefix.Length..];
        }
        if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith('/') || relative.Contains(':'))
            throw new InvalidDataException("The API path must map to a relative path below Source.Root.");

        string mapped = Full(Path.Combine(c.Source.Root, relative));
        if (!Within(mapped, c.Source.Root))
            throw new InvalidDataException("The source path escapes the library root.");
        Safe(mapped);
        if (!Path.GetExtension(mapped).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The source path must identify a FLAC file.");
        return mapped;
    }
}
