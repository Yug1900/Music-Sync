using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using MusicSync;

public static class ConfigChecks
{
    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "music-sync-config-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "settings.json");
            var original = new Config { PlaylistName = "iPod" };
            original.Navidrome.Password = "%LOCALAPPDATA% 密碼 + $()";
            original.Source.Root = "%LOCALAPPDATA%\\Music-Sync\\test-fixture";
            original.Source.ApiPathPrefix = "/music";
            original.Save(path);
            var loaded = Config.Load(path);
            var expanded = loaded.Expanded();
            Check(loaded.Paths.StateFile.Contains("%LOCALAPPDATA%"), "path placeholders survive save");
            Check(expanded.Source.Root != loaded.Source.Root &&
                  expanded.Navidrome.Password == original.Navidrome.Password,
                "expansion affects paths only");
            Check(Paths.Source(expanded, "/music/Album/01.FLAC") ==
                  Path.Combine(expanded.Source.Root, "Album", "01.FLAC"), "source mapping");
            Check(!Paths.Within(expanded.Source.Root, expanded.Source.Root), "containment must be strict");
            Expect<InvalidDataException>(() => Paths.Source(expanded, "/music/../../escape.flac"));
            Expect<InvalidDataException>(() => Paths.Source(expanded, "/Music/Album/01.flac"));
            Expect<InvalidDataException>(() => Paths.Source(expanded, "/music/Album/01.flac:extra"));
            Expect<InvalidDataException>(() => Paths.Source(expanded, "/music/Album/01.mp3"));

            var customDir = Directory.CreateDirectory(Path.Combine(root, "custom"));
            foreach (string name in new[] { "ffmpeg", "ffprobe" })
            {
                var custom = Path.Combine(customDir.FullName, name + ".exe");
                Expect<FileNotFoundException>(() => Config.ResolveTool(custom, name));
                File.WriteAllText(custom, "");
                Check(Config.ResolveTool(custom, name) == custom, "explicit tool path wins");
                var bundle = Path.Combine(AppContext.BaseDirectory, "ffmpeg", name + ".exe");
                if (File.Exists(bundle))
                    Check(Config.ResolveTool(name, name) == bundle && Config.ResolveTool(name + ".exe", name) == bundle,
                        "prefer bundled " + name + " over PATH");
            }

            var media = Path.Combine(root, "Apple Music", "Media");
            var import = Path.Combine(media, "Automatically Add to Apple Music");
            Directory.CreateDirectory(media);
            Expect<DirectoryNotFoundException>(() => Config.AppleMusicSettings.FindFolders("", root));
            Check(!Directory.Exists(import), "folder discovery must not create an import destination");
            Directory.CreateDirectory(import);
            Check(Config.AppleMusicSettings.FindFolders("", root) == (media, import), "default Apple Music folders");
            Check(Config.AppleMusicSettings.FindFolders(media, "") == (media, import), "custom Apple Music folder");
            Expect<DirectoryNotFoundException>(() => Config.AppleMusicSettings.FindFolders(Path.Combine(root, "absent"), root));

