using System.Text.Json;

namespace EI.Data;

public sealed record DelegatedBrowserHandoff(string Decision,string Finding)
{
    public static DelegatedBrowserHandoff Parse(string payload)
    {
        using var document=JsonDocument.Parse(payload);
        var root=document.RootElement;
        if (root.ValueKind!=JsonValueKind.Object ||
            !root.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"decision","finding"}))
            throw new ArgumentException("Exact delegated handoff fields required.");
        var value=root.Deserialize<DelegatedBrowserHandoff>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Invalid delegated handoff.");
        if (value.Decision is not ("received_for_followup" or "needs_correction") ||
            string.IsNullOrWhiteSpace(value.Finding) || value.Finding.Trim().Length>4000)
            throw new ArgumentException("Explicit nonclinical handoff disposition required.");
        return value;
    }
}
