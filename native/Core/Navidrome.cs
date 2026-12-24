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
        if (c.IndividualSongs.Count > 0)
        {
            var songs = new Snapshot { Name = "Individual Songs" };
            foreach (var saved in c.IndividualSongs)
            {
                try
                {
                    var reply = await RequestAsync(c, c.Navidrome.Validate(), Client, "getSong", ct, saved.Id);
                    if (!reply.TryGetProperty("song", out var song) || song.Deserialize<Track>(Json) is not { } track ||
                        track.Id != saved.Id)
                        throw new InvalidDataException("Navidrome did not confirm the selected song ID.");
                    songs.Entries.Add(track);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or JsonException or FormatException)
                {
                    songs.UnavailableSongs.Add(saved.Id);
                    songs.Issue = $"{songs.UnavailableSongs.Count} selected song(s) unavailable. Check Sources or History.";
                    report.SourceIssue($"Individual Songs · {saved.Artist} — {saved.Title}: {ex.Message}");
                }
            }
            songs.Unavailable = songs.Entries.Count == 0;
            sources.Add(songs);
        }
        return sources;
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

    public static async Task<List<Track>> SearchAsync(Config c, string query, int offset, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new InvalidDataException("Enter a song, artist or album.");
        var reply = await RequestAsync(c, c.Navidrome.Validate(), Client, "search3", ct, query.Trim(), offset);
        if (!reply.TryGetProperty("searchResult3", out var result) || result.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome did not return search results.");
        return Tracks(result, "song");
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
        CancellationToken ct, string? id = null, int offset = 0) =>
        SendAsync(c, baseUri, client, endpoint, id, ct, async (stream, token) =>
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("subsonic-response", out var data) ||
                ReadString(data, "status") != "ok")
                throw new InvalidDataException($"Navidrome {endpoint} rejected the request.");
            return data.Clone();
        }, offset);

    internal static Task<string> DownloadAsync(Config c, Track track, CancellationToken ct,
        Func<Stream, CancellationToken, Task<string>> read) =>
        SendAsync(c, c.Navidrome.Validate(), Client, "download", track.Id, ct, read);

    private static async Task<T> SendAsync<T>(Config c, Uri baseUri, HttpClient client, string endpoint,
        string? id, CancellationToken ct, Func<Stream, CancellationToken, Task<T>> read, int offset = 0)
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
            fields["artistCount"] = fields["albumCount"] = "0";
            fields["songCount"] = PageSize.ToString();
            fields["songOffset"] = offset.ToString();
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
