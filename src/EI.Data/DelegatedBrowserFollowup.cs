using System.Text.Json;

namespace EI.Data;

public sealed record DelegatedBrowserFollowup(string EventId,string? ReviewId)
{
    public static DelegatedBrowserFollowup Parse(string payload,bool reconciliation)
    {
        using var document=JsonDocument.Parse(payload);
        var root=document.RootElement;
        if (root.ValueKind!=JsonValueKind.Object ||
            !root.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                reconciliation ? new[]{"eventId","reviewId"} : new[]{"eventId"}))
            throw new ArgumentException("Exact delegated followup fields required.");
        static string ReadId(JsonElement element,string name)
        {
            var value=element.GetProperty(name);
            if (value.ValueKind!=JsonValueKind.String)
                throw new ArgumentException("Exact evidence identifier required.");
            var id=value.GetString();
            if (string.IsNullOrWhiteSpace(id) || id.Length>200 || id!=id.Trim() ||
                id.Any(char.IsControl))
                throw new ArgumentException("Exact evidence identifier required.");
            return id;
        }
        return new(ReadId(root,"eventId"),reconciliation?ReadId(root,"reviewId"):null);
    }
}
