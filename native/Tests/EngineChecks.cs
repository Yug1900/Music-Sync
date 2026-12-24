using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MusicSync;

public static class EngineChecks
{
    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "music-sync-engine-" + Guid.NewGuid().ToString("N"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string source = Path.Combine(root, "Source", "Fixture Artist", "Fixture Artist - Fixture Album", "02 New Track.flac");
        int downloads = 0;
        var serve = ServeAsync(listener, source, () => Interlocked.Increment(ref downloads), ct);
        try
        {
            var c = new Config { PlaylistName = "iPod fixture" };
            c.Navidrome.Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            c.Navidrome.Username = "fixture-user";
            c.Navidrome.Password = "fixture-secret";
            c.Navidrome.AllowHttp = true;
            c.Navidrome.TimeoutSeconds = 5;
            c.Source.Root = Path.Combine(root, "Source");
            c.AppleMusic.MediaFolder = Path.Combine(root, "Managed");
            c.AppleMusic.ImportFolder = Path.Combine(c.AppleMusic.MediaFolder, "Import");
            c.AppleMusic.CopySettingConfirmed = true;
            using var current = Process.GetCurrentProcess();
            c.AppleMusic.ProcessName = current.ProcessName;
            c.Processing.ReserveGiB = 0;
            c.Paths.StateFile = Path.Combine(root, "State", "journal.json");
            c.Paths.Workspace = Path.Combine(root, "Workspace");
            c.Paths.Reports = Path.Combine(root, "Reports");
            Directory.CreateDirectory(c.Source.Root);
            Directory.CreateDirectory(c.AppleMusic.ImportFolder);
            c.Validate();
            using var launched = await Imports.StartAsync(c, ct);
            Check(launched == null, "An already running application must not be closed by sync");
            var existing = Path.Combine(c.AppleMusic.MediaFolder, "existing.m4a");
            c.Source.ApiPathPrefix = "/music/";
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await Audio.RunAsync(c.Tools.FFmpeg,
                ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=330:duration=1",
                 "-c:a", "aac", "-metadata", "title=Existing Track", "-metadata", "artist=Fixture Artist",
                 "-metadata", "album=Fixture Album", "-metadata", "track=1", existing], "Cannot synthesize managed fixture", ct);
            await Audio.RunAsync(c.Tools.FFmpeg,
                ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
                 "-c:a", "flac", "-sample_fmt", "s16", "-metadata", "title=New Track", "-metadata",
                 "artist=Fixture Artist", "-metadata", "album=Fixture Album", "-metadata", "track=2", source],
                "Cannot synthesize FLAC fixture", ct);

            var engine = new Engine(c);
            var preview = await engine.RunAsync(Mode.Preview, ct: ct, verbose: true);
            Check(preview.Diagnostics.Any(x => x.Contains("New Track.flac")), "Detailed diagnostics include the original path", preview);
            Check(preview.Fatal == "" && preview.Result.Status == "Preview ready" && preview.Result.Success == 1 &&
                preview.Counts.Selected == 1, "Preview identifies one existing and one importable track", preview);
            Check(!File.Exists(c.Paths.StateFile) && !Directory.Exists(c.Paths.Workspace) &&
                !Directory.EnumerateFileSystemEntries(c.AppleMusic.ImportFolder).Any(), "Preview leaves journal and audio untouched");

            var reconcile = await engine.RunAsync(Mode.Reconcile, ct: ct);
            var saved = Journal.Load(c);
            Check(reconcile.Fatal == "" && reconcile.Result.Success == 1 && reconcile.Result.Pending == 1 &&
                saved.Tracks["existing"].Destination == existing && saved.Tracks["new"].Eligible &&
                !saved.CopyBehaviorValidated, "Reconcile saves existing confirmation and leaves first import unproven", reconcile);

