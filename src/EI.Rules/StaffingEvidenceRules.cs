namespace EI.Rules;

public sealed record StaffingEvidenceFinding(
    string TargetEventId,
    string Kind,
    int Version,
    string Status,
    string ReviewId,
    DateTimeOffset KnownAt);

public sealed record StaffingTimingReview(
    string Status,
    bool AllRequiredEvidenceReviewed,
    DateOnly? EvidenceReviewedOrdinaryDate,
    string[] OutstandingKinds,
    string? ExceptionDisposition=null,
    string? ExceptionReviewId=null);

public static class StaffingEvidenceRules
{
    public static string[] RequiredTimingKinds(
        StaffingTimingAnchors anchors)
    {
        var kinds=new List<string>
        {
            "parent_signature",
            "written_consent",
            "projected_initiation",
            "device_applicability"
        };

        if (anchors.LaterProjectionOn is not null)
            kinds.Add("later_projection");

        return kinds.ToArray();
    }

    public static bool Verified(
        IEnumerable<StaffingEvidenceFinding> findings,
        string target,string kind)
    {
        var latest=findings
            .Where(f=>f.TargetEventId==target && f.Kind==kind)
            .OrderByDescending(f=>f.Version)
            .FirstOrDefault();

        return latest?.Status=="verified";
    }

    public static StaffingTimingReview AssessTiming(
        string target,
        StaffingTimingAnchors anchors,
        StaffingTimingCalculation calculation,
        bool sourceReviewRequired,
        IEnumerable<StaffingEvidenceFinding> findings)
    {
        var rows=findings.ToArray();

        var outstanding=RequiredTimingKinds(anchors)
            .Where(kind=>!Verified(rows,target,kind))
            .ToArray();

        if (sourceReviewRequired)
            return new("source_review_required",false,null,outstanding);

        if (anchors.ParentSignatureOn is null ||
            anchors.WrittenConsentOn is null ||
            anchors.ProjectedInitiationOn is null ||
            anchors.DeviceApplicability=="unknown")
            return new("anchors_incomplete",false,null,outstanding);

        if (outstanding.Length>0)
            return new("independent_review_pending",false,null,outstanding);

        if (anchors.DeviceApplicability!="ordinary" ||
            anchors.LaterProjectionOn is not null)
        {
            var disposition=rows.Where(f=>
                    f.TargetEventId==target &&
                    f.Kind=="exception_disposition")
                .MaxBy(f=>f.Version);

            var status=disposition?.Status switch
            {
                "verified"=>
                    "exception_document_reviewed_policy_unestablished",
                "rejected"=>"exception_not_established",
                "review_required"=>"exception_source_review_required",
                _=>"exception_disposition_pending"
            };

            // Verification of an exception document is not
            // approval of a different statutory clock.
            // No approved exception calculation is supplied.
            return new("exception_policy_review_required",
                true,null,[],status,disposition?.ReviewId);
        }

        if (calculation.ReviewReasons.Any(reason =>
            reason!="independent_timing_evidence_review_required") ||
            calculation.EarliestOrdinaryPolicyDate is null)
            return new("timing_conflict_or_policy_review_required",
                true,null,[]);

        return new("ordinary_evidence_reviewed",true,
            calculation.EarliestOrdinaryPolicyDate,[]);
    }

    public static bool ReviewedDelivery(
        string target,IEnumerable<StaffingEvidenceFinding> findings) =>
        Verified(findings,target,"delivery");
}
