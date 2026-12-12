using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicSync;

public sealed record UpdateRelease(Version Version, long Size, string Digest);

public static class Updates
{
    public const string Installer = "Music-Sync-Setup.exe";
    const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYrE7JDnvBV7QKjkj3K2gCH+8dezqQ0TBd2G1jVyzY+0rjQGWIackJ0aYcw210U5WRDyLvUIFCEvVw+0u77ClOQ==";
    const string Repo = "Yug1900/Music-Sync";
    static readonly HttpClient Client = new()
    {
        DefaultRequestHeaders = { { "User-Agent", "Music-Sync-Updater" } },
        MaxResponseContentBufferSize = 1024 * 1024
    };

    public static async Task<UpdateRelease?> LatestAsync(Version current, CancellationToken ct)
    {
        var json = await Client.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        return Parse(json, current);
    }

    internal static UpdateRelease? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is not ['v', ..] || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}" || version <= current) return null;

        var assets = release.GetProperty("assets").EnumerateArray()
            .Where(a => a.GetProperty("state").GetString() == "uploaded").ToList();
        var setup = assets.SingleOrDefault(a => a.GetProperty("name").GetString() == Installer);
        if (setup.ValueKind != JsonValueKind.Object ||
            !assets.Any(a => a.GetProperty("name").GetString() == Installer + ".sig" && a.GetProperty("size").GetInt64() == 64))
            throw new InvalidDataException("The release is missing its installer or signature.");
        long size = setup.GetProperty("size").GetInt64();
        var hash = setup.GetProperty("digest").GetString();
        if (size is <= 0 or > 536870912 || hash is not { Length: 71 } ||
            !hash.StartsWith("sha256:", StringComparison.Ordinal) || !hash[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid installer size or checksum.");
        return new(version, size, hash[7..].ToLowerInvariant());
    }

    internal static void Authenticate(UpdateRelease release, byte[] signature, string publicKey)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        var message = Encoding.UTF8.GetBytes($"Music-Sync v{release.Version} {release.Digest}");
        if (signature.Length != 64 || !key.VerifyData(message, signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("The update signature could not be verified.");
    }

    public static async Task DownloadAsync(UpdateRelease release, string path, CancellationToken ct)
    {
        var url = $"https://github.com/{Repo}/releases/download/v{release.Version}/{Installer}";
        Authenticate(release, await Client.GetByteArrayAsync(url + ".sig", ct), PublicKey);
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await CopyVerifiedAsync(input, output, release, ct);
    }

    internal static async Task CopyVerifiedAsync(Stream input, Stream output, UpdateRelease release, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long remaining = release.Size;
        int n;
        while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            remaining -= n;
            if (remaining < 0) throw new InvalidDataException("Installer exceeds the published size.");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
        }
        if (remaining != 0 || Convert.ToHexStringLower(hash.GetHashAndReset()) != release.Digest)
            throw new InvalidDataException("Installer download failed verification.");
    }
}
