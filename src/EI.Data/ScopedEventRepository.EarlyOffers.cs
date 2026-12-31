using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>What a therapist or agency offered before the family plan. Source says how the coordinator heard it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EarlyOffer(string? Id, string? OfferedBy, string? Discipline, int? WeeklyVisits, int? Minutes, string? Mode,
    DateOnly? OfferedOn, string? Source, string? Note);

/// <summary>The offer was withdrawn, or was entered by mistake.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EarlyOfferEnd(string? Id, string? Reason, string? Note);

public sealed partial class ScopedEventRepository
{
    public Task<string> EnterEarlyOfferAsync(RepositoryIdentity identity, string caseId, EarlyOffer offer, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        var offered = OptionalDay("offered", offer.OfferedOn);
        var minutes = new NpgsqlParameter("minutes", NpgsqlDbType.Integer) { Value = (object?)offer.Minutes ?? DBNull.Value };
        var mode = new NpgsqlParameter("mode", NpgsqlDbType.Text) { Value = (object?)offer.Mode ?? DBNull.Value };
        return DocumentAsync(identity, $"""
            SELECT eisc_early_offer_add({identity.ActorId},{caseId},{offer.Id ?? ""},{offer.OfferedBy ?? ""},{offer.Discipline ?? ""},
                {offer.WeeklyVisits ?? 0},{minutes},{mode},{offered},{offer.Source ?? ""},{offer.Note ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> EndEarlyOfferAsync(RepositoryIdentity identity, string caseId, string offerId, EarlyOfferEnd end, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(end);
        return DocumentAsync(identity, $"""
            SELECT eisc_early_offer_finish({identity.ActorId},{caseId},{offerId},{end.Id ?? ""},{end.Reason ?? ""},{end.Note ?? ""})::text AS "Value"
            """, ct);
    }
}
