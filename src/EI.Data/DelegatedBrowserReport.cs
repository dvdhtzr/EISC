using System.Text.Json;

namespace EI.Data;

// Browser coverage exposes no verified participant identifiers. This transport
// intentionally supports only nonclinical attempts, messages and written updates.
public sealed record DelegatedBrowserReport(string Activity,DateTimeOffset OccurredAt,
    string Summary,string NextAction,DateTimeOffset? RetryAt)
{
    public static DelegatedBrowserReport Parse(string payload)
    {
        using var document=JsonDocument.Parse(payload);
        var root=document.RootElement;
        string[] fields=["activity","occurredAt","summary","nextAction","retryAt"];
        if (root.ValueKind!=JsonValueKind.Object ||
            !root.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(fields.Order()))
            throw new ArgumentException("Exact delegated report fields required.");
        var value=root.Deserialize<DelegatedBrowserReport>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Invalid delegated report.");
        if (value.Activity is not ("contact_attempt" or "voicemail" or "written_update") ||
            value.OccurredAt==default || value.OccurredAt>DateTimeOffset.UtcNow ||
            string.IsNullOrWhiteSpace(value.Summary) || value.Summary.Trim().Length>4000 ||
            string.IsNullOrWhiteSpace(value.NextAction) || value.NextAction.Trim().Length>1000 ||
            ((value.Activity is "contact_attempt" or "voicemail") && value.RetryAt is null) ||
            (value.RetryAt is not null && value.RetryAt<=value.OccurredAt))
            throw new ArgumentException("Invalid delegated report activity or retry commitment.");
        return value;
    }
}
