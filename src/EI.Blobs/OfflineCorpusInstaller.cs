namespace EI.Blobs;

public sealed record InstalledCorpusFile(
    string Path,
    BlobAddress Address);

public sealed record InstalledCorpusBundle(
    string BundleId,
    string Version,
    InstalledCorpusFile[] Files);

/// <summary>Verifies before installing; never writes an unverified corpus file.</summary>
public sealed class OfflineCorpusInstaller(WindowsFileBlobStore store)
{
    public async Task<InstalledCorpusBundle> InstallAsync(
        ReadOnlyMemory<byte> manifest,
        ReadOnlyMemory<byte> signature,
        ReadOnlyMemory<byte> publicKey,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var verified = OfflineCorpusBundleVerifier.Verify(
            manifest.Span, signature.Span, publicKey.Span, files);

        await store.ProvisionBucketsAsync(cancellationToken);
        var installed = new List<InstalledCorpusFile>(verified.Files.Length);
        foreach (var entry in verified.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var address = await store.PutAsync(
                "corpus", files[entry.Path].ToArray(), "application/octet-stream", cancellationToken);
            installed.Add(new InstalledCorpusFile(entry.Path, address));
        }

        return new InstalledCorpusBundle(
            verified.BundleId, verified.Version, installed.ToArray());
    }
}
