namespace EI.Shared;

// Clock abstraction. Deadline math is computed in the agency's configured IANA zone.
// Storage is always UTC; the local-day view is derived here.
public interface ITimeProvider
{
    DateTimeOffset UtcNow();
    TimeZoneInfo AgencyZone { get; }
    DateOnly LocalToday();
    DateOnly LocalDay(DateTimeOffset instant);
}
