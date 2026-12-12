namespace MusicSync;

public static class DuplicateChecks
{
    public static void Run()
    {
        var config = new Config();
        Media File(string path, double duration) => new() { Path = path, Duration = duration, Tags = new(StringComparer.OrdinalIgnoreCase) { ["artist"] = "Artist", ["album"] = "Album", ["title"] = "Song" } };
        var a = File(@"C:\a.m4a", 100); var b = File(@"C:\b.m4a", 102); var c = File(@"C:\c.m4a", 104);
        var result = Duplicates.GroupFiles(config, [a, b, c]);
        if (result.Groups.Count != 1 || result.Groups[0].Files.Count != 3 || result.Groups[0].MatchingPairs.Count != 2) throw new Exception("Duplicate duration chain failed.");
        c.Tags["title"] = "";
        result = Duplicates.GroupFiles(config, [a, b, c]);
        if (result.Groups.Count != 1 || result.Skipped.Count != 1) throw new Exception("Missing metadata must be skipped.");
        b.Tags["album"] = "Different";
        if (Duplicates.GroupFiles(config, [a, b]).Groups.Count != 0) throw new Exception("Different albums must remain separate.");
    }
}
