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

    public static Task<Snapshot> FetchAsync(Config c, CancellationToken ct) => FetchAsync(c, Client, ct);

    internal static async Task<Snapshot> FetchAsync(Config c, HttpClient client, CancellationToken ct)
    {
        var baseUri = c.Navidrome.Validate();
        var (ping, available) = await GetListsAsync(c, baseUri, client, ct);
        var matches = available.Where(p => ReadString(p, "name") == c.PlaylistName && c.PlaylistName.Length != 0).ToList();
        if (matches.Count != 1)
            throw new InvalidDataException($"Expected exactly one exact playlist-name match. Found {matches.Count}.");
        var id = ReadString(matches[0], "id");
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidDataException("The selected playlist has no ID.");

        var result = await RequestAsync(c, baseUri, client, "getPlaylist", ct, id);
        if (!result.TryGetProperty("playlist", out var playlist) || playlist.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome did not return the selected playlist.");
        var entries = new List<Track>();
        try
        {
            if (playlist.TryGetProperty("entry", out var data))
                entries = data.Deserialize<List<Track>>(Json) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InvalidDataException("Navidrome returned invalid playlist tracks.");
        }
        if (entries.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.Id)))
            throw new InvalidDataException("The playlist contains a track without an ID.");

        return new Snapshot
        {
            Name = c.PlaylistName,
            Entries = entries,
            ServerVersion = ReadString(ping, "serverVersion") ?? "not reported",
            ApiVersion = ReadString(ping, "version") ?? ""
        };
    }

    public static async Task<List<string>> PlaylistsAsync(Config c, CancellationToken ct)
    {
        var (_, available) = await GetListsAsync(c, c.Navidrome.Validate(), Client, ct);
        return available.Select(p => ReadString(p, "name")).OfType<string>().ToList();
    }

    private static async Task<(JsonElement Ping, JsonElement[] Playlists)> GetListsAsync(
        Config c, Uri baseUri, HttpClient client, CancellationToken ct)
    {
        var ping = await RequestAsync(c, baseUri, client, "ping", ct);
        var result = await RequestAsync(c, baseUri, client, "getPlaylists", ct);
        if (!result.TryGetProperty("playlists", out var playlists) || playlists.ValueKind == JsonValueKind.Null)
            return (ping, []);
        if (playlists.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Navidrome returned an invalid playlist list.");
        if (!playlists.TryGetProperty("playlist", out var rows) || rows.ValueKind == JsonValueKind.Null)
            return (ping, []);
        if (rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Navidrome returned an invalid playlist list.");
        return (ping, rows.EnumerateArray().ToArray());
    }

    private static async Task<JsonElement> RequestAsync(Config c, Uri baseUri, HttpClient client, string endpoint,
        CancellationToken ct, string? id = null)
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
        if (id is not null)
            fields["id"] = id;

        using var body = new FormUrlEncodedContent(fields);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(c.Navidrome.TimeoutSeconds, 4_294_967)));
        var url = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + $"/rest/{endpoint}.view");
        try
        {
            using var response = await client.PostAsync(url, body, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"Navidrome {endpoint} returned HTTP {(int)response.StatusCode}.");
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("subsonic-response", out var data) ||
                ReadString(data, "status") != "ok")
                throw new InvalidDataException($"Navidrome {endpoint} rejected the request.");
            return data.Clone();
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
