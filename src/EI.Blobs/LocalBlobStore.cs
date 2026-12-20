using EI.Shared;

namespace EI.Blobs;

public sealed record BlobAddress(string Bucket, string Sha256, long LengthBytes);

/// <summary>Compatibility facade backed by the native Windows file store.</summary>
public sealed class LocalBlobStore : IDisposable
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    private readonly WindowsFileBlobStore _store;

    public LocalBlobStore(Uri endpoint, string accessKey, string secretKey)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") ||
            endpoint.Host is not ("blobs" or "localhost" or "127.0.0.1") ||
            endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Only a local blob endpoint is supported.", nameof(endpoint));
        _store = new WindowsFileBlobStore(Path.Combine(
            Path.GetTempPath(), "eisc-native-blobs", endpoint.Port.ToString()));
    }

    public static void ValidateAddress(BlobAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Bucket is not ("originals" or "exports" or "corpus" or "backups"))
            throw new ArgumentException("Invalid blob bucket.");
        if (address.Sha256 is null || address.Sha256.Length != 64 ||
            address.Sha256.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)))
            throw new ArgumentException("Invalid SHA-256 object address.");
        if (address.LengthBytes < 0 || address.LengthBytes > MaximumBytes)
            throw new ArgumentOutOfRangeException(nameof(address));
    }

    public static BlobAddress Describe(string bucket, ReadOnlySpan<byte> bytes)
    {
        var address = new BlobAddress(bucket, ContentHash.Sha256(bytes), bytes.Length);
        ValidateAddress(address);
        return address;
    }

    public Task ProvisionBucketsAsync(CancellationToken ct = default) => _store.ProvisionBucketsAsync(ct);
    public Task<BlobAddress> PutAsync(string bucket, byte[] bytes, string contentType, CancellationToken ct = default) => _store.PutAsync(bucket, bytes, contentType, ct);
    public Task<byte[]> FetchVerifiedAsync(BlobAddress address, CancellationToken ct = default) => _store.FetchVerifiedAsync(address, ct);
    public Task<Uri> CreateReadLinkAsync(BlobAddress address, int lifetimeSeconds = 60, CancellationToken ct = default) => _store.CreateReadLinkAsync(address, lifetimeSeconds, ct);
    public void Dispose() { }
}
