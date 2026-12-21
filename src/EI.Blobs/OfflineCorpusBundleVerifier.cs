using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EI.Blobs;

public sealed record CorpusBundleFile(string Path, string Sha256, long LengthBytes);
public sealed record CorpusBundleManifest(string BundleId, string Version, CorpusBundleFile[] Files);

/// <summary>Fail-closed verifier for signed, offline corpus bundles.</summary>
public static class OfflineCorpusBundleVerifier
{
    public const int MaximumFileBytes = 16 * 1024 * 1024;
    public const int MaximumFiles = 4096;

    public static CorpusBundleManifest Verify(
        ReadOnlySpan<byte> manifestBytes,
        ReadOnlySpan<byte> signature,
        ReadOnlySpan<byte> publicKey,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files)
    {
        using var verifier = ECDsa.Create();
        try { verifier.ImportSubjectPublicKeyInfo(publicKey, out _); }
        catch (CryptographicException exception) { throw new InvalidDataException("Invalid corpus public key.", exception); }
        if (!verifier.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256))
            throw new CryptographicException("Corpus manifest signature verification failed.");

        var manifest = JsonSerializer.Deserialize<CorpusBundleManifest>(manifestBytes)
            ?? throw new InvalidDataException("Corpus manifest is empty.");
        if (string.IsNullOrWhiteSpace(manifest.BundleId) || string.IsNullOrWhiteSpace(manifest.Version) ||
            manifest.Files is null || manifest.Files.Length > MaximumFiles)
            throw new InvalidDataException("Corpus manifest metadata is invalid.");

        foreach (var entry in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(entry.Path) || Path.IsPathRooted(entry.Path) ||
                entry.Path.Contains("..", StringComparison.Ordinal) || entry.Path.Contains('\\') ||
                entry.LengthBytes < 0 || entry.LengthBytes > MaximumFileBytes ||
                entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Corpus manifest contains an invalid file entry.");
            if (!files.TryGetValue(entry.Path, out var content) || content.Length != entry.LengthBytes ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(entry.Sha256), SHA256.HashData(content.Span)))
                throw new InvalidDataException($"Corpus file failed integrity verification: {entry.Path}");
        }
        return manifest;
    }
}
