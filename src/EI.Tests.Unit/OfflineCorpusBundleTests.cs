using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EI.Blobs;
using Xunit;

namespace EI.Tests.Unit;

public sealed class OfflineCorpusBundleTests
{
    [Fact]
    public void Verifier_rejects_tampered_content()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var content = Encoding.UTF8.GetBytes("approved corpus text");
        var hash = Convert.ToHexString(SHA256.HashData(content));
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new CorpusBundleManifest(
            "bundle-001", "2026-01", [new("policy/a.txt", hash, content.Length)]));
        var signature = key.SignData(manifest, HashAlgorithmName.SHA256);

        Assert.Throws<InvalidDataException>(() => OfflineCorpusBundleVerifier.Verify(
            manifest, signature, key.ExportSubjectPublicKeyInfo(),
            new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["policy/a.txt"] = Encoding.UTF8.GetBytes("tampered")
            }));
    }

    [Fact]
    public void Verifier_rejects_path_traversal()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new CorpusBundleManifest(
            "bundle-001", "2026-01", [new("../escape.txt", "00", 0)]));
        var signature = key.SignData(manifest, HashAlgorithmName.SHA256);

        Assert.Throws<InvalidDataException>(() => OfflineCorpusBundleVerifier.Verify(
            manifest, signature, key.ExportSubjectPublicKeyInfo(),
            new Dictionary<string, ReadOnlyMemory<byte>>()));
    }
}
