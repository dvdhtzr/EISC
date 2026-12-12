using EI.Domain;

namespace EI.Rules;

public sealed record ConsentRequest(
    string AgencyId,
    string CaseId,
    string ServiceId,
    string Purpose,
    string Recipient,
    IReadOnlyList<string> Fields,
    string Channel,
    DateTimeOffset AsOf);

public sealed record ConsentEvidence(
    string AgencyId,
    string CaseId,
    string ConsentId,
    int ConsentVersion,
    string SourceBlobId,
    string SignerId,
    bool SignatureVerified,
    bool SignerAuthorized);

public sealed record ConsentDecision(
    bool Allowed,
    string Reason);

public static class ConsentRules
{
    // The selected consent version is supplied by the caller.
    // Version retrieval and persistence belong to M2.
    public static ConsentDecision Evaluate(
        ConsentRequest request,
        ConsentRecord? consent,
        ConsentEvidence? evidence)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Fields is null ||
            request.Fields.Count == 0 ||
            request.Fields.Any(string.IsNullOrWhiteSpace))
            return new(false, "explicit_fields_required");

        if (consent is null)
            return new(false, "no_consent");

        if (consent.Stamp.AgencyId != request.AgencyId ||
            consent.CaseId != request.CaseId ||
            consent.ServiceId != request.ServiceId)
            return new(false, "scope_mismatch");

        if (consent.SignedAt > request.AsOf)
            return new(false, "not_yet_signed");

        if (consent.RevokedAt is { } revoked &&
            revoked <= request.AsOf)
            return new(false, "revoked");

        if (consent.Purpose != request.Purpose ||
            consent.Channel != request.Channel ||
            !consent.Recipients.Contains(
                request.Recipient, StringComparer.Ordinal) ||
            request.Fields.Any(f => !consent.Fields.Contains(
                f, StringComparer.Ordinal)))
            return new(false, "scope_mismatch");

        if (evidence is null ||
            evidence.AgencyId != request.AgencyId ||
            evidence.CaseId != request.CaseId ||
            evidence.ConsentId != consent.Id ||
            evidence.ConsentVersion != consent.Version ||
            evidence.SourceBlobId != consent.EvidenceBlobId ||
            evidence.SignerId != consent.SignerId ||
            !evidence.SignatureVerified ||
            !evidence.SignerAuthorized)
            return new(false, "consent_evidence_not_verified");

        return new(true, "explicit_verified_consent");
    }
}
