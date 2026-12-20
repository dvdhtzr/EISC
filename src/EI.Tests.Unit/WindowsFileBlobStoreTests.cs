using EI.Blobs;
using Xunit;

namespace EI.Tests.Unit;

public sealed class WindowsFileBlobStoreTests
{
    [Fact]
    public async Task Stores_and_verifies_content_addressed_bytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "eisc-blobs-" + Guid.NewGuid().ToString("N"));
        var bytes = "synthetic evidence"u8.ToArray();
        try
        {
            var store = new WindowsFileBlobStore(root);
            await store.ProvisionBucketsAsync();
            var address = await store.PutAsync("originals", bytes, "text/plain");
            Assert.Equal(bytes, await store.FetchVerifiedAsync(address));
            Assert.True(File.Exists(Path.Combine(root, "originals", address.Sha256)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
