using System.Net.Http.Headers;
using EI.Shared;

namespace EI.Blobs;

/// <summary>
/// Native Windows content-addressed blob storage. The directory is an
/// operator-provisioned boundary; callers still receive integrity-verified
/// bytes and bucket/address validation used by the native runtime.
/// </summary>
public sealed class WindowsFileBlobStore
{
    public const int MaximumBytes = LocalBlobStore.MaximumBytes;

    private readonly string _root;

    public WindowsFileBlobStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    /// <summary>Removes a file of a disposal. A file that is already gone is not an error.</summary>
    public bool Remove(string bucket, string sha256)
    {
        if (sha256 is not { Length: 64 } || sha256.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)))
            throw new ArgumentException("Invalid blob hash.", nameof(sha256));
        var path = Path.Combine(BucketPath(bucket), sha256);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public Task ProvisionBucketsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var bucket in new[] { "originals", "exports", "corpus", "backups" })
            Directory.CreateDirectory(BucketPath(bucket));
        return Task.CompletedTask;
    }

    public async Task<BlobAddress> PutAsync(
        string bucket,
        byte[] bytes,
        string contentType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaximumBytes)
            throw new ArgumentOutOfRangeException(nameof(bytes));
        if (!MediaTypeHeaderValue.TryParse(contentType, out _))
            throw new ArgumentException("Invalid content type.", nameof(contentType));

        var copy = bytes.ToArray();
        var address = LocalBlobStore.Describe(bucket, copy);
        var directory = BucketPath(address.Bucket);
        Directory.CreateDirectory(directory);
        var target = ObjectPath(address);

        if (!File.Exists(target))
        {
            var temporary = Path.Combine(directory, $".{address.Sha256}.{Guid.NewGuid():N}.tmp");
            await File.WriteAllBytesAsync(temporary, copy, ct);
            File.Move(temporary, target, overwrite: false);
        }

        _ = await FetchVerifiedAsync(address, ct);
        return address;
    }

    public async Task<byte[]> FetchVerifiedAsync(
        BlobAddress address,
        CancellationToken ct = default)
    {
        LocalBlobStore.ValidateAddress(address);
        var bytes = await File.ReadAllBytesAsync(ObjectPath(address), ct);
        if (bytes.LongLength != address.LengthBytes ||
            ContentHash.Sha256(bytes) != address.Sha256)
            throw new InvalidDataException("Object integrity verification failed.");
        return bytes;
    }

    public async Task<Uri> CreateReadLinkAsync(
        BlobAddress address,
        int lifetimeSeconds = 60,
        CancellationToken ct = default)
    {
        LocalBlobStore.ValidateAddress(address);
        if (address.Bucket is not ("originals" or "exports"))
            throw new UnauthorizedAccessException("This bucket does not permit read links.");
        if (lifetimeSeconds is < 1 or > 300)
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds));
        _ = await FetchVerifiedAsync(address, ct);
        return new Uri(ObjectPath(address));
    }

    private string BucketPath(string bucket)
    {
        if (bucket is not ("originals" or "exports" or "corpus" or "backups"))
            throw new ArgumentException("Invalid blob bucket.", nameof(bucket));
        return Path.Combine(_root, bucket);
    }

    private string ObjectPath(BlobAddress address)
    {
        LocalBlobStore.ValidateAddress(address);
        return Path.Combine(BucketPath(address.Bucket), address.Sha256);
    }
}
