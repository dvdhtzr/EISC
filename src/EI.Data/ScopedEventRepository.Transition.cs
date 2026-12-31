using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

/// <summary>The notice given to the parent before the school district is notified.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionNoticeGiven(string? Id, DateOnly? GivenOn, string? Method, string? Note);

/// <summary>A written objection to notifying the school district.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionObjection(string? Id, DateOnly? ReceivedOn, string? SignedBy, string? Note);

public sealed partial class ScopedEventRepository
{
    public Task<string> ReadTransitionAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_transition_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordTransitionNoticeAsync(RepositoryIdentity identity, string caseId, TransitionNoticeGiven notice, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(notice, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_notice({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordTransitionObjectionAsync(RepositoryIdentity identity, string caseId, TransitionObjection objection, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(objection, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_objection({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    // Why the school district cannot be notified today, or null when it can: no notice, the 30-day period for a
    // written objection, or an objection.
    private static Task<string?> TransitionNotificationGateAsync(EiscDbContext db, string caseId, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"SELECT eisc_transition_notification_gate({caseId}) AS \"Value\"").SingleAsync(ct);
}