            var candidate = saved.Tracks["new"];
            candidate.Set("Failed", "Old prefix mismatch");
            candidate.Source = "";
            saved.Save(c);
            var duplicate = Path.Combine(Path.GetDirectoryName(source)!, "02 New Track - duplicate.flac");
            File.Copy(source, duplicate);
            var ambiguous = await engine.RunAsync(Mode.Preview, ct: ct);
            Check(ambiguous.Result.Failed == 1 && ambiguous.Counts.Selected == 0, "Duplicate originals must block selection", ambiguous);
            File.Delete(duplicate);
            await engine.RunAsync(Mode.Reconcile, ct: ct);
            candidate = Journal.Load(c).Tracks["new"];
            Check(candidate.Stage == "Eligible" && candidate.Source == source, "Recheck clears the stale mapping failure");
            var unattended = await engine.RunAsync(Mode.Sync, ct: ct);
            Check(unattended.Fatal == "" && unattended.Counts.Selected == 1 && unattended.Counts.Submitted == 0 &&
                unattended.Counts.Warnings.Any(warning => warning.Contains("approve the first import", StringComparison.Ordinal)) &&
                !Directory.Exists(c.Paths.Workspace) && !Directory.EnumerateFileSystemEntries(c.AppleMusic.ImportFolder).Any(),
                "Unattended run waits for first-import approval", unattended);

            var managed = Path.Combine(c.AppleMusic.MediaFolder, "consumed.m4a");
            bool asked = false;
            int checks = 0;
            c.PlaylistName = "";
            c.Playlists = [new("playlist", "Favorites"), new("workout", "Workout")];
            c.IndividualSongs = await Navidrome.SearchAsync(c, "New + Track", 0, ct);
            var sync = await engine.RunAsync(Mode.Sync, (summary, selected) =>
            {
                asked = true;
                return summary.Status == "Preview ready" && summary.Success == 1 && selected == 1;
            }, () =>
            {
                checks++;
                if (checks == 1)
                {
                    File.WriteAllText(managed, "incomplete");
                    return false;
                }
                if (checks != 3) return false;
                var pending = Directory.EnumerateFiles(c.AppleMusic.ImportFolder, "*.m4a", SearchOption.AllDirectories).Single();
                Check(Path.GetRelativePath(c.AppleMusic.ImportFolder, pending) == Path.ChangeExtension(Path.GetRelativePath(c.Source.Root, source), ".m4a"),
                    "Use the verified disk path for the import name");
                File.Move(pending, managed, overwrite: true);
                return false;
            }, ct);
            saved = Journal.Load(c);
            var song = saved.Tracks["new"];
            Check(asked && checks >= 3 && sync.Fatal == "" && sync.Result.Status == "Success" &&
                sync.Result.Success == 2 && sync.Counts.Submitted == 1 && sync.Counts.ImportsConfirmed == 1 &&
                saved.CopyBehaviorValidated && song.Stage == "Confirmed" && song.Destination == managed &&
                !File.Exists(song.Copy) && !File.Exists(song.Output) && File.Exists(source),
                "Automatic verification retries incomplete files and finishes without Verify now", sync);

