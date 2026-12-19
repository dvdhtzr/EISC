namespace EI.Rules;

// All times are local to the case's established agency
// time zone. No conversion from an assumed UTC offset.
public sealed record WeeklyStaffingSlot(
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End);

public sealed record StaffingScheduleRequirement(
    string CaseId,
    string ServiceId,
    string AuthorizationId,
    int AuthorizationVersion,
    int WeeklyVisits,
    int DurationMinutes,
    string Mode,
    string Location,
    bool AuthorityCurrent,
    DateOnly AuthorizationStart,
    DateOnly AuthorizationEnd);

// A null preference record means applicability is unknown.
// Empty arrays and empty language explicitly mean that
// the family reported no constraint in that category.
// Persistence must bind this to the actual source event.
public sealed record FamilyStaffingPreferences(
    string CaseId,
    string ServiceId,
    string SourceEventId,
    string[] AllowedModes,
    string[] AllowedLocations,
    WeeklyStaffingSlot[] Availability,
    string RequiredLanguage);

public sealed record ReportedStaffingOffer(
    string CaseId,
    string ServiceId,
    string AuthorizationId,
    int AuthorizationVersion,
    string SourceEventId,
    string ProviderId,
    string? PractitionerId,
    string Mode,
    string Location,
    string[] Languages,
    WeeklyStaffingSlot[] Visits,
    DateOnly AvailableFrom,
    DateTimeOffset ReportedAt,
    DateTimeOffset ExpiresAt);

// MatchingVisits represents reported compatible capacity,
// not accepted, assigned, delivered or billable visits.
public sealed record StaffingOfferMatch(
    string Status,
    int? MatchingVisits,
    int? RemainingVisits,
    bool PractitionerIdentified);

public static class StaffingOfferRules
{
    public static StaffingOfferMatch Evaluate(
        StaffingScheduleRequirement need,
        FamilyStaffingPreferences? preferences,
        ReportedStaffingOffer offer,
        DateOnly businessDate,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(offer);

        var identified = !string.IsNullOrWhiteSpace(
            offer.PractitionerId);

        StaffingOfferMatch Hold(string status) =>
            new(status,null,null,identified);

        if (!need.AuthorityCurrent ||
            !Present(need.CaseId,need.ServiceId,
                need.AuthorizationId,need.Mode,need.Location) ||
            need.AuthorizationVersion<1 ||
            need.WeeklyVisits<1 ||
            need.DurationMinutes is < 1 or > 1440 ||
            need.AuthorizationEnd<need.AuthorizationStart ||
            businessDate<need.AuthorizationStart ||
            businessDate>need.AuthorizationEnd)
            return Hold("authority_review_required");

        if (offer.CaseId!=need.CaseId ||
            offer.ServiceId!=need.ServiceId ||
            offer.AuthorizationId!=need.AuthorizationId ||
            offer.AuthorizationVersion!=need.AuthorizationVersion)
            return Hold("offer_authority_mismatch");

        if (!Present(offer.SourceEventId,offer.ProviderId,
                offer.Mode,offer.Location) ||
            offer.Languages is null ||
            offer.Languages.Any(string.IsNullOrWhiteSpace) ||
            offer.ReportedAt>now ||
            offer.ExpiresAt<=offer.ReportedAt ||
            !ValidSlots(offer.Visits) ||
            offer.Visits.Length==0 ||
            Overlapping(offer.Visits))
            return Hold("offer_review_required");

        if (offer.ExpiresAt<=now)
            return Hold("offer_expired");

        if (offer.AvailableFrom>need.AuthorizationEnd)
            return Hold("start_outside_authority");

        if (offer.Mode!=need.Mode ||
            offer.Location!=need.Location)
            return new("plan_mismatch",0,
                need.WeeklyVisits,identified);

        if (preferences is null)
            return Hold("preferences_unassessed");

        if (preferences.CaseId!=need.CaseId ||
            preferences.ServiceId!=need.ServiceId ||
            string.IsNullOrWhiteSpace(preferences.SourceEventId) ||
            preferences.AllowedModes is null ||
            preferences.AllowedLocations is null ||
            preferences.RequiredLanguage is null ||
            preferences.AllowedModes.Any(string.IsNullOrWhiteSpace) ||
            preferences.AllowedLocations.Any(string.IsNullOrWhiteSpace) ||
            !ValidSlots(preferences.Availability))
            return Hold("preferences_review_required");

        if (!Allows(preferences.AllowedModes,offer.Mode) ||
            !Allows(preferences.AllowedLocations,offer.Location) ||
            (preferences.RequiredLanguage.Length>0 &&
             !offer.Languages.Contains(
                 preferences.RequiredLanguage,
                 StringComparer.Ordinal)))
            return new("preference_mismatch",0,
                need.WeeklyVisits,identified);

        var firstPossibleDate =
            offer.AvailableFrom>businessDate
                ? offer.AvailableFrom
                : businessDate;

        var compatible = offer.Visits.Count(visit =>
            visit.End.ToTimeSpan()-visit.Start.ToTimeSpan()
                == TimeSpan.FromMinutes(need.DurationMinutes) &&
            OccursWithinAuthority(
                visit.Day,firstPossibleDate,need.AuthorizationEnd) &&
            (preferences.Availability.Length==0 ||
             preferences.Availability.Any(window =>
                 window.Day==visit.Day &&
                 window.Start<=visit.Start &&
                 window.End>=visit.End)));

        var matching = Math.Min(compatible,need.WeeklyVisits);
        var remaining = need.WeeklyVisits-matching;

        return new StaffingOfferMatch(
            matching==0 ? "no_matching_capacity" :
            remaining>0 ? "partial_match" :
            "full_match",
            matching,remaining,identified);
    }

    private static bool Present(params string[] values) =>
        values.All(value => !string.IsNullOrWhiteSpace(value));

    private static bool Allows(string[] allowed,string value) =>
        allowed.Length==0 ||
        allowed.Contains(value,StringComparer.Ordinal);

    private static bool ValidSlots(WeeklyStaffingSlot[]? slots) =>
        slots is not null &&
        slots.All(slot =>
            slot is not null &&
            Enum.IsDefined(slot.Day) &&
            slot.End>slot.Start);

    private static bool Overlapping(WeeklyStaffingSlot[] slots)
    {
        for (var i=0;i<slots.Length;i++)
        {
            for (var j=i+1;j<slots.Length;j++)
            {
                if (slots[i].Day==slots[j].Day &&
                    slots[i].Start<slots[j].End &&
                    slots[j].Start<slots[i].End)
                    return true;
            }
        }

        return false;
    }

    private static bool OccursWithinAuthority(
        DayOfWeek day,DateOnly start,DateOnly end)
    {
        var offset = ((int)day-(int)start.DayOfWeek+7)%7;
        return end.DayNumber-start.DayNumber>=offset;
    }
}
