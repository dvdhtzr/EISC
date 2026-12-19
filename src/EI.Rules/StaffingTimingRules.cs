using EI.Domain;

namespace EI.Rules;

public sealed record StaffingTimingAnchors(
    DateOnly? ParentSignatureOn,
    DateOnly? WrittenConsentOn,
    DateOnly? ProjectedInitiationOn,
    DateOnly? LaterProjectionOn,
    string? LaterProjectionReference,
    string DeviceApplicability);

public sealed record StaffingTimingCalculation(
    DeadlineResult? NycExpectation,
    DeadlineResult? StateOutsideLimit,
    DateOnly? EarliestOrdinaryPolicyDate,
    DateOnly? OriginalAuthorizedStart,
    string[] ReviewReasons);

public static class StaffingTimingRules
{
    public static void Validate(
        StaffingTimingAnchors anchors,
        DateOnly occurrenceDate)
    {
        ArgumentNullException.ThrowIfNull(anchors);

        if (anchors.DeviceApplicability is not (
                "ordinary" or "device" or "unknown"))
            throw new ArgumentException(
                "Explicit device applicability required.");

        if (anchors.ParentSignatureOn>occurrenceDate ||
            anchors.WrittenConsentOn>occurrenceDate)
            throw new ArgumentException(
                "A reported signature or consent cannot be in the future.");

        if (anchors.LaterProjectionOn is not null &&
            (anchors.ProjectedInitiationOn is null ||
             anchors.LaterProjectionOn<=anchors.ProjectedInitiationOn ||
             string.IsNullOrWhiteSpace(
                 anchors.LaterProjectionReference)))
            throw new ArgumentException(
                "Later projection requires an earlier original projection and separate source.");

        if (anchors.LaterProjectionOn is null &&
            !string.IsNullOrEmpty(anchors.LaterProjectionReference))
            throw new ArgumentException(
                "Later-projection reference has no corresponding date.");
    }

    public static StaffingTimingCalculation Calculate(
        StaffingTimingAnchors anchors,
        DateOnly? authorizedStart,
        PolicyRule? nyc,
        PolicyRule? state,
        DateOnly occurrenceDate)
    {
        Validate(anchors,occurrenceDate);

        var review=new List<string>();

        // Dates are reported facts until independently reviewed.
        review.Add("independent_timing_evidence_review_required");

        if (anchors.ParentSignatureOn is null)
            review.Add("parent_signature_missing");

        if (anchors.WrittenConsentOn is null)
            review.Add("written_consent_missing");

        if (anchors.ProjectedInitiationOn is null)
            review.Add("projected_initiation_missing");

        if (authorizedStart is null)
            review.Add("original_authorized_start_missing");

        if (anchors.ParentSignatureOn is DateOnly signed &&
            anchors.WrittenConsentOn is DateOnly consent &&
            signed!=consent)
            review.Add("signature_and_consent_dates_differ");

        if (anchors.WrittenConsentOn is DateOnly consentDate &&
            anchors.ProjectedInitiationOn is DateOnly projection &&
            projection<consentDate)
            review.Add("projection_precedes_written_consent");

        if (authorizedStart is DateOnly authorized &&
            anchors.ProjectedInitiationOn is DateOnly projected &&
            authorized!=projected)
            review.Add("authorized_and_projected_start_differ");

        if (anchors.DeviceApplicability!="ordinary")
            review.Add("device_exception_review_required");

        if (anchors.LaterProjectionOn is not null)
            review.Add("later_projection_approval_review_required");

        if (nyc is not null &&
            nyc.Activity!="nyc_service_start")
            throw new ArgumentException("NYC policy activity mismatch.");

        if (state is not null &&
            state.Activity!="state_service_start")
            throw new ArgumentException("State policy activity mismatch.");

        if (nyc is not null && state is not null &&
            nyc.Stamp.AgencyId!=state.Stamp.AgencyId)
            throw new ArgumentException("Policy agency mismatch.");

        DeadlineResult? nycDate=null;
        DeadlineResult? stateDate=null;

        // Select policy effective on each original anchor.
        // Later reports do not move the policy evaluation date.
        if (anchors.ParentSignatureOn is DateOnly nycAnchor &&
            nyc is not null && nyc.AppliesOn(nycAnchor))
            nycDate=CalendarRules.Evaluate(
                nycAnchor,nycAnchor,nyc);
        else
            review.Add("nyc_clock_requires_review");

        if (anchors.ProjectedInitiationOn is DateOnly stateAnchor &&
            state is not null && state.AppliesOn(stateAnchor))
            stateDate=CalendarRules.Evaluate(
                stateAnchor,stateAnchor,state);
        else
            review.Add("state_clock_requires_review");

        DateOnly? earliest=null;

        if (nycDate is not null && stateDate is not null)
            earliest=nycDate.Due<=stateDate.Due
                ? nycDate.Due : stateDate.Due;

        // Preserve the ordinary clocks even when an exception
        // or later projection is reported. Do not automatically
        // substitute a different deadline.
        return new(nycDate,stateDate,earliest,
            authorizedStart,review.ToArray());
    }
}
