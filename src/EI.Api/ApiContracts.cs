using EI.Data;
using EI.Domain;

namespace EI.Api;

public sealed record AppendEventBody(
    string Kind,
    string? ParticipantId,
    string Channel,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    ConfirmedFact[] Facts,
    string? SourceBlobId,
    DateTimeOffset BusinessEffectiveAt,
    string? PreviousEventId,
    FollowupCommitment? Followup);

public sealed record BillingDayBody(
    string ServiceId,
    string LineId,
    string PolicyId,
    int PolicyVersion,
    string RateId,
    int RateVersion);

public sealed record RevenueTransitionBody(
    string CaseId,
    string ServiceId,
    string? EvidenceId,
    string? ApprovalId,
    string? NewLineId,
    string? Reason);

public sealed record EventResponse(
    CaseEvent Event,
    string? DerivedTaskId);

public sealed record RevenueResponse(
    RevenueView Line,
    string Outcome,
    string? Reason);

internal sealed record WriteIdentity(
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record TaskCloseBody(
    string EvidenceEventId);

public sealed record DocumentEvidenceBody(
    string EvidenceId);

public sealed record StaffingActionBody(
    string Operation,
    string EvidenceEventId);

public sealed record ReferralAdmissionBody(
    string EvidenceId);

public sealed record ReviewTransitionBody(
    string Operation,
    string? ServiceId,
    string? EvidenceId);

public sealed record AuthorizationApprovalBody(
    string ApprovalId);

public sealed record CompletionBody(
    string Operation,
    string EvidenceId);

public sealed record WorkflowAdmissionBody(
    string Operation);

public sealed record AuditPacketBody(string CaseId, string Purpose, string Recipient);

public sealed record CorpusImportBody(string BundleSha256);

public sealed record ConfigureAiBody(bool? Enabled);
