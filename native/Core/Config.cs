using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MusicSync;

public sealed record PlaylistSource(string Id, string Name, bool AutoAdd = false, string AppleName = "")
{
    [JsonIgnore] public string Target => string.IsNullOrWhiteSpace(AppleName) ? Name : AppleName.Trim();
}

[JsonConverter(typeof(JsonStringEnumConverter<SourceKind>))]
public enum SourceKind { Playlist, Song, Album, Artist }

public sealed record CollectionSource(SourceKind Kind, string Id, string Name, bool CountRemovals = true)
{
    [JsonIgnore] public string Key => $"{Kind}:{Id}";
}

public sealed class Config
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
        WriteIndented = true
    };

    private string? loadedPath;
    private byte[]? fingerprint;
    private bool legacySelection;

    public NavidromeSettings Navidrome { get; set; } = new();
    public string PlaylistName { get; set; } = "";
    public List<PlaylistSource> Playlists { get; set; } = [];
    public List<Track> IndividualSongs { get; set; } = [];
    public List<CollectionSource> Collections { get; set; } = [];

    [JsonIgnore] public bool HasSources => Playlists.Count != 0 || IndividualSongs.Count != 0 ||
        Collections.Count != 0 || !string.IsNullOrWhiteSpace(PlaylistName);
    [JsonIgnore] public string SourceSummary
    {
        get
        {
            if (!HasSources) return "Choose music in Sources";
            if (Playlists.Count == 0 && IndividualSongs.Count == 0 && Collections.Count == 0) return PlaylistName;
            (int Count, string Name)[] counts = [(Playlists.Count, "playlist"), (IndividualSongs.Count, "song"),
                (Collections.Count(s => s.Kind == SourceKind.Album), "album"),
                (Collections.Count(s => s.Kind == SourceKind.Artist), "artist")];
            return string.Join(" · ", counts.Where(x => x.Count > 0).Select(x => $"{x.Count} {x.Name}{(x.Count == 1 ? "" : "s")}"));
        }
    }

    public List<PlaylistSource> Selections(Journal journal)
    {
        if (Playlists.Count != 0 || string.IsNullOrWhiteSpace(PlaylistName)) return Playlists;
        var prior = journal.Snapshots.FirstOrDefault(p => p.PlaylistId != "" && (p.Name == PlaylistName || p.LegacyName == PlaylistName));
        return [new(prior?.PlaylistId ?? "", PlaylistName, AppleMusic.SyncPlaylist)];
    }

    public Config SaveSources(string path, List<PlaylistSource> playlists, List<Track> songs, List<CollectionSource>? collections = null)
    {
        var next = (Config)MemberwiseClone();
        next.PlaylistName = "";
        next.AppleMusic = AppleMusic with { SyncPlaylist = false };
        next.Playlists = playlists;
        next.IndividualSongs = songs;
        next.Collections = collections ?? Collections;
        next.Save(path);
        return next;
    }

    public SourceSettings Source { get; set; } = new();
    public AppleMusicSettings AppleMusic { get; set; } = new();
    public ToolSettings Tools { get; set; } = new();
    public MatchingSettings Matching { get; set; } = new();
    public PathSettings Paths { get; set; } = new();
    public ProcessingSettings Processing { get; set; } = new();

    [JsonPropertyName("_help")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Help { get; set; }

    public sealed class NavidromeSettings
    {
        public string Url { get; set; } = "";
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string AuthMode { get; set; } = "TokenPassword";
        public bool AllowHttp { get; set; }
        public int TimeoutSeconds { get; set; } = 30;

        public Uri Validate()
        {
            Require(Url, "Navidrome.Url");
            Require(Username, "Navidrome.Username");
            if (string.IsNullOrWhiteSpace(Password))
                throw new InvalidDataException("Set Navidrome.Password.");
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidDataException("Enter a Navidrome HTTP(S) base URL without embedded credentials, query, or fragment.");
            if (uri.Scheme == "http" && !AllowHttp)
                throw new InvalidDataException("Use HTTPS or allow HTTP under Server → Connection options.");
            if (!AuthMode.Equals("TokenPassword", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Use TokenPassword authentication for Navidrome.");
            if (TimeoutSeconds <= 0)
                throw new InvalidDataException("Navidrome.TimeoutSeconds must be positive.");
            return uri;
        }
    }

    public sealed class SourceSettings
    {
        public bool DownloadFromNavidrome { get; set; }
        public string Root { get; set; } = "";
        public string ApiPathPrefix { get; set; } = "";
    }

    public sealed record AppleMusicSettings
    {
        public string ImportFolder { get; set; } = "";
        public string MediaFolder { get; set; } = "";
        public bool CopySettingConfirmed { get; set; }
        public bool SyncPlaylist { get; set; }
        public string LaunchTarget { get; set; } = "";
        public string ProcessName { get; set; } = "AppleMusic";
        public int WaitSeconds { get; set; } = 240;

        public static (string Media, string Import) FindFolders(string selected, string music)
        {
            if (string.IsNullOrWhiteSpace(selected) && string.IsNullOrWhiteSpace(music))
                throw new DirectoryNotFoundException("Choose your Apple Music media folder first.");
            string media = string.IsNullOrWhiteSpace(selected)
                ? Path.Combine(music, "Apple Music", "Media")
                : Environment.ExpandEnvironmentVariables(selected);
            if (!Path.IsPathFullyQualified(media) || !Directory.Exists(media))
                throw new DirectoryNotFoundException("Choose the media folder shown in Apple Music → Settings → Files.");
            string import = Path.Combine(media, "Automatically Add to Apple Music");
            MusicSync.Paths.Safe(import);
            if (!Directory.Exists(import))
                throw new DirectoryNotFoundException("Couldn’t find Automatically Add to Apple Music inside this media folder. Browse to the import folder manually.");
            return (media, import);
        }
    }

    public sealed class ToolSettings
    {
        public string FFmpeg { get; set; } = "ffmpeg.exe";
        public string FFprobe { get; set; } = "ffprobe.exe";
    }

    public sealed class MatchingSettings
    {
        public double DurationToleranceSeconds { get; set; } = 2;
        public string UnicodeNormalization { get; set; } = "FormC";
        public bool IgnoreCase { get; set; } = true;
        public bool CollapseWhitespace { get; set; } = true;
    }

    public sealed class PathSettings
    {
        public string StateFile { get; set; } = @"%LOCALAPPDATA%\Music-Sync\state\state.json";
        public string Workspace { get; set; } = @"%LOCALAPPDATA%\Music-Sync\work";
        public string Reports { get; set; } = @"%LOCALAPPDATA%\Music-Sync\reports";
        public string Shortcut { get; set; } = "";
    }

    public sealed class ProcessingSettings
    {
        public int CopyWorkers { get; set; } = 1;
        public int TranscodeWorkers { get; set; } = 2;
        public int ScanWorkers { get; set; } = 4;
        public double ReserveGiB { get; set; } = 2;
        public int ReportRetentionDays { get; set; } = 30;
    }

    public static Config Load(string path)
    {
        path = ConfigPath(path);
        var bytes = ReadProtected(path);
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith("\uFEFF"u8))
                json = json[3..];
            var config = JsonSerializer.Deserialize<Config>(json, Json) ?? throw new JsonException();
            config.CheckSelections();
            config.legacySelection = !string.IsNullOrWhiteSpace(config.PlaylistName);
            config.loadedPath = path;
            config.fingerprint = SHA256.HashData(bytes);
            return config;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Cannot load configuration JSON. Check the structure and field types in the settings file.");
        }
    }

    public void Save(string path)
    {
        path = ConfigPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckSelections();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new InvalidOperationException("The Windows account SID is unavailable.");
        var acl = new FileSecurity();
        acl.SetOwner(sid);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));

        using var gate = new Mutex(false, "Local\\Music-Sync.Config." +
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant()))));
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("The configuration is being saved by another window.");
        }
        catch (AbandonedMutexException)
        {
            // The previous writer exited and Windows transferred ownership of the mutex.
        }

        try
        {
            using (var output = new FileInfo(temporary).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None,
                       4096, FileOptions.None, acl))
            {
                output.Write(bytes);
                output.Flush(true);
            }

            bool replacing = loadedPath is not null && path.Equals(loadedPath, StringComparison.OrdinalIgnoreCase);
            if (replacing)
            {
                CheckCurrent();
                string? backup = legacySelection && PlaylistName.Length == 0 ? path + ".v1.bak" : null;
                if (backup != null) MusicSync.Paths.Safe(backup);
                File.Replace(temporary, path, backup);
            }
            else
            {
                if (File.Exists(path))
                    throw new IOException("A configuration already exists at this location. Open it before saving.");
                File.Move(temporary, path);
            }
            legacySelection = !string.IsNullOrWhiteSpace(PlaylistName);
            loadedPath = path;
            fingerprint = SHA256.HashData(bytes);
        }
        finally
        {
            try { File.Delete(temporary); }
            finally { gate.ReleaseMutex(); }
        }
    }

    internal void CheckCurrent()
    {
        if (loadedPath == null || !File.Exists(loadedPath) || !SHA256.HashData(ReadProtected(loadedPath)).AsSpan().SequenceEqual(fingerprint))
            throw new IOException("The configuration changed outside this window. Reopen it before continuing.");
    }

    public Config Expanded()
    {
        var copy = JsonSerializer.Deserialize<Config>(JsonSerializer.SerializeToUtf8Bytes(this, Json), Json)!;
        copy.loadedPath = loadedPath;
        copy.fingerprint = fingerprint;
        if (!Source.DownloadFromNavidrome)
            copy.Source.Root = ExpandPath(Regex.IsMatch(Source.Root, "^[a-zA-Z]:$") ? Source.Root + Path.DirectorySeparatorChar : Source.Root);
        copy.AppleMusic.MediaFolder = ExpandPath(AppleMusic.MediaFolder);
        copy.AppleMusic.ImportFolder = ExpandPath(AppleMusic.ImportFolder);
        copy.Paths.StateFile = ExpandPath(Paths.StateFile);
        copy.Paths.Workspace = ExpandPath(Paths.Workspace);
        copy.Paths.Reports = ExpandPath(Paths.Reports);
        copy.Paths.Shortcut = string.IsNullOrWhiteSpace(Paths.Shortcut)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Music Sync.lnk")
            : ExpandPath(Paths.Shortcut);
        copy.Tools.FFmpeg = Environment.ExpandEnvironmentVariables(Tools.FFmpeg);
        copy.Tools.FFprobe = Environment.ExpandEnvironmentVariables(Tools.FFprobe);
        return copy;
    }

    private void CheckSelections()
    {
        if (Playlists.Any(p => p == null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name)) ||
            Playlists.DistinctBy(p => p.Id).Count() != Playlists.Count ||
            IndividualSongs.Any(t => t == null || string.IsNullOrWhiteSpace(t.Id)) ||
            IndividualSongs.DistinctBy(t => t.Id).Count() != IndividualSongs.Count ||
            Collections.Any(s => s == null || s.Kind is not (SourceKind.Album or SourceKind.Artist) ||
                string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Name)) ||
            Collections.DistinctBy(s => s.Key).Count() != Collections.Count)
            throw new InvalidDataException("Invalid or duplicate source. Check Sources.");
    }

    public void Validate(bool duplicatesOnly = false)
    {
        Matching.UnicodeNormalization = Matching.UnicodeNormalization.ToUpperInvariant() switch
        {
            "FORMC" => "FormC",
            "FORMD" => "FormD",
            "FORMKC" => "FormKC",
            "FORMKD" => "FormKD",
            _ => throw new InvalidDataException("Choose FormC, FormD, FormKC, or FormKD normalization.")
        };
        if (!double.IsFinite(Matching.DurationToleranceSeconds) || Matching.DurationToleranceSeconds is < 0 or > 10)
            throw new InvalidDataException("Duration tolerance must be between 0 and 10 seconds.");
        if (Processing.ScanWorkers is < 1 or > 8)
            throw new InvalidDataException("Use 1–8 scan workers.");

        RequireDirectory(AppleMusic.MediaFolder, "AppleMusic.MediaFolder");
        Require(AppleMusic.ImportFolder, "AppleMusic.ImportFolder");
        MusicSync.Paths.Safe(AppleMusic.ImportFolder);
        Require(Paths.Reports, "Paths.Reports");
        MusicSync.Paths.Safe(Paths.Reports);
        if (!MusicSync.Paths.Within(AppleMusic.ImportFolder, AppleMusic.MediaFolder))
            throw new InvalidDataException("The import folder must be a distinct subdirectory of the managed-media folder.");

        var trees = new List<string> { AppleMusic.MediaFolder, Paths.Workspace };
        if (!Source.DownloadFromNavidrome) trees.Add(Source.Root);
        if (!string.IsNullOrEmpty(Paths.StateFile))
            trees.Add(Path.GetDirectoryName(Paths.StateFile) ?? Paths.StateFile);

        if (duplicatesOnly)
        {
            if (trees.Any(tree => !string.IsNullOrWhiteSpace(tree) && Overlap(tree, Paths.Reports)))
                throw new InvalidDataException("Reports must be in a separate tree from media, source, workspace and state.");
            Tools.FFprobe = ResolveTool(Tools.FFprobe, "FFprobe");
            return;
        }

        Navidrome.Validate();
        CheckSelections();
        if (!Source.DownloadFromNavidrome) RequireDirectory(Source.Root, "Source.Root");
        RequireDirectory(AppleMusic.ImportFolder, "AppleMusic.ImportFolder");
        Require(Paths.StateFile, "Paths.StateFile");
        Require(Paths.Workspace, "Paths.Workspace");
        MusicSync.Paths.Safe(Paths.StateFile);
        MusicSync.Paths.Safe(Paths.Workspace);

        if (AppleMusic.WaitSeconds is < 180 or > 300)
            throw new InvalidDataException("Maximum import wait must be 180–300 seconds.");
        if (Processing.CopyWorkers != 1 || Processing.TranscodeWorkers is < 1 or > 8)
            throw new InvalidDataException("Use one copy worker and 1–8 transcode workers.");
        if (!double.IsFinite(Processing.ReserveGiB) || Processing.ReserveGiB < 0 || Processing.ReportRetentionDays < 1)
            throw new InvalidDataException("Use nonnegative reserve space and at least one day of report retention.");

        trees.Add(Paths.Reports);
        for (int i = 0; i < trees.Count; i++)
        for (int j = i + 1; j < trees.Count; j++)
            if (Overlap(trees[i], trees[j]))
                throw new InvalidDataException("Source, managed media, workspace, reports and state must be in separate non-overlapping trees.");
        Tools.FFmpeg = ResolveTool(Tools.FFmpeg, "FFmpeg");
        Tools.FFprobe = ResolveTool(Tools.FFprobe, "FFprobe");
    }

    private static string ExpandPath(string value) => string.IsNullOrWhiteSpace(value)
        ? value
        : MusicSync.Paths.Full(Environment.ExpandEnvironmentVariables(value));

    private static string ConfigPath(string path)
    {
        path = MusicSync.Paths.Full(path);
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a JSON settings file. For a legacy PowerShell config, enter its settings in Setup.");
        MusicSync.Paths.Safe(path);
        return path;
    }

    private static byte[] ReadProtected(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new InvalidOperationException("The Windows account SID is unavailable.");
        var acl = input.GetAccessControl();
        if (!sid.Equals(acl.GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("Configuration must be owned by the current Windows account.");
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && !sid.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException("Configuration permissions grant access to another account. Restrict the file permissions before opening it.");
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static bool Overlap(string first, string second) =>
        MusicSync.Paths.Full(first).Equals(MusicSync.Paths.Full(second), StringComparison.OrdinalIgnoreCase) ||
        MusicSync.Paths.Within(first, second) || MusicSync.Paths.Within(second, first);

    private static void Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || Regex.IsMatch(value, @"example\.(net|com)|<[^>]+>", RegexOptions.IgnoreCase))
            throw new InvalidDataException($"Set {name} in the configuration.");
    }

    private static void RequireDirectory(string path, string name)
    {
        Require(path, name);
        MusicSync.Paths.Safe(path);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"The configured {name} directory is unavailable.");
    }

    internal static string ResolveTool(string value, string name)
    {
        Require(value, "Tools." + name);
        string executable = value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : value + ".exe";
        if (Path.IsPathRooted(executable) || executable.IndexOfAny(['\\', '/']) >= 0)
        {
            executable = MusicSync.Paths.Full(executable);
            if (File.Exists(executable))
                return executable;
        }
        else
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", executable);
            if (executable.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(bundled))
                return bundled;

            string searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string directory in searchPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var folder = directory.Trim('"');
                if (!Path.IsPathFullyQualified(folder))
                    continue;
                string candidate = Path.Combine(folder, executable);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        throw new FileNotFoundException($"{name} is unavailable. Reinstall Music-Sync or select the executable in Settings → Advanced → Audio tools.");
    }
}
