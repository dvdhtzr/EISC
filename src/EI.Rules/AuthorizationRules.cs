using EI.Domain;

namespace EI.Rules;

public sealed record ParentSignedChange(
    string AgencyId,
    string ServiceId,
    string AuthorizationId,
    int CurrentVersion,
    DateTimeOffset SignedAt,
    string SignerId,
    string EvidenceBlobId,
    string RequestedFrequency,
    bool SignatureVerified,
    bool SignerAuthorized);

public sealed record ApprovedAuthorizationChange(
    AuthorizationRecord Replacement,
    DateOnly EffectiveOn,
    DateTimeOffset ApprovedAt,
    DateTimeOffset SystemKnownAt,
    string ApproverId,
    string ApprovalEvidenceBlobId,
    bool ApprovalVerified,
    ParentSignedChange SignedRequest);

public sealed record AuthorizationDecision(
    AuthorizationRecord Current,
    bool ChangeEffective,
    string Reason);

public static class AuthorizationRules
{
    public static AuthorizationDecision Evaluate(
        AuthorizationRecord current,
        ParentSignedChange request,
        ApprovedAuthorizationChange? approval,
        DateOnly businessDate,
        DateTimeOffset knownAsOf)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);

        if (request.AgencyId != current.Stamp.AgencyId ||
            request.ServiceId != current.ServiceId ||
            request.AuthorizationId != current.Id ||
            request.CurrentVersion != current.Version)
            throw new ArgumentException(
                "Change does not bind to current authorization.");

        if (request.SignedAt > knownAsOf ||
            string.IsNullOrWhiteSpace(request.SignerId) ||
            string.IsNullOrWhiteSpace(request.EvidenceBlobId) ||
            string.IsNullOrWhiteSpace(request.RequestedFrequency) ||
            !request.SignatureVerified ||
            !request.SignerAuthorized)
            return new(current, false, "signature_evidence_pending");

        if (approval is null)
            return new(current, false, "awaiting_approved_change");

        if (approval.SignedRequest != request)
            return new(current, false, "approval_request_mismatch");

        var replacement = approval.Replacement;

        if (replacement.Id != current.Id ||
            replacement.ServiceId != current.ServiceId ||
            replacement.Stamp.AgencyId != current.Stamp.AgencyId ||
            replacement.Version != checked(current.Version + 1))
            throw new ArgumentException(
                "Replacement authorization lineage mismatch.");

        if (!approval.ApprovalVerified ||
            string.IsNullOrWhiteSpace(approval.ApproverId) ||
            string.IsNullOrWhiteSpace(
                approval.ApprovalEvidenceBlobId) ||
            approval.ApprovedAt < request.SignedAt ||
            approval.SystemKnownAt < approval.ApprovedAt)
            return new(current, false, "approval_evidence_invalid");

        if (approval.ApprovedAt > knownAsOf ||
            approval.SystemKnownAt > knownAsOf)
            return new(current, false, "approval_not_yet_known");

        if (replacement.Period.Start != approval.EffectiveOn)
            throw new ArgumentException(
                "Replacement period must match effective change.");

        if (businessDate < approval.EffectiveOn)
            return new(current, false, "change_not_yet_effective");

        return new(replacement, true, "approved_change_effective");
    }
}
