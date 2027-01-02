using System.Text.Json;
using EI.Blobs;
using Xunit;

namespace EI.Tests.Unit;

public sealed class DisposalRegisterTests
{
    private static JsonElement Disposal(string id) => JsonDocument.Parse(JsonSerializer.Serialize(new
    {
        id, agencyId = "AGY-T", caseId = "CASE-T", at = "2027-01-02T00:00:00Z",
        files = new[] { new { bucket = "originals", sha256 = new string('a', 64) } }, childName = "Not kept"
    })).RootElement;

    [Fact]
    public async Task Keeps_each_disposal_once_beside_the_blob_folder_without_other_fields()
    {
        var root = Path.Combine(Path.GetTempPath(), "eisc-register-" + Guid.NewGuid().ToString("N"));
        var register = new DisposalRegister(root);
        try
        {
            Assert.Equal(Path.GetFullPath(root) + "-disposal-register.jsonl", register.PathName);
            Assert.Equal("[]", await register.ReadAsync());
            await register.AppendAsync(Disposal("one"));
            await register.AppendAsync(Disposal("one"));
            await register.AppendAsync(Disposal("two"));
            var entries = JsonDocument.Parse(await register.ReadAsync()).RootElement;
            Assert.Equal(["one", "two"], entries.EnumerateArray().Select(x => x.GetProperty("id").GetString()));
            Assert.DoesNotContain("Not kept", await File.ReadAllTextAsync(register.PathName));
        }
        finally
        {
            if (File.Exists(register.PathName)) File.Delete(register.PathName);
        }
    }

    [Fact]
    public void Removes_a_file_of_a_disposal_once_and_refuses_a_path()
    {
        var root = Path.Combine(Path.GetTempPath(), "eisc-remove-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WindowsFileBlobStore(root);
            var hash = new string('b', 64);
            Directory.CreateDirectory(Path.Combine(root, "originals"));
            File.WriteAllText(Path.Combine(root, "originals", hash), "x");
            Assert.True(store.Remove("originals", hash));
            Assert.False(store.Remove("originals", hash));
            Assert.Throws<ArgumentException>(() => store.Remove("originals", "..\\..\\secret"));
            Assert.Throws<ArgumentException>(() => store.Remove("originals", new string('B', 64)));
            Assert.Throws<ArgumentException>(() => store.Remove("elsewhere", hash));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
