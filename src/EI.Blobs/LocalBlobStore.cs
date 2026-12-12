using System.Net.Http.Headers;
using EI.Shared;
using Minio;
using Minio.DataModel.Args;

namespace EI.Blobs;

public sealed record BlobAddress(
    string Bucket,
    string Sha256,
    long LengthBytes);

public sealed class LocalBlobStore : IDisposable
{
    // A bounded-memory MVP adapter. Large-object streaming
    // requires a separately qualified implementation.
    public const int MaximumBytes = 16 * 1024 * 1024;

    private readonly Uri _endpoint;
    private readonly HttpClient _http;
    private readonly IMinioClient _client;

    public LocalBlobStore(
        Uri endpoint,
        string accessKey,
        string secretKey)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (!endpoint.IsAbsoluteUri ||
            endpoint.Scheme is not ("http" or "https") ||
            endpoint.Host is not (
                "blobs" or "localhost" or "127.0.0.1") ||
            endpoint.AbsolutePath != "/" ||
            endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 ||
            endpoint.Fragment.Length != 0)
            throw new ArgumentException(
                "Only the local MinIO endpoint is supported.",
                nameof(endpoint));

        ArgumentException.ThrowIfNullOrWhiteSpace(accessKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey);

        _endpoint = endpoint;

        _http = new HttpClient(
            new EndpointGuard(endpoint)
            {
                InnerHandler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false
                }
            })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        _client = new MinioClient()
            .WithEndpoint(endpoint.Host, endpoint.Port)
            .WithCredentials(accessKey, secretKey)
            .WithRegion("us-east-1")
            .WithSSL(endpoint.Scheme == "https")
            .WithHttpClient(_http)
            .Build();
    }

    private sealed class EndpointGuard(Uri endpoint) :
        DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            AssertEndpoint(endpoint, request.RequestUri);

            return base.SendAsync(request, cancellationToken);
        }
    }

    private static void AssertEndpoint(
        Uri expected, Uri? actual)
    {
        if (actual is null ||
            !actual.IsAbsoluteUri ||
            actual.Scheme != expected.Scheme ||
            actual.Host != expected.Host ||
            actual.Port != expected.Port)
            throw new InvalidOperationException(
                "Nonlocal object-store destination rejected.");
    }

    public static void ValidateAddress(BlobAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.Bucket is not (
            "originals" or "exports" or "corpus" or "backups"))
            throw new ArgumentException("Invalid blob bucket.");

        if (address.Sha256 is null ||
            address.Sha256.Length != 64 ||
            address.Sha256.Any(c =>
                !((c >= '0' && c <= '9') ||
                  (c >= 'a' && c <= 'f'))))
            throw new ArgumentException(
                "Invalid SHA-256 object address.");

        if (address.LengthBytes < 0 ||
            address.LengthBytes > MaximumBytes)
            throw new ArgumentOutOfRangeException(
                nameof(address));
    }

    public static BlobAddress Describe(
        string bucket,
        ReadOnlySpan<byte> bytes)
    {
        var address = new BlobAddress(
            bucket,
            ContentHash.Sha256(bytes),
            bytes.Length);

        ValidateAddress(address);

        return address;
    }

    // Provisioning is an operator action, never automatic
    // on an application request.
    public async Task ProvisionBucketsAsync(
        CancellationToken ct = default)
    {
        foreach (var bucket in new[]
        {
            "originals", "exports", "corpus", "backups"
        })
        {
            var exists = await _client.BucketExistsAsync(
                new BucketExistsArgs().WithBucket(bucket), ct);

            if (!exists)
                await _client.MakeBucketAsync(
                    new MakeBucketArgs().WithBucket(bucket), ct);
        }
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

        if (!MediaTypeHeaderValue.TryParse(
            contentType, out _))
            throw new ArgumentException(
                "Invalid content type.", nameof(contentType));

        // Freeze caller-owned bytes before hashing.
        var copy = bytes.ToArray();
        var address = Describe(bucket, copy);

        using var stream = new MemoryStream(
            copy, writable: false);

        await _client.PutObjectAsync(
            new PutObjectArgs()
                .WithBucket(address.Bucket)
                .WithObject(address.Sha256)
                .WithStreamData(stream)
                .WithObjectSize(copy.LongLength)
                .WithContentType(contentType),
            ct);

        // Confirm persisted bytes, not merely a successful HTTP
        // response or an object metadata claim.
        _ = await FetchVerifiedAsync(address, ct);

        return address;
    }

    public async Task<byte[]> FetchVerifiedAsync(
        BlobAddress address,
        CancellationToken ct = default)
    {
        ValidateAddress(address);

        using var output = new MemoryStream();
        var callbackRan = false;

        await _client.GetObjectAsync(
            new GetObjectArgs()
                .WithBucket(address.Bucket)
                .WithObject(address.Sha256)
                .WithCallbackStream((Stream source) =>
                {
                    callbackRan = true;
                    var buffer = new byte[81920];

                    int read;

                    while ((read = source.Read(
                        buffer, 0, buffer.Length)) != 0)
                    {
                        ct.ThrowIfCancellationRequested();

                        if (output.Length + read >
                            address.LengthBytes)
                            throw new InvalidDataException(
                                "Unexpected object length.");

                        output.Write(buffer, 0, read);
                    }
                }),
            ct);

        var bytes = output.ToArray();

        if (!callbackRan ||
            bytes.LongLength != address.LengthBytes ||
            ContentHash.Sha256(bytes) != address.Sha256)
            throw new InvalidDataException(
                "Object integrity verification failed.");

        return bytes;
    }

    // This low-level method is not an authorization endpoint.
    // Its future caller must establish case scope, purpose,
    // audit evidence and recipient authorization first.
    public async Task<Uri> CreateReadLinkAsync(
        BlobAddress address,
        int lifetimeSeconds = 60,
        CancellationToken ct = default)
    {
        ValidateAddress(address);

        if (address.Bucket is not ("originals" or "exports"))
            throw new UnauthorizedAccessException(
                "This bucket does not permit signed read links.");

        if (lifetimeSeconds is < 1 or > 300)
            throw new ArgumentOutOfRangeException(
                nameof(lifetimeSeconds));

        _ = await FetchVerifiedAsync(address, ct);

        var link = await _client.PresignedGetObjectAsync(
            new PresignedGetObjectArgs()
                .WithBucket(address.Bucket)
                .WithObject(address.Sha256)
                .WithExpiry(lifetimeSeconds));

        var uri = new Uri(link, UriKind.Absolute);

        AssertEndpoint(_endpoint, uri);

        return uri;
    }

    public void Dispose() => _http.Dispose();
}
