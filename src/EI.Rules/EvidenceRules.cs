using EI.Domain;

namespace EI.Rules;

public sealed record HealthEvidence(
    string AgencyId,
    string CaseId,
    string EvidenceId,
    string? SourceBlobId,
    bool Signed,
    bool Verified);

public sealed record PacketDecision(
    bool Blocked,
    string? Reason,
    string? FollowupOwnerId);

public static class EvaluationRules
{
    public static PacketDecision EvaluateHealthEvidence(
        CaseRecord caseRecord,
        IEnumerable<HealthEvidence> evidence,
        string followupOwnerId)
    {
        ArgumentNullException.ThrowIfNull(caseRecord);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentException.ThrowIfNullOrWhiteSpace(followupOwnerId);

        return EvaluateHealthEvidenceCore(
            caseRecord, evidence, followupOwnerId);
    }

    // The repository supplies currently authorized evaluation
    // staff. No coordinator fallback or arbitrary selection.
    public static PacketDecision EvaluateHealthEvidenceForAssignment(
        CaseRecord caseRecord,
        IEnumerable<HealthEvidence> evidence,
        IEnumerable<string> eligibleEvaluatorIds)
    {
        ArgumentNullException.ThrowIfNull(eligibleEvaluatorIds);

        var owners = eligibleEvaluatorIds
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var owner in owners)
            ArgumentException.ThrowIfNullOrWhiteSpace(owner);

        return EvaluateHealthEvidenceCore(
            caseRecord, evidence,
            owners.Length == 1 ? owners[0] : null);
    }

    private static PacketDecision EvaluateHealthEvidenceCore(
        CaseRecord caseRecord,
        IEnumerable<HealthEvidence> evidence,
        string? followupOwnerId)
    {
        ArgumentNullException.ThrowIfNull(caseRecord);
        ArgumentNullException.ThrowIfNull(evidence);

        var items = evidence.ToArray();

        if (items.Any(e =>
            e.AgencyId != caseRecord.Stamp.AgencyId ||
            e.CaseId != caseRecord.Id))
            throw new ArgumentException(
                "Cross-case or cross-agency evidence.");

        var sufficient = items.Any(e =>
            !string.IsNullOrWhiteSpace(e.EvidenceId) &&
            !string.IsNullOrWhiteSpace(e.SourceBlobId) &&
            e.Signed &&
            e.Verified);

        return sufficient
            ? new PacketDecision(false, null, null)
            : new PacketDecision(
                true,
                "missing_signed_health_evidence",
                followupOwnerId);
    }
}

public sealed record VerifiedIntervalEvidence(
    string AgencyId,
    string CaseId,
    string EventId,
    DateTimeOffset Start,
    DateTimeOffset End,
    string SourceBlobId,
    bool Verified);

public sealed record IntervalHold(
    string EventId,
    string Reason);

public sealed record BillingDayDecision(
    IReadOnlyList<IntervalHold> Holds)
{
    public bool OnHold => Holds.Count != 0;
}

public static class BillingHoldRules
{
    // The caller supplies the eligible-candidate events for the day.
    // Minute grouping, duplicate resolution, and amounts belong to M3.
    public static BillingDayDecision Evaluate(
        CaseSnapshot snapshot,
        IEnumerable<string> candidateEventIds,
        IEnumerable<VerifiedIntervalEvidence> verification)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(candidateEventIds);
        ArgumentNullException.ThrowIfNull(verification);

        var evidence = verification.ToArray();

        if (evidence.Any(e =>
            e.AgencyId != snapshot.Case.Stamp.AgencyId ||
            e.CaseId != snapshot.Case.Id))
            throw new ArgumentException(
                "Cross-case or cross-agency interval evidence.");

        var events = snapshot.Events.ToDictionary(
            e => e.Id, StringComparer.Ordinal);

        var holds = new List<IntervalHold>();

        foreach (var id in candidateEventIds.Distinct(
            StringComparer.Ordinal))
        {
            if (!events.TryGetValue(id, out var entry))
            {
                holds.Add(new IntervalHold(id, "unknown_event"));
                continue;
            }

            var start = entry.Start;
            var end = entry.End;

            if (!start.HasValue ||
                !end.HasValue ||
                end <= start)
            {
                holds.Add(new IntervalHold(
                    id, "missing_or_invalid_interval"));
                continue;
            }

            var verified = evidence.Any(e =>
                e.EventId == id &&
                e.Verified &&
                !string.IsNullOrWhiteSpace(e.SourceBlobId) &&
                e.Start == start &&
                e.End == end);

            if (!verified)
                holds.Add(new IntervalHold(
                    id, "interval_not_verified"));
        }

        return new BillingDayDecision(
            Array.AsReadOnly(holds.ToArray()));
    }
}
