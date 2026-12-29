using EI.Domain;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private const string CommitmentBasis = "event_commitment:";

    private static (string EventId, string FactId)? CommitmentSource(
        string deadlineBasis)
    {
        if (!deadlineBasis.StartsWith(CommitmentBasis, StringComparison.Ordinal))
            return null;

        var parts = deadlineBasis[CommitmentBasis.Length..].Split(':', 2);

        return parts is [{ Length: > 0 }, { Length: > 0 }]
            ? (parts[0], parts[1])
            : null;
    }

    // What the coordinator agreed to do, by deadline basis. The text comes from
    // the contact that created the task. A correction cannot change it.
    private static async Task<Dictionary<string, string>> ReadCommitmentsAsync(
        EiscDbContext db,
        IEnumerable<string> deadlineBases,
        CancellationToken ct)
    {
        var sources = deadlineBases
            .Distinct(StringComparer.Ordinal)
            .Select(basis => (Basis: basis, Source: CommitmentSource(basis)))
            .Where(item => item.Source is not null)
            .ToArray();

        var ids = sources.Select(item => item.Source!.Value.EventId)
            .Distinct(StringComparer.Ordinal).ToArray();

        var facts = ids.Length == 0
            ? []
            : (await db.Events.AsNoTracking()
                .Where(e => ids.Contains(e.Id))
                .ToArrayAsync(ct))
                .ToDictionary(
                    e => e.Id,
                    e => EventMapping.ToDomain(e).ConfirmedFacts,
                    StringComparer.Ordinal);

        var commitments = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (basis, source) in sources)
        {
            if (facts.TryGetValue(source!.Value.EventId, out var recorded) &&
                recorded.FirstOrDefault(f => f.Id == source.Value.FactId)
                    is { } fact)
                commitments[basis] = fact.Text;
        }

        return commitments;
    }

    // Correcting a contact must not strand the follow-up it created. The task
    // stays closable while the current version still states the same commitment.
    private static async Task RequireCurrentCommitmentAsync(
        EiscDbContext db,
        EI.Data.Records.EventRow source,
        string factId,
        CancellationToken ct)
    {
        var current = source;

        while (await db.Events.AsNoTracking().SingleOrDefaultAsync(
            e => e.CaseId == source.CaseId && e.PrevEventId == current.Id,
            ct) is { } successor)
            current = successor;

        if (current.Id == source.Id)
            return;

        ConfirmedFact? Commitment(EI.Data.Records.EventRow row) =>
            EventMapping.ToDomain(row).ConfirmedFacts
                .SingleOrDefault(f => f.Id == factId);

        if (Commitment(source) is not { } original ||
            Commitment(current) != original)
            throw new OperationConflictException(
                "commitment_changed",
                "Task source has been superseded.");
    }
}
