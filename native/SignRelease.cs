#:property TargetFramework=net10.0-windows

using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

const string publicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYrE7JDnvBV7QKjkj3K2gCH+8dezqQ0TBd2G1jVyzY+0rjQGWIackJ0aYcw210U5WRDyLvUIFCEvVw+0u77ClOQ==";

if (args.Length != 1 || Path.GetFileName(args[0]) != "Music-Sync-Setup.exe")
{
    Console.Error.WriteLine("Usage: dotnet run --file native/SignRelease.cs -- dist/Music-Sync-Setup.exe");
    return 1;
}

try
{
    string path = Path.GetFullPath(args[0]);
    using FileStream installer = File.OpenRead(path);
    FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
    if (string.IsNullOrEmpty(versionInfo.FileVersion))
        throw new InvalidDataException("The installer has no file version.");

    string version = FormattableString.Invariant($"{versionInfo.FileMajorPart}.{versionInfo.FileMinorPart}.{versionInfo.FileBuildPart}");
    string digest = Convert.ToHexStringLower(SHA256.HashData(installer));

    using CngKey key = CngKey.Open("Music-Sync Update Signing 1");
    using var signer = new ECDsaCng(key);
    if (Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()) != publicKey)
        throw new CryptographicException("The signing key does not match the Music-Sync update public key.");

    byte[] message = Encoding.UTF8.GetBytes($"Music-Sync v{version} {digest}");
    byte[] signature = signer.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    File.WriteAllBytes(path + ".sig", signature);
    Console.WriteLine($"{version} {digest}");
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
