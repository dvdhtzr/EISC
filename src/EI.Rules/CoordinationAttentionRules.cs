namespace EI.Rules;

public sealed record CoordinationAttention(
    string Kind,
    string Priority,
    DateOnly? DueOn,
    string? RecordedOwnerId);

public static class CoordinationAttentionRules
{
    private static CoordinationAttention Review(string kind) =>
        new(kind,"review",null,null);

    public static CoordinationAttention[] Monthly(
        MonthlyMonitoringProjection monitoring,
        DateOnly today)
    {
        var items=new List<CoordinationAttention>();

        if (monitoring.SourceReviewRequired)
            items.Add(Review("monitoring_source_review"));

        if (monitoring.RosterStatus!="current_plan" ||
            monitoring.Status=="service_roster_changed")
            items.Add(Review("monitoring_roster_review"));

        if (monitoring.CurrentConversation is null)
            items.Add(Review("monthly_conversation_missing"));
        else if (monitoring.Status==
                    "current_month_questions_outstanding")
            items.Add(Review("monthly_questions_outstanding"));

        if (monitoring.OpenConcerns.Length>0)
            items.Add(Review("family_concerns_outstanding"));

        if (monitoring.NextContactOn is DateOnly due)
        {
            var priority=due<today
                ? "overdue"
                : due==today
                    ? "due_today"
                    : "upcoming";

            items.Add(new(
                "monthly_next_contact",
                priority,due,
                monitoring.NextContactOwnerId));
        }

        return items.ToArray();
    }

    public static CoordinationAttention[] Service(
        bool onCurrentRoster,
        string authorityStatus,
        bool staffingSourceReview,
        bool deliverySourceReview,
        bool replacementRequired,
        bool replacementSearchOpen,
        bool appointmentElapsed,
        string timingStatus)
    {
        var items=new List<CoordinationAttention>();

        if (deliverySourceReview)
            items.Add(Review("delivery_source_review"));

        if (replacementRequired)
            items.Add(Review(replacementSearchOpen
                ? "replacement_followup"
                : "replacement_review"));

        if (appointmentElapsed)
            items.Add(Review("appointment_outcome_required"));

        if (!onCurrentRoster)
            return items.ToArray();

        if (authorityStatus!="current")
            items.Add(Review("service_authority_review"));

        if (staffingSourceReview)
            items.Add(Review("staffing_source_review"));

        if (timingStatus!="ordinary_evidence_reviewed")
            items.Add(Review(
                timingStatus=="exception_policy_review_required" ||
                timingStatus=="timing_conflict_or_policy_review_required"
                    ? "timing_policy_review"
                    : "timing_evidence_review"));

        return items.ToArray();
    }
}
