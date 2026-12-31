using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicSync;

public static class Navidrome
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, RespectNullableAnnotations = true };

    public static async Task<List<Snapshot>> ReadSourcesAsync(Config c, Journal journal, RunReport report, CancellationToken ct)
    {
        var sources = new List<Snapshot>();
        foreach (var source in c.Selections(journal))
        {
            try
            {
                var snapshot = await FetchAsync(c, source, Client, ct);
                if (c.Playlists.Count == 0) snapshot.LegacyName = c.PlaylistName;
                if (source.AutoAdd) snapshot.AppleName = (source with { Name = snapshot.Name }).Target;
                sources.Add(snapshot);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException)
            {
                var last = journal.Snapshots.FirstOrDefault(p => p.PlaylistId == source.Id && source.Id != "")
                    ?? new Snapshot { PlaylistId = source.Id, Name = source.Name };
                last.Unavailable = true;
                last.Issue = RunReport.Redact(c, ex.Message);
                sources.Add(last);
                report.SourceIssue($"{source.Name} — {ex.Message}");
            }
        }
        async Task AddSong(Snapshot snapshot, string id, string label)
        {
            try
            {
                var reply = await RequestAsync(c, c.Navidrome.Validate(), Client, "getSong", ct, id);
                if (!reply.TryGetProperty("song", out var song) || song.Deserialize<Track>(Json) is not { } track || track.Id != id)
                    throw new InvalidDataException("Navidrome did not confirm the selected song ID.");
                snapshot.Entries.Add(track);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or JsonException or FormatException)
            {
                snapshot.UnavailableSongs.Add(id);
                snapshot.Issue = $"{snapshot.UnavailableSongs.Count} selected song(s) unavailable. Check Sources or History.";
                report.SourceIssue($"{snapshot.Name} · {label}: {ex.Message}");
            }
        }
        if (c.IndividualSongs.Count > 0)
        {
            var songs = new Snapshot { Name = "Individual Songs" };
            foreach (var saved in c.IndividualSongs)
                await AddSong(songs, saved.Id, $"{saved.Artist} — {saved.Title}");
            songs.Unavailable = songs.Entries.Count == 0;
            sources.Add(songs);
        }

        var albums = new Dictionary<string, JsonElement>();
        foreach (var source in c.Collections)
        {
            var last = journal.Snapshots.FirstOrDefault(s => s.CollectionKey == source.Key);
            try
            {
                var snapshot = await CollectionAsync(c, source, albums, ct);
                if (last != null)
                {
                    var removed = last.SelectedIds.Except(snapshot.SelectedIds).ToList();
                    int added = snapshot.SelectedIds.Except(last.SelectedIds).Count();
                    if (added != 0 || removed.Count != 0)
                        report.Diagnostics.Add(RunReport.Redact(c, $"{snapshot.Name} — {added} added · {removed.Count} " +
                            (source.CountRemovals ? "removed from selection" : "kept from earlier syncs")));
                    if (!source.CountRemovals)
                        foreach (var id in removed)
                            await AddSong(snapshot, id, journal.Tracks.GetValueOrDefault(id)?.Label ?? id);
                }
                sources.Add(snapshot);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException)
            {
                last ??= new Snapshot { CollectionKey = source.Key, Name = $"{source.Kind} · {source.Name}" };
                last.Unavailable = true;
                last.Issue = RunReport.Redact(c, ex.Message);
                sources.Add(last);
                report.SourceIssue($"{last.Name} — {ex.Message}");
            }
        }
        return sources;
    }

    static string CollectionName(JsonElement item)
    {
        var name = ReadString(item, "name");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Navidrome returned a selection without a name.");
        return ReadString(item, "artist") is { Length: > 0 } artist ? $"{name} — {artist}" : name;
    }

    static async Task<JsonElement> CollectionItemAsync(Config c, SourceKind kind, string id, CancellationToken ct)
    {
        var reply = await RequestAsync(c, c.Navidrome.Validate(), Client, $"get{kind}", ct, id);
        string key = kind == SourceKind.Album ? "album" : "artist";
        string children = kind == SourceKind.Album ? "song" : "album";
        if (!reply.TryGetProperty(key, out var item) || ReadString(item, "id") != id ||
            !item.TryGetProperty(children + "Count", out var count) || !int.TryParse(count.ToString(), out int expected) ||
            expected < 0 || (item.TryGetProperty(children, out var rows)
                ? rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != expected : expected != 0))
            throw new InvalidDataException($"Navidrome did not confirm the {key} ID and full {children} count. Try syncing again.");
        return item;
    }

    static bool Credits(string id, JsonElement? primary, JsonElement? artists) =>
        primary?.ToString() == id || artists is { ValueKind: JsonValueKind.Array } list &&
            list.EnumerateArray().Any(a => ReadString(a, "id") == id);

    static bool Credits(Track song, string id) =>
        Credits(id, song.Extra?.GetValueOrDefault("artistId"), song.Extra?.GetValueOrDefault("artists"));

    static async Task<Snapshot> CollectionAsync(Config c, CollectionSource source, Dictionary<string, JsonElement> albums,
        CancellationToken ct)
    {
        async Task<JsonElement> Album(string id)
        {
            if (!albums.TryGetValue(id, out var album))
                albums[id] = album = await CollectionItemAsync(c, SourceKind.Album, id, ct);
            return album;
        }

        var result = new Snapshot { CollectionKey = source.Key };
        void AddAlbum(JsonElement album, bool whole)
        {
            var tracks = Tracks(album, "song");
            if (tracks.DistinctBy(t => t.Id).Count() != tracks.Count ||
                tracks.Any(t => t.Extra?.TryGetValue("albumId", out var id) == true && id.ToString() != ReadString(album, "id")))
                throw new InvalidDataException("Navidrome returned inconsistent album tracks.");
            result.Entries.AddRange(tracks.Where(t => whole || Credits(t, source.Id)));
        }

        if (source.Kind == SourceKind.Album)
        {
            var album = await Album(source.Id);
            result.Name = $"Album · {CollectionName(album)}";
            AddAlbum(album, true);
            return result;
        }

        var artist = await CollectionItemAsync(c, SourceKind.Artist, source.Id, ct);
        string name = CollectionName(artist);
        result.Name = $"Artist · {name}";
        var albumIds = new HashSet<string>();
        if (artist.TryGetProperty("album", out var rows))
        {
            foreach (var row in rows.EnumerateArray())
            {
                var id = ReadString(row, "id");
                if (string.IsNullOrWhiteSpace(id) || !albumIds.Add(id))
                    throw new InvalidDataException("Navidrome returned an invalid or repeated album ID.");
                var album = await Album(id);
                // Some servers also list compilations where the artist appears on just one track.
                bool hasPrimary = album.TryGetProperty("artistId", out var primary) || row.TryGetProperty("artistId", out primary);
                bool hasArtists = album.TryGetProperty("artists", out var artists) || row.TryGetProperty("artists", out artists);
                AddAlbum(album, (!hasPrimary && !hasArtists) || Credits(source.Id, primary, artists));
            }
        }
        // Servers can omit guest appearances from getArtist. A name match alone is never a credit.
        var seen = new HashSet<string>();
        while (true)
        {
            var page = await SearchAsync(c, name, seen.Count, ct);
            if (page.Any(t => !seen.Add(t.Id))) throw new InvalidDataException("Navidrome repeated artist search results. Retry the sync.");
            result.Entries.AddRange(page.Where(t => Credits(t, source.Id)));
            if (page.Count < PageSize) break;
        }
        result.Entries = result.Entries.DistinctBy(t => t.Id).ToList();
        return result;
    }

    internal static async Task<Snapshot> FetchAsync(Config c, PlaylistSource source, HttpClient client, CancellationToken ct)
    {
        var baseUri = c.Navidrome.Validate();
        string id = source.Id;
        if (id.Length == 0)
        {
            var matches = (await PlaylistsAsync(c, ct, client)).Where(p => p.Name == source.Name).ToList();
            if (matches.Count != 1)
                throw new InvalidDataException("Cannot identify the previous playlist. Choose it in Sources.");
            id = matches[0].Id;
        }

        var result = await RequestAsync(c, baseUri, client, "getPlaylist", ct, id);
        if (!result.TryGetProperty("playlist", out var playlist) || playlist.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome did not return the selected playlist.");
        var entries = Tracks(playlist, "entry");
        if (ReadString(playlist, "id") != id || !playlist.TryGetProperty("songCount", out var count) ||
            !int.TryParse(count.ToString(), out int expected) || expected != entries.Count)
            throw new InvalidDataException("Navidrome did not confirm the playlist ID and full song count. Try syncing again.");

        return new Snapshot
        {
            PlaylistId = id,
            Name = ReadString(playlist, "name") ?? source.Name,
            Entries = entries,
            ServerVersion = ReadString(result, "serverVersion") ?? "not reported",
            ApiVersion = ReadString(result, "version") ?? ""
        };
    }

    static List<Track> Tracks(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out var rows)) return [];
        try
        {
            var tracks = rows.Deserialize<List<Track>>(Json) ?? [];
            if (tracks.Any(t => t == null || string.IsNullOrWhiteSpace(t.Id)))
                throw new InvalidDataException("Navidrome returned a song without an ID.");
            return tracks;
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InvalidDataException("Navidrome returned invalid tracks.");
        }
    }

    public const int PageSize = 50;

    static async Task<JsonElement> SearchResultAsync(Config c, SourceKind kind, string query, int offset, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new InvalidDataException("Enter a song, artist or album.");
        var reply = await RequestAsync(c, c.Navidrome.Validate(), Client, "search3", ct, query.Trim(), offset, kind);
        if (!reply.TryGetProperty("searchResult3", out var result) || result.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome did not return search results.");
        return result;
    }

    public static async Task<List<Track>> SearchAsync(Config c, string query, int offset, CancellationToken ct) =>
        Tracks(await SearchResultAsync(c, SourceKind.Song, query, offset, ct), "song");

    public static async Task<List<CollectionSource>> SearchCollectionsAsync(Config c, SourceKind kind, string query, int offset, CancellationToken ct)
    {
        if (kind is not (SourceKind.Album or SourceKind.Artist)) throw new ArgumentOutOfRangeException(nameof(kind));
        var result = await SearchResultAsync(c, kind, query, offset, ct);
        if (!result.TryGetProperty(kind == SourceKind.Album ? "album" : "artist", out var rows)) return [];
        if (rows.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid Navidrome search results.");
        return rows.EnumerateArray().Select(item =>
        {
            var id = ReadString(item, "id");
            if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("Navidrome returned a selection without an ID.");
            return new CollectionSource(kind, id, CollectionName(item));
        }).ToList();
    }

    public static async Task<List<PlaylistSource>> PlaylistsAsync(Config c, CancellationToken ct, HttpClient? client = null)
    {
        var uri = c.Navidrome.Validate();
        client ??= Client;
        await RequestAsync(c, uri, client, "ping", ct);
        var result = await RequestAsync(c, uri, client, "getPlaylists", ct);
        if (!result.TryGetProperty("playlists", out var playlists) || playlists.ValueKind == JsonValueKind.Null)
            return [];
        if (playlists.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome returned an invalid playlist list.");
        if (!playlists.TryGetProperty("playlist", out var rows) || rows.ValueKind == JsonValueKind.Null)
            return [];
        if (rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Navidrome returned an invalid playlist list.");
        return rows.EnumerateArray().Select(p => new PlaylistSource(ReadString(p, "id") ?? "", ReadString(p, "name") ?? ""))
            .Where(p => !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Name)).ToList();
    }

    private static Task<JsonElement> RequestAsync(Config c, Uri baseUri, HttpClient client, string endpoint,
        CancellationToken ct, string? id = null, int offset = 0, SourceKind kind = SourceKind.Song) =>
        SendAsync(c, baseUri, client, endpoint, id, ct, async (stream, token) =>
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("subsonic-response", out var data) ||
                ReadString(data, "status") != "ok")
                throw new InvalidDataException($"Navidrome {endpoint} rejected the request.");
            return data.Clone();
        }, offset, kind);

    internal static Task<string> DownloadAsync(Config c, Track track, CancellationToken ct,
        Func<Stream, CancellationToken, Task<string>> read) =>
        SendAsync(c, c.Navidrome.Validate(), Client, "download", track.Id, ct, read);

    private static async Task<T> SendAsync<T>(Config c, Uri baseUri, HttpClient client, string endpoint,
        string? id, CancellationToken ct, Func<Stream, CancellationToken, Task<T>> read, int offset = 0,
        SourceKind kind = SourceKind.Song)
    {
        string salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        string token = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(c.Navidrome.Password + salt)));
        var fields = new Dictionary<string, string>
        {
            ["u"] = c.Navidrome.Username,
            ["t"] = token,
            ["s"] = salt,
            ["v"] = "1.16.1",
            ["c"] = "Music-Sync",
            ["f"] = "json"
        };
        if (endpoint == "search3")
        {
            fields["query"] = id!;
            string key = kind.ToString().ToLowerInvariant();
            fields["artistCount"] = fields["albumCount"] = fields["songCount"] = "0";
            fields[key + "Count"] = PageSize.ToString();
            fields[key + "Offset"] = offset.ToString();
        }
        else if (id is not null)
            fields["id"] = id;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(c.Navidrome.TimeoutSeconds, 4_294_967)));
        var url = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + $"/rest/{endpoint}.view");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"Navidrome {endpoint} returned HTTP {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return await read(stream, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Navidrome {endpoint} timed out.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new IOException($"Navidrome {endpoint} request failed. Check the server URL, connection, and credentials.");
        }
    }

    private static string? ReadString(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;
}
