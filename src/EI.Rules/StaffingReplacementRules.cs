namespace EI.Rules;

public sealed record StaffingContinuityFact(
    int Version,
    int OfferRevision,
    string ProviderId,
    string SourceEventId,
    string State,
    DateTimeOffset ReportedAt,
    DateTimeOffset KnownAt,
    string? ReplacesDisruptionEventId);

public sealed record StaffingDisruptionDisposition(
    int Version,
    int OfferRevision,
    string ProviderId,
    string SourceEventId,
    string State,
    DateTimeOffset ReportedAt,
    DateTimeOffset KnownAt,
    bool Resolved,
    string Status,
    string[] VerifiedReplacementSourceIds);

public static class StaffingReplacementRules
{
    public static bool IsDisruption(string state) =>
        state is "interruption_reported" or
            "provider_departure_reported" or
            "missed_start_reported";

    public static bool IsStart(string state) =>
        state=="start_reported_unverified";

    public static StaffingDisruptionDisposition[] Reconcile(
        IEnumerable<StaffingContinuityFact> reports,
        IEnumerable<StaffingEvidenceFinding> evidence,
        bool sourceReviewRequired,
        StaffingScheduleRequirement? need,
        FamilyStaffingPreferences? preferences,
        IReadOnlyDictionary<int,ReportedStaffingOffer> selectedOffers,
        IReadOnlyDictionary<int,ReportedStaffingOffer> disruptedOffers,
        DateOnly businessDate,
        DateTimeOffset now)
    {
        var history=reports.OrderBy(r=>r.Version).ToArray();
        var findings=evidence.ToArray();

        var latest=history
            .GroupBy(r=>r.OfferRevision)
            .ToDictionary(g=>g.Key,g=>g.MaxBy(r=>r.Version)!);

        // One current disruption lineage per offer or
        // service-level continuity group. Earlier evidence
        // remains in the immutable delivery history.
        var disruptions=history
            .Where(r=>IsDisruption(r.State))
            .GroupBy(r=>r.OfferRevision)
            .Select(g=>g.MaxBy(r=>r.Version)!)
            .OrderByDescending(r=>r.Version)
            .ToArray();

        var reviewedStarts=latest.Values
            .Where(r=>IsStart(r.State) &&
                StaffingEvidenceRules.ReviewedDelivery(
                    r.SourceEventId,findings))
            .ToArray();

        // A selected offer is not delivered capacity. Require
        // its separately reviewed actual-start report.
        var eligibleStarts=reviewedStarts
            .Where(r=>selectedOffers.TryGetValue(
                    r.OfferRevision,out var offer) &&
                !string.IsNullOrWhiteSpace(offer.PractitionerId))
            .ToArray();

        int? Capacity(IEnumerable<StaffingContinuityFact> starts)
        {
            if (need is null || preferences is null)
                return null;

            var coverage=StaffingCoverageRules.Calculate(
                need,preferences,
                starts.Select(r=>new StaffingCoverageCandidate(
                    selectedOffers[r.OfferRevision],true)),
                businessDate,now);

            return coverage.CompetingSlots
                ? null
                : coverage.FamilySelectedVisits;
        }

        var totalReviewedCapacity=Capacity(eligibleStarts);

        var results=new List<StaffingDisruptionDisposition>();

        foreach (var disruption in disruptions)
        {
            var resolved=false;
            var status="replacement_followup_required";
            string[] resolutionSources=[];

            var successor=latest[disruption.OfferRevision];

            if (sourceReviewRequired)
            {
                status="delivery_source_review_required";
            }
            else if (disruption.OfferRevision==0 &&
                successor.Version>disruption.Version &&
                successor.ReportedAt>=disruption.ReportedAt &&
                successor.State=="reported_resume_unverified" &&
                StaffingEvidenceRules.ReviewedDelivery(
                    successor.SourceEventId,findings))
            {
                resolved=true;
                status="service_resumption_reviewed";
                resolutionSources=[successor.SourceEventId];
            }
            else if (disruption.OfferRevision>0 &&
                disruption.State=="missed_start_reported" &&
                successor.Version>disruption.Version &&
                successor.ReportedAt>=disruption.ReportedAt &&
                IsStart(successor.State) &&
                StaffingEvidenceRules.ReviewedDelivery(
                    successor.SourceEventId,findings))
            {
                // Same-offer recovery of a missed appointment.
                // This does not establish complete weekly coverage.
                resolved=true;
                status="same_offer_start_reviewed";
                resolutionSources=[successor.SourceEventId];
            }
            else if (disruption.OfferRevision>0)
            {
                var linked=eligibleStarts.Where(r=>
                    r.OfferRevision!=disruption.OfferRevision &&
                    r.ReplacesDisruptionEventId==
                        disruption.SourceEventId &&
                    r.Version>disruption.Version &&
                    r.ReportedAt>=disruption.ReportedAt &&
                    history.Any(commitment=>
                        commitment.OfferRevision==r.OfferRevision &&
                        commitment.State=="provider_commitment_reported" &&
                        commitment.Version>disruption.Version &&
                        commitment.Version<r.Version))
                    .ToArray();

                resolutionSources=linked
                    .Select(r=>r.SourceEventId).ToArray();

                if (linked.Length>0)
                {
                    status="linked_delivery_capacity_review_required";

                    if (need is not null &&
                        disruptedOffers.TryGetValue(
                            disruption.OfferRevision,out var original) &&
                        original.AuthorizationId==need.AuthorizationId &&
                        original.AuthorizationVersion==need.AuthorizationVersion &&
                        original.Visits.Length>0)
                    {
                        // A conservative upper bound on the lost
                        // offer's capacity. Never resolve a larger
                        // disruption from a smaller replacement.
                        var required=Math.Min(
                            need.WeeklyVisits,original.Visits.Length);

                        var linkedCapacity=Capacity(linked);

                        if (linkedCapacity is int capacity &&
                            capacity>=required &&
                            totalReviewedCapacity==need.WeeklyVisits)
                        {
                            resolved=true;
                            status="linked_replacement_reviewed";
                        }
                    }
                }
            }

            results.Add(new(
                disruption.Version,disruption.OfferRevision,
                disruption.ProviderId,disruption.SourceEventId,
                disruption.State,disruption.ReportedAt,
                disruption.KnownAt,resolved,status,resolutionSources));
        }

        return results.ToArray();
    }
}
