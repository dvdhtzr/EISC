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

/// <summary>One step from the conference to the preschool start, as the district's papers or a caller give it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionStep(string? Id, string? Kind, DateOnly? OccurredOn, string? Source, string? Note, bool? Eligible,
    string? Choice, bool? AssessmentsDone, string? Missing, bool? ParentJoined, string? Place);

/// <summary>The parent's permission to send the transition forms or, separately, the evaluation reports.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionPermission(string? Id, string? Covers, DateOnly? SignedOn, string? SignedBy, string? Note);

/// <summary>One document on a transfer's list.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferredDocument(string? Name, string? Category);

/// <summary>One transfer to the district, with its exact list.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionTransfer(string? Id, DateOnly? SentOn, string? Channel, IReadOnlyList<TransferredDocument>? Documents, string? Note);

/// <summary>A receipt for one transfer, with the documents it lists.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionReceipt(string? Id, string? TransferId, DateOnly? ReceivedOn, string? Reference, IReadOnlyList<string>? Documents);

/// <summary>One fact of closing the case: the reason, the signed form, its transmission, or the official exit.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClosingFact(string? Id, string? Kind, DateOnly? OccurredOn, string? Source, string? Reason, DateOnly? RequestedOn,
    string? Reference, string? Note);

public sealed partial class ScopedEventRepository
{
    public Task<string> RecordClosingFactAsync(RepositoryIdentity identity, string caseId, ClosingFact fact, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(fact, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_closing_fact({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordTransitionPermissionAsync(RepositoryIdentity identity, string caseId, TransitionPermission permission, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(permission, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_permission({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordTransitionTransferAsync(RepositoryIdentity identity, string caseId, TransitionTransfer transfer, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(transfer, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_transfer({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordTransitionReceiptAsync(RepositoryIdentity identity, string caseId, TransitionReceipt receipt, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(receipt, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_receipt({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

    public Task<string> RecordTransitionStepAsync(RepositoryIdentity identity, string caseId, TransitionStep step, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(step, PlanChangeJson);
        return DocumentAsync(identity, $"SELECT eisc_transition_step({identity.ActorId},{caseId},{body}::jsonb)::text AS \"Value\"", ct);
    }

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
    // What the closing facts still lack before the case can be closed, or null.
    private static Task<string?> ClosingGateAsync(EiscDbContext db, string caseId, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"SELECT eisc_closing_gate({caseId}) AS \"Value\"").SingleAsync(ct);

    private static Task<string?> TransitionNotificationGateAsync(EiscDbContext db, string caseId, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"SELECT eisc_transition_notification_gate({caseId}) AS \"Value\"").SingleAsync(ct);
}
