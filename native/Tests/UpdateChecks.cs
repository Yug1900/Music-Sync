using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicSync;

static class UpdateChecks
{
    public static async Task Run()
    {
        var current = new Version(1, 2, 0, 0);
        var bytes = "test installer"u8.ToArray();
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string Feed(string tag, bool draft = false, bool prerelease = false, string signature = Updates.Installer + ".sig") =>
            JsonSerializer.Serialize(new
            {
                tag_name = tag, draft, prerelease,
                assets = new[] {
                    new { name = Updates.Installer, state = "uploaded", size = bytes.Length, digest = "sha256:" + digest },
                    new { name = signature, state = "uploaded", size = 64, digest = "" }
                }
            });
        foreach (var feed in new[] { Feed("v1.2.0"), Feed("v1.1.9"), Feed("v1.2.1", true),
            Feed("v1.2.1", prerelease: true), Feed("v2.0.0-alpha"), Feed("v2.0.0/other") })
            if (Updates.Parse(feed, current) != null) throw new Exception("Not a newer stable release.");
        var release = Updates.Parse(Feed("v1.10.0"), current) ?? throw new Exception("Missed a newer release.");
        void Reject(Action check)
        {
            try { check(); } catch (InvalidDataException) { return; }
            throw new Exception("Accepted an invalid update.");
        }
        Reject(() => Updates.Parse(Feed("v2.0.0", signature: "other.sig"), current));
        Reject(() => Updates.Parse(Feed("v2.0.0").Replace(digest, "invalid"), current));
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        var sig = signer.SignData(Encoding.UTF8.GetBytes($"Music-Sync v1.10.0 {digest}"), HashAlgorithmName.SHA256);
        Updates.Authenticate(release, sig, key);
        Reject(() => Updates.Authenticate(release with { Version = new Version(2, 0, 0) }, sig, key));
        Reject(() => Updates.Authenticate(release with { Digest = "other" }, sig, key));
        sig[1] ^= 1;
        Reject(() => Updates.Authenticate(release, sig, key));

        using var output = new MemoryStream();
        await Updates.CopyVerifiedAsync(new MemoryStream(bytes), output, release, default);
        if (!bytes.SequenceEqual(output.ToArray())) throw new Exception("Wrong installer bytes.");
        foreach (var bad in new[] { bytes[1..], bytes.Append((byte)0).ToArray(), bytes.Reverse().ToArray() })
        {
            try { await Updates.CopyVerifiedAsync(new MemoryStream(bad), Stream.Null, release, default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Accepted altered installer bytes.");
        }
    }
}
