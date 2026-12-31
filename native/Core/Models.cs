using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync;

public record SyncProgress(string Stage, int Current = 0, int Total = 0, string Unit = "", string Detail = "");

// Older manifests contain both integer tags and strings such as "3/12".
public sealed class StringTag : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number ? reader.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
                                                : reader.GetString() ?? "";
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed class Track
{
    [JsonConverter(typeof(StringTag))] [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("artist")] public string Artist { get; set; } = "";
    [JsonPropertyName("album")] public string Album { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("track"), JsonConverter(typeof(StringTag))] public string Number { get; set; } = "";
    [JsonConverter(typeof(StringTag))] [JsonPropertyName("discNumber")] public string DiscNumber { get; set; } = "";
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] [JsonPropertyName("duration")] public double Duration { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    internal long OriginalSize => Extra?.TryGetValue("size", out var bytes) == true &&
        long.TryParse(bytes.ToString(), out var size) && size > 0 ? size : 0;

    [JsonIgnore] public bool CanDownload => OriginalSize > 0 && (Extra?.TryGetValue("suffix", out var suffix) == true
        ? suffix.ToString().Equals("flac", StringComparison.OrdinalIgnoreCase)
        : Path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase));

    public Track Selection() => new() { Id = Id, Artist = Artist, Title = Title, Album = Album };
}

public sealed class Snapshot
{
    public string PlaylistId { get; set; } = "";
    public string CollectionKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string LegacyName { get; set; } = "";
    [JsonIgnore] public string? AppleName { get; set; }
    public bool Unavailable { get; set; }
    public string Issue { get; set; } = "";
    public List<string> UnavailableSongs { get; set; } = [];
    public string CapturedUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public string ServerVersion { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    public List<Track> Entries { get; set; } = [];
    [JsonIgnore] public IEnumerable<string> SelectedIds => Entries.Select(t => t.Id).Concat(UnavailableSongs);
}
