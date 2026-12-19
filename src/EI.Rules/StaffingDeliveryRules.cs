namespace EI.Rules;

public sealed record StaffingDeliveryState(
    string State,
    DateTimeOffset ReportedAt,
    DateTimeOffset? PlannedStart);

public static class StaffingDeliveryRules
{
    // These states describe reports. None independently
    // verifies delivery or establishes billing eligibility.
    public static StaffingDeliveryState Advance(
        StaffingDeliveryState? prior,
        string operation,
        DateTimeOffset reportedAt,
        DateTimeOffset? proposedStart,
        DateTimeOffset now)
    {
        if (reportedAt==default || reportedAt>now ||
            (prior is not null && reportedAt<prior.ReportedAt))
            throw new InvalidOperationException(
                "Invalid delivery report occurrence.");

        switch (operation)
        {
            case "provider_commitment":
                if (prior is not null || proposedStart is not null)
                    throw new InvalidOperationException(
                        "Initial provider commitment required.");

                return new("provider_commitment_reported",
                    reportedAt,null);

            case "plan_start":
                if (prior?.State is not (
                        "provider_commitment_reported" or "missed_start_reported") ||
                    proposedStart is null || proposedStart<=reportedAt)
                    throw new InvalidOperationException(
                        "A commitment and later planned appointment are required.");

                return new("start_planned",reportedAt,proposedStart);

            case "missed_start":
            case "reported_start":
                if (prior?.State!="start_planned" ||
                    prior.PlannedStart is null ||
                    proposedStart is not null ||
                    reportedAt<prior.PlannedStart.Value)
                    throw new InvalidOperationException(
                        "An exact elapsed planned appointment is required.");

                return new(operation=="missed_start"
                        ? "missed_start_reported"
                        : "start_reported_unverified",
                    reportedAt,prior.PlannedStart);

            case "provider_departure":
                if (proposedStart is not null ||
                    prior?.State=="provider_departure_reported")
                    throw new InvalidOperationException(
                        "Invalid provider departure successor.");

                return new("provider_departure_reported",
                    reportedAt,prior?.PlannedStart);

            case "interruption":
                if (proposedStart is not null ||
                    (prior is not null &&
                     prior.State!="reported_resume_unverified"))
                    throw new InvalidOperationException(
                        "An unresolved interruption already exists.");

                return new("interruption_reported",
                    reportedAt,null);

            case "reported_resume":
                if (proposedStart is not null ||
                    prior?.State is not (
                        "interruption_reported" or
                        "provider_departure_reported"))
                    throw new InvalidOperationException(
                        "An existing disruption is required.");

                return new("reported_resume_unverified",
                    reportedAt,prior.PlannedStart);

            default:
                throw new ArgumentException(
                    "Unknown delivery report operation.");
        }
    }

    public static bool MatchesPlannedAppointment(
        StaffingScheduleRequirement need,
        FamilyStaffingPreferences preferences,
        ReportedStaffingOffer offer,
        DateOnly localDate,
        TimeOnly localTime,
        DateTimeOffset now)
    {
        if (localDate<offer.AvailableFrom)
            return false;

        foreach (var slot in offer.Visits)
        {
            if (slot.Day!=localDate.DayOfWeek ||
                slot.Start!=localTime)
                continue;

            var single=offer with { Visits=[slot] };

            if (StaffingOfferRules.Evaluate(
                    need,preferences,single,localDate,now)
                    .MatchingVisits is > 0)
                return true;
        }

        return false;
    }
}
