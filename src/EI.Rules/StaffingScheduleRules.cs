using System.Globalization;

namespace EI.Rules;

public static class StaffingScheduleRules
{
    // The current service record stores frequency as text.
    // Interpret only its established explicit weekly format.
    // Do not guess schedules from billing units or free text.
    public static int? ReadWeeklyVisits(string? frequency)
    {
        const string suffix = "x weekly";

        if (frequency is null ||
            !frequency.EndsWith(suffix,StringComparison.Ordinal))
            return null;

        var count = frequency[..^suffix.Length];

        if (count.Length == 0 ||
            count[0] == '0' ||
            count.Any(c => c < '0' || c > '9'))
            return null;

        return int.TryParse(
            count,NumberStyles.None,
            CultureInfo.InvariantCulture,out var visits)
            && visits > 0
            ? visits
            : null;
    }

    public static string AuthorityStatus(
        bool caseOpen,
        bool authorizationRecorded,
        bool authorizationCurrent,
        bool planCurrent,
        bool originalScheduleStillBound,
        int? weeklyVisits,
        int durationMinutes)
    {
        if (!caseOpen)
            return "case_not_open";

        if (!authorizationRecorded)
            return "authorization_missing";

        if (!authorizationCurrent)
            return "authorization_not_current";

        if (!planCurrent)
            return "plan_review_required";

        if (!originalScheduleStillBound)
            return "amended_schedule_review_required";

        if (weeklyVisits is null ||
            weeklyVisits <= 0 ||
            durationMinutes <= 0 ||
            durationMinutes > 1440)
            return "schedule_review_required";

        return "current";
    }
}
