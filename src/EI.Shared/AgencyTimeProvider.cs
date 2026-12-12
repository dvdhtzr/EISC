namespace EI.Shared;

public sealed class AgencyTimeProvider : ITimeProvider
{
    private readonly TimeProvider clock;

    public AgencyTimeProvider(
        string ianaZone,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ianaZone);

        // Never silently fall back to the host's local zone.
        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(ianaZone, out _))
            throw new ArgumentException(
                "A recognized IANA time zone is required.",
                nameof(ianaZone));

        AgencyZone = TimeZoneInfo.FindSystemTimeZoneById(ianaZone);

        this.clock = clock ?? TimeProvider.System;
    }

    public TimeZoneInfo AgencyZone { get; }

    public DateTimeOffset UtcNow() =>
        clock.GetUtcNow().ToUniversalTime();

    public DateOnly LocalToday() => LocalDay(UtcNow());

    public DateOnly LocalDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(instant, AgencyZone).DateTime);
}
