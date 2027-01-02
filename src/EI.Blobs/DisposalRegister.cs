using System.Text;
using System.Text.Json;

namespace EI.Blobs;

/// <summary>
/// The list of disposals carried out, kept beside the blob folder and copied into every backup. A restored older
/// backup does not hold a disposal that this list names, so EISC reports that disposal as outstanding. Each line holds
/// the disposal id, the agency, the case id, the time and the hashes of the removed files: no names.
/// </summary>
public sealed class DisposalRegister
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public DisposalRegister(string blobRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobRoot);
        PathName = PathFor(blobRoot);
    }

    public string PathName { get; }

    /// <summary>The register file that belongs to a blob folder.</summary>
    public static string PathFor(string blobRoot) =>
        Path.GetFullPath(blobRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "-disposal-register.jsonl";

    /// <summary>Adds the disposal once. The same disposal again changes nothing.</summary>
    public async Task AppendAsync(JsonElement disposal, CancellationToken ct = default)
    {
        var id = disposal.GetProperty("id").GetString() ?? throw new ArgumentException("A disposal needs an id.");
        var line = JsonSerializer.Serialize(new
        {
            id,
            agencyId = disposal.GetProperty("agencyId").GetString(),
            caseId = disposal.GetProperty("caseId").GetString(),
            at = disposal.GetProperty("at").GetString(),
            files = disposal.GetProperty("files")
        });
        await Gate.WaitAsync(ct);
        try
        {
            if ((await ReadEntriesAsync(ct)).Any(x => x.GetProperty("id").GetString() == id)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            await using var stream = new FileStream(PathName, FileMode.Append, FileAccess.Write, FileShare.Read);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct);
            await stream.FlushAsync(ct);
            stream.Flush(flushToDisk: true);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Every entry, as a JSON array. A missing register is empty.</summary>
    public async Task<string> ReadAsync(CancellationToken ct = default) =>
        JsonSerializer.Serialize(await ReadEntriesAsync(ct));

    private async Task<List<JsonElement>> ReadEntriesAsync(CancellationToken ct)
    {
        if (!File.Exists(PathName)) return [];
        var entries = new List<JsonElement>();
        foreach (var line in await File.ReadAllLinesAsync(PathName, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line);
            entries.Add(document.RootElement.Clone());
        }
        return entries;
    }
}