            Check(saved.Snapshots.Count == 3 && sync.Result.Total == 2, "First import combines all sources");
            c.PlaylistName = "iPod fixture";
            c.Playlists = [];
            c.IndividualSongs = [];
            var second = await engine.RunAsync(Mode.Sync, ct: ct);
            Check(second.Fatal == "" && second.Result.Success == 2 && second.Counts.Selected == 0 &&
                second.Counts.Submitted == 0 && File.Exists(managed) &&
                !Directory.EnumerateFiles(c.AppleMusic.ImportFolder, "*.m4a", SearchOption.AllDirectories).Any(),
                "Second sync leaves the verified library unchanged and does not resubmit", second);
            Check(Journal.Load(c).ApplePlaylists.Count == 0, "Playlist sync defaults to off");
            c.AppleMusic.SyncPlaylist = true;
            int updates = 0;
            var enabled = new Engine(c)
            {
                UpdatePlaylist = (plan, _) =>
                {
                    updates++;
                    Check(plan.Tracks.Select(m => m.Path).SequenceEqual([existing, managed]), "Ordered verified library paths");
                    if (updates == 1) throw new IOException("Playlist busy");
                    plan.Remember("fixture-id");
                    return Task.CompletedTask;
                }
            };
            await enabled.RunAsync(Mode.Preview, ct: ct);
            await enabled.RunAsync(Mode.Reconcile, ct: ct);
            Check(updates == 0, "Preview and reconciliation never change playlists");
            var busy = await enabled.RunAsync(Mode.Sync, ct: ct);
            Check(busy.Result.Status == "Needs attention" && busy.Counts.Warnings.Any(w => w.Contains("Playlist busy")) && busy.Result.Success == 2, "Preserve audio confirmations on playlist failure", busy);
            var retryPlaylist = await enabled.RunAsync(Mode.Sync, ct: ct);
            var unchanged = await enabled.RunAsync(Mode.Sync, ct: ct);
            Check(retryPlaylist.Result.Status == "Success" && unchanged.Result.Status == "Success" && updates == 3 &&
                Journal.Load(c).ApplePlaylists["playlist"].AppleId == "fixture-id", "Retry and check Apple Music even when the source is unchanged", retryPlaylist);
            c.AppleMusic.SyncPlaylist = false;
            c.Navidrome.Password = "a";
            string duplicateReport = await Duplicates.RunAsync(c, null, ct);
            using var parsed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(duplicateReport, ".json")));
            Check(parsed.RootElement.GetProperty("FilesScanned").GetInt32() == 2, "Duplicate reports remain valid JSON with a short credential");

            c.Navidrome.Password = "fixture-secret";
            File.Delete(managed);
            c.Source.DownloadFromNavidrome = true;
            c.Source.Root = "";
            c.Source.ApiPathPrefix = "/wrong/";
            var remote = await engine.RunAsync(Mode.Preview, ct: ct);
            Check(remote.Fatal == "" && remote.Counts.Selected == 1 && downloads == 0,
                "Download preview needs no share and transfers no audio", remote);
            await Preparation.CheckDownloadAsync(c, song.Track, ct);
            Check(downloads == 1, "Setup checks download access");
            foreach (string failure in new[] { "server error", "short download" })
            {
                var failed = await engine.RunAsync(Mode.Sync, verifyNow: () => true, ct: ct);
                var retry = Journal.Load(c).Tracks["new"];
                Check(failed.Fatal == "" && failed.Result.Failed == 1 && failed.Counts.Submitted == 0 &&
                    retry.CopyHash == "" && !File.Exists(retry.Copy) &&
                    !Directory.EnumerateFiles(c.Paths.Workspace, "*.partial", SearchOption.AllDirectories).Any(),
                    $"A {failure} must leave no reusable or partial copy", failed);
            }
            var early = await engine.RunAsync(Mode.Sync, verifyNow: () => true, ct: ct);
            var pending = Journal.Load(c).Tracks["new"];
            Check(early.Result.Status == "Needs attention" && early.Counts.Submitted == 1 && early.Counts.ImportsConfirmed == 0 &&
                File.Exists(pending.Import) && File.Exists(pending.Output), "Verify now preserves unconfirmed imports", early);
            Check(downloads == 4 && Imports.Intact(pending.Copy, Imports.Hash(source)) &&
                Paths.Within(pending.Import, c.AppleMusic.ImportFolder), "Download retry stages the verified original without SMB");
            await engine.RunAsync(Mode.Sync, ct: ct);
            Check(downloads == 4, "Pending downloads are not resubmitted");
            c.Source.DownloadFromNavidrome = false;
            c.Source.Root = Path.Combine(root, "Source");
            var manual = Review.PrepareManual(c, "new");
            Check(Imports.Intact(manual, pending.OutputHash) && Paths.Within(manual, c.Paths.Workspace),
                "A pending download can be recovered after switching back to a folder");
            File.Copy(pending.Output, managed);
            await engine.RunAsync(Mode.Reconcile, ct: ct);
            await CheckSources(c, existing, managed, ct);
            c.Playlists = [];
            c.IndividualSongs = [];
            c.PlaylistName = "iPod fixture";
            await engine.RunAsync(Mode.Reconcile, ct: ct);
            PlaylistChecks.Run(c, [new() { Path = existing }, new() { Path = managed }]);
        }
        finally
        {
            await deadline.CancelAsync();
            try { await serve; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        }
    }

    static async Task CheckSources(Config c, string existing, string managed, CancellationToken ct)
    {
        var found = await Navidrome.SearchAsync(c, "New + Track", 0, ct);
        Check(found.Single().Id == "new", "Search returns the selected song ID");
        var state = Journal.Load(c);
        var former = state.Snapshots.Single();
        state.SchemaVersion = 1;
        state.LastSnapshot = former;
        state.Snapshots = [];
        state.Save(c);
        string before = File.ReadAllText(c.Paths.StateFile);
        await new Engine(c).RunAsync(Mode.Preview, ct: ct);
        Check(File.ReadAllText(c.Paths.StateFile) == before, "Preview cannot migrate saved state");
        var migrated = Journal.Load(c);
        Check(migrated.SchemaVersion == 2 && c.Selections(migrated).Single().Id == "playlist" &&
            migrated.ApplePlaylists["playlist"].AppleId == "fixture-id" && migrated.CopyBehaviorValidated,
            "Preserve the previous playlist, link and approval");

        c.PlaylistName = "";
        c.Playlists = [new("playlist", "Favorites", true), new("workout", "Workout", true, "Training")];
        c.IndividualSongs = found;
        var updates = new List<string>();
        var engine = new Engine(c)
        {
            UpdatePlaylist = (plan, _) =>
            {
                updates.Add(plan.Name);
                string[] expected = plan.Name == "Favorites" ? [existing, managed] : [managed, existing, managed];
                Check(plan.Tracks.Select(f => f.Path).SequenceEqual(expected), "Preserve independent order and repeats");
                plan.Remember(plan.Link.AppleId == "" ? "second-id" : plan.Link.AppleId);
                return Task.CompletedTask;
            }
        };
        var both = await engine.RunAsync(Mode.Sync, ct: ct);
        Check(File.ReadAllText(c.Paths.StateFile + ".v1.bak") == before, "Keep a pre-upgrade journal backup");
        Check(both.Result.Total == 2 && both.Counts.Submitted == 0 && updates.SequenceEqual(["Favorites", "Training"]) &&
            Journal.Load(c).Membership()["new"] == "Favorites, Workout, Individual Songs", "One record across three sources", both);
        c.Playlists[1] = c.Playlists[1] with { AppleName = "" };
        updates.Clear();
        await engine.RunAsync(Mode.Sync, ct: ct);
        Check(updates.SequenceEqual(["Favorites", "Workout"]) && Journal.Load(c).ApplePlaylists["workout"].AppleId == "second-id",
            "Clearing an override retains its link");
        c.Playlists[1] = c.Playlists[1] with { AppleName = "FAVORITES" };
        updates.Clear();
        var conflict = await engine.RunAsync(Mode.Sync, ct: ct);
        Check(updates.Count == 0 && conflict.Result.Status == "Needs attention", "Conflicting names leave playlists untouched", conflict);

        c.Playlists = [new("broken", "Offline", true), new("playlist", "Favorites", true)];
        var prior = Journal.Load(c);
        prior.Snapshots.Add(new() { Name = "Offline", PlaylistId = "broken", Entries = [prior.Tracks["new"].Track] });
        prior.Save(c);
        var partial = await engine.RunAsync(Mode.Sync, ct: ct);
        Check(partial.Result.Status == "Needs attention" && partial.Fatal == "" && updates.SequenceEqual(["Favorites"]) &&
            Journal.Load(c).Snapshots.Any(s => s.Unavailable && s.PlaylistId == "broken" && s.Entries.Count == 1),
            "Partial fetch preserves old membership and syncs healthy sources", partial);

        c.Playlists = [];
        updates.Clear();
        var single = await engine.RunAsync(Mode.Sync, ct: ct);
        Check(single.Result.Success == 1 && single.Counts.Submitted == 0 && updates.Count == 0, "Individual songs alone are library only", single);
        c.IndividualSongs.Add(new() { Id = "missing", Title = "No longer available" });
        var unavailable = await engine.RunAsync(Mode.Sync, ct: ct);
        Check(unavailable.Result.Status == "Needs attention" && unavailable.Result.Success == 1 &&
            Journal.Load(c).Snapshots.Single().UnavailableSongs.SequenceEqual(["missing"]),
            "One stale song ID cannot block the others or match another recording");
        c.IndividualSongs.Clear();
        string other = Path.Combine(c.AppleMusic.MediaFolder, "outside.m4a");
        File.Copy(existing, other);
        var empty = await engine.RunAsync(Mode.Sync, ct: ct);
        var library = Library.Load(c);
        Check(empty.Result.Total == 0 && library.Files.Single(f => f.Path == other).TrackIds.Count == 0 &&
            File.Exists(existing) && File.Exists(managed), "Removing all sources preserves local files and tracks outside additions", empty);
        var firstSeen = library.Files.Single(f => f.Path == other).FirstSeen;
        string moved = other + ".m4a";
        File.Move(other, moved);
        await engine.RunAsync(Mode.Reconcile, ct: ct);
        Check(Library.Load(c).Files.Single(f => f.Path == moved).FirstSeen == firstSeen, "A unique move retains history");
        File.Delete(moved);
        string invalid = Path.Combine(c.AppleMusic.MediaFolder, "bad.m4a");
        File.WriteAllText(invalid, "broken");
        var incomplete = await engine.RunAsync(Mode.Reconcile, ct: ct);
        Check(incomplete.Fatal.Length > 0 && Library.Load(c).Files.All(f => f.MissingSince == null),
            "Failed scans cannot mark songs missing");
        File.Delete(invalid);
        await engine.RunAsync(Mode.Sync, ct: ct);
        Check(Library.Load(c).Files.Single(f => f.Path == moved).MissingSince != null && !File.Exists(moved),
            "Remember missing outside songs without restoring them");
    }

    private static async Task ServeAsync(TcpListener listener, string source, Func<int> nextDownload, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var request = await reader.ReadLineAsync(ct);
            int bodyLength = 0;
            while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
            {
                const string lengthHeader = "Content-Length:";
                if (line.StartsWith(lengthHeader, StringComparison.OrdinalIgnoreCase))
                    bodyLength = int.Parse(line.AsSpan(lengthHeader.Length));
            }
            var body = new char[bodyLength];
            Check(await reader.ReadBlockAsync(body, ct) == body.Length, "Loopback POST body is complete");
            if (request == "POST /rest/download.view HTTP/1.1")
            {
                var fields = new string(body).Split('&');
                Check(fields.Contains("id=new") && fields.Contains("u=fixture-user") &&
                    fields.Any(f => f.StartsWith("t=")) && fields.Any(f => f.StartsWith("s=")) &&
                    !new string(body).Contains("fixture-secret"), "Download uses the selected song ID and salted token");
                byte[] audio = await File.ReadAllBytesAsync(source, ct);
                audio = nextDownload() switch
                {
                    2 => """{"subsonic-response":{"status":"failed"}}"""u8.ToArray(),
                    3 => audio[..^1],
                    _ => audio
                };
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\nContent-Length: {audio.Length}\r\nConnection: close\r\n\r\n"), ct);
                await stream.WriteAsync(audio, ct);
                continue;
            }
            string payload = request switch
            {
                "POST /rest/ping.view HTTP/1.1" => """
                    "serverVersion":"fixture","version":"1.16.1"
                    """,
                "POST /rest/getPlaylists.view HTTP/1.1" => """
                    "playlists":{"playlist":[{"id":"playlist","name":"iPod fixture"}]}
                    """,
                "POST /rest/search3.view HTTP/1.1" when new string(body).Contains("query=New+%2B+Track") => """
                    "searchResult3":{"song":[{"id":"new","title":"New Track","artist":"Fixture Artist","album":"Fixture Album"}]}
                    """,
                "POST /rest/getSong.view HTTP/1.1" when new string(body).Contains("id=missing") => """
                    "song":{"id":"other"}
                    """,
                "POST /rest/getSong.view HTTP/1.1" when new string(body).Contains("id=new") => """
                    "song":{"id":"new","title":"New Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":2,"size":SIZE,"path":"Fixture Artist/Fixture Album/01-02 New Track.flac"}
                    """,
                "POST /rest/getPlaylist.view HTTP/1.1" when new string(body).Contains("id=broken") => """
                    "playlist":{"id":"broken","songCount":1,"entry":[]}
                    """,
                "POST /rest/getPlaylist.view HTTP/1.1" when new string(body).Contains("id=workout") => """
                    "playlist":{"id":"workout","name":"Workout","songCount":3,"entry":[
                    {"id":"new","title":"New Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":2},
                    {"id":"existing","title":"Existing Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":1},
                    {"id":"new","title":"New Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":2}]}
                    """,
                "POST /rest/getPlaylist.view HTTP/1.1" when new string(body).Contains("id=playlist", StringComparison.Ordinal) => """
                    "playlist":{"id":"playlist","songCount":2,"entry":[
                    {"id":"existing","title":"Existing Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":1,"path":"01 Existing Track.flac"},
                    {"id":"new","title":"New Track","artist":"Fixture Artist","album":"Fixture Album","duration":1,"track":2,"size":SIZE,"path":"Fixture Artist/Fixture Album/01-02 New Track.flac"}
                    ]}
                    """,
                _ => throw new InvalidOperationException($"Unexpected Navidrome fixture request {request}.")
            };
            payload = payload.Replace("SIZE", new FileInfo(source).Length.ToString());
            byte[] data = Encoding.UTF8.GetBytes("{\"subsonic-response\":{\"status\":\"ok\"," + payload + "}}");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"), ct);
            await stream.WriteAsync(data, ct);
        }
    }

    private static void Check(bool condition, string message, RunReport? report = null)
    {
        if (!condition) throw new InvalidOperationException(report is null ? message : $"{message}. {report.Describe()}");
    }
}
