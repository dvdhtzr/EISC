using System.Text.Json.Serialization;

namespace EI.Rules;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingOutreachBody(
    string RecipientId,
    string Channel,
    string RecipientApprovalReference,
    string ChannelApprovalReference,
    string DisclosureBasis,
    bool RecipientAndChannelConfirmed,
    bool NoIdentifyingInformationConfirmed,
    string Outcome,
    DateTimeOffset ReportedAt,
    string InternalNote);

public static class StaffingOutreachRules
{
    // This text cannot incorporate a case identifier, discipline,
    // rare language, location, schedule or family information.
    // No caller-supplied interpolation is permitted.
    public const string GenericInquiry =
        "Are you currently accepting new referrals? " +
        "Please confirm general availability through your approved intake channel.";

    private static bool Text(string? value,int max) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length<=max &&
        value==value.Trim() &&
        !value.Any(char.IsControl);

    public static void Validate(
        StaffingOutreachBody body,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (!Text(body.RecipientId,200) ||
            !Text(body.RecipientApprovalReference,500) ||
            !Text(body.ChannelApprovalReference,500) ||
            !Text(body.InternalNote,2000))
            throw new ArgumentException(
                "Recipient, approval references and actual internal facts required.");

        if (body.Channel is not (
                "phone" or "approved_portal" or "secure_email"))
            throw new ArgumentException(
                "Explicit approved outreach channel required.");

        if (!body.RecipientAndChannelConfirmed ||
            !body.NoIdentifyingInformationConfirmed ||
            body.DisclosureBasis!="generic_capacity_only")
            throw new InvalidOperationException(
                "Only explicitly confirmed non-identifying outreach is permitted.");

        if (body.Outcome is not (
                "planned" or "reported_no_response" or
                "reported_capacity_lead" or "reported_no_capacity" or
                "reported_redirected" or "disclosure_review_required"))
            throw new ArgumentException(
                "Explicit outreach outcome required.");

        if (body.ReportedAt==default || body.ReportedAt>now)
            throw new ArgumentException(
                "Actual report occurrence required.");
    }

    public static bool IsCapacityLead(string outcome) =>
        outcome=="reported_capacity_lead";

    public static bool CanRecord(
        bool caseOpen,
        bool authorityCurrent,
        bool searchRecorded,
        bool firstVisitConfirmed,
        bool replacementSearchOpen,
        bool sourceReviewRequired) =>
        caseOpen &&
        authorityCurrent &&
        searchRecorded &&
        !sourceReviewRequired &&
        (!firstVisitConfirmed || replacementSearchOpen);
}