            var stale = Config.Load(path);
            loaded.PlaylistName = "Changed externally";
            loaded.Save(path);
            Expect<IOException>(() => stale.Save(path));
            Expect<IOException>(() => new Config().Save(path));
            Check(Config.Load(path).PlaylistName == "Changed externally", "stale save preserves newer config");
            Check(Directory.GetFiles(root).Length == 1, "temporary files are removed");
            Expect<InvalidDataException>(() => Config.Load(Path.Combine(root, "config.ps1")));
            File.WriteAllText(path, "\uFEFF{\"PlaylistName\":\"Partial setup\"}");
            var partial = Config.Load(path);
            Check(partial.PlaylistName == "Partial setup" && partial.Processing.ScanWorkers == 4 &&
                  partial.Navidrome.Password.Length == 0 && !partial.Source.DownloadFromNavidrome &&
                  !partial.AppleMusic.SyncPlaylist, "partial legacy JSON retains defaults");
            partial.AppleMusic.SyncPlaylist = true;
            partial.Source.DownloadFromNavidrome = true;
            partial.Source.Root = @"M:\Music";
            partial.Source.ApiPathPrefix = "/music/";
            partial.Save(path);
            var download = Config.Load(path).Expanded();
            Check(download.AppleMusic.SyncPlaylist && download.Source.DownloadFromNavidrome && download.Source.Root == partial.Source.Root &&
                download.Source.ApiPathPrefix == partial.Source.ApiPathPrefix, "Download mode preserves SMB settings");
            partial = partial.SaveSources(path, [new("road", "Road/Trip", true, "Trip"), new("work", "Workout")],
                [new() { Id = "song", Title = "Test" }],
                [new(SourceKind.Artist, "abc", "Guest"), new(SourceKind.Album, "abc", "Record", false)]);
            var updated = Config.Load(path);
            Check(updated.Playlists.SequenceEqual(partial.Playlists) && updated.IndividualSongs.Single().Id == "song" &&
                File.ReadAllText(path + ".v1.bak").Contains("Partial setup"), "Source settings and pre-upgrade backup survive restart");
            Check(updated.Collections.SequenceEqual(partial.Collections) && updated.Collections[0].CountRemovals &&
                !updated.Collections[1].CountRemovals, "Track album and artist IDs independently with removal preferences");
            updated.Collections.Add(updated.Collections[0] with { CountRemovals = false });
            Expect<InvalidDataException>(() => updated.Save(path));
            updated.Collections = [new(SourceKind.Song, "bad", "Not a collection")];
            Expect<InvalidDataException>(() => updated.Save(path));
            updated.Collections.Clear();
            updated.IndividualSongs.Add(new() { Id = "song" });
            Expect<InvalidDataException>(() => updated.Save(path));
            File.WriteAllText(path, "{\"Navidrome\":{\"AllowHttp\":\"false\"}}");
            Expect<InvalidDataException>(() => Config.Load(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        var config = new Config { PlaylistName = "iPod" };
        config.Navidrome.Url = "https://test.invalid/subfolder";
        config.Navidrome.Username = "test + user";
        config.Navidrome.Password = "test password %!";
        using var handler = new FixtureServer(config.Navidrome.Username, config.Navidrome.Password);
        using var client = new HttpClient(handler);
        var snapshot = await Navidrome.FetchAsync(config, new("", config.PlaylistName), client, CancellationToken.None);
        Check(snapshot.Name == "iPod" && snapshot.ServerVersion == "fixture" && snapshot.ApiVersion == "1.16.1" &&
              snapshot.Entries.Count == 1 && snapshot.Entries[0].Id == "song" && snapshot.Entries[0].Number == "3",
            "snapshot preserves exact playlist match and track metadata");
        Check(handler.Salts.Count == 3, "each request has a fresh salt");
        handler.Incomplete = true;
        try
        {
            await Navidrome.FetchAsync(config, new("", config.PlaylistName), client, CancellationToken.None);
            throw new Exception("Unverified playlist snapshot accepted.");
        }
        catch (InvalidDataException ex) { Check(ex.Message.Contains("song count"), "reject incomplete snapshots"); }
        var track = snapshot.Entries.Single();
        Check(track.CanDownload && track.Path == "", "Download eligibility does not require a server path");
        track.Extra!.Remove("size");
        Check(!track.CanDownload, "A missing file size prevents unbounded downloads");

        handler.Redirect = true;
        try
        {
            await Navidrome.FetchAsync(config, new("", config.PlaylistName), client, CancellationToken.None);
            throw new Exception("Expected redirect rejection.");
        }
        catch (InvalidDataException ex)
        {
            Check(ex.Message.Contains("302"), "redirect rejected");
        }
        config.Navidrome.Url = "http://test.invalid";
        Expect<InvalidDataException>(() => config.Navidrome.Validate());
        config.Navidrome.AllowHttp = true;
        Check(config.Navidrome.Validate().Scheme == "http", "HTTP must be explicit");
    }

    private sealed class FixtureServer(string user, string password) : HttpMessageHandler
    {
        public HashSet<string> Salts { get; } = new();
        public bool Incomplete { get; set; }
        public bool Redirect { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.Method == HttpMethod.Post && request.RequestUri?.Query == "" &&
                  request.RequestUri.AbsolutePath.StartsWith("/subfolder/rest/"), "auth uses POST and retains base path");
            string body = await request.Content!.ReadAsStringAsync(ct);
            var fields = body.Split('&').Select(part => part.Split('=', 2))
                .ToDictionary(part => part[0], part => WebUtility.UrlDecode(part[1]));
            Check(fields["u"] == user && !fields.ContainsKey("p") && Salts.Add(fields["s"]) &&
                  fields["t"] == Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password + fields["s"]))),
                "salted token and encoded username");
            if (Redirect)
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://other.invalid") } };

            string payload = request.RequestUri!.Segments[^1] switch
            {
                "ping.view" => "\"serverVersion\":\"fixture\",\"version\":\"1.16.1\"",
                "getPlaylists.view" => "\"playlists\":{\"playlist\":[{\"id\":\"other\",\"name\":\"ipod\"},{\"id\":\"exact + id\",\"name\":\"iPod\"}]}",
                "getPlaylist.view" when fields["id"] == "exact + id" =>
                    "\"serverVersion\":\"fixture\",\"version\":\"1.16.1\",\"playlist\":{\"id\":\"exact + id\",\"songCount\":" + (Incomplete ? 2 : 1) + ",\"entry\":[{\"id\":\"song\",\"track\":3,\"suffix\":\"FLAC\",\"size\":1234}]}",
                _ => throw new Exception("Unexpected fixture endpoint.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"subsonic-response\":{\"status\":\"ok\"," + payload + "}}",
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Config fixture failed: " + message);
    }

    private static void Expect<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
