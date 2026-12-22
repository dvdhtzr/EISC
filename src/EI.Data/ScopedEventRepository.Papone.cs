using EI.Domain;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    // A correction may not silently change activity, billing inputs or the
    // original atomic task. The recorded interval may change only when the
    // author states why, in one marked fact that stays with the new version.
    internal const string IntervalCorrectionFact = "interval_correction";

    private static void RequirePaponeCorrection(
        AppendEventRequest request, CaseEvent previous, RepositoryIdentity identity)
    {
        if (previous.Papone is null || request.Papone is null ||
            previous.AuthorId != identity.ActorId ||
            previous.Kind != request.Kind || previous.Channel != request.Channel ||
            previous.BusinessEffectiveAt != request.BusinessEffectiveAt ||
            previous.ParticipantId != request.ParticipantId ||
            previous.SourceBlobId != request.SourceBlobId ||
            !previous.ConfirmedFacts.Where(f => f.Id != IntervalCorrectionFact)
                .SequenceEqual(request.Facts.Where(f => f?.Id != IntervalCorrectionFact)))
            throw new InvalidOperationException(
                "A PAPONE correction must preserve the original activity and facts.");

        var reasons = request.Facts.Where(f => f?.Id == IntervalCorrectionFact).ToArray();
        if (previous.Start == request.Start && previous.End == request.End)
        {
            // An earlier interval correction and its reason remain in place.
            if (!previous.ConfirmedFacts.SequenceEqual(request.Facts))
                throw new InvalidOperationException(
                    "A PAPONE correction must preserve the original activity and facts.");
            return;
        }

        if (reasons.Length != 1 || string.IsNullOrWhiteSpace(reasons[0].Text) ||
            (reasons[0].AttributedTo != "osc" && reasons[0].AttributedTo != identity.ActorId))
            throw new InvalidOperationException(
                "A corrected interval requires one coordinator-stated reason.");
        if (request.Start is not { } start || request.End is not { } end || end <= start)
            throw new ArgumentException("A corrected interval requires an actual start and end.");
        // The activity date does not move with its interval.
        if ((start - request.BusinessEffectiveAt).Duration() >= TimeSpan.FromDays(1))
            throw new InvalidOperationException(
                "A corrected interval must remain on the original activity date.");
    }

    private static void RejectUnlinkedIntervalCorrection(AppendEventRequest request)
    {
        if (request.PreviousEventId is null &&
            request.Facts.Any(f => f?.Id == IntervalCorrectionFact))
            throw new ArgumentException("An interval correction must name the corrected event.");
    }

    private static async Task<PaponeNote> BuildPaponeAsync(
        EiscDbContext db, RepositoryIdentity identity, AppendEventRequest request,
        FollowupCommitment? followup, PaponeNote? prior, DateTimeOffset now,
        CancellationToken ct)
    {
        var content = request.Papone!;
        content.Validate();
        var allowed = request.Kind switch
        {
            "service_coordination" => request.Channel is "live_phone" or "in_person",
            "staffing_call" => request.Channel == "live_phone",
            "voicemail" => request.Channel == "voicemail",
            "contact_attempt" => request.Channel == "phone_attempt",
            "written_update" => request.Channel == "written_update",
            "filing" => request.Channel == "filing",
            _ => false
        };
        if (!allowed || content.ParticipantId != request.ParticipantId ||
            request.BusinessEffectiveAt == default || request.BusinessEffectiveAt > now ||
            request.Start > now || request.End > now ||
            (request.Start is { } start && request.End is { } end && end <= start) ||
            request.Facts.Length is < 1 or > 30)
            throw new ArgumentException("Invalid recorded PAPONE activity.");

        var noConversation = request.Kind is "contact_attempt" or "voicemail" or "filing";
        if (noConversation && (content.ParticipantId is not null ||
                              content.ParticipantResponse is not null))
            throw new ArgumentException("This activity cannot establish an actual response.");
        if (request.Kind == "contact_attempt" && followup is null && prior is null)
            throw new ArgumentException("An unanswered attempt requires a retry commitment.");

        var childId = await db.Cases.AsNoTracking().Where(c => c.Id == request.CaseId)
            .Select(c => c.ChildId).SingleAsync(ct);
        var child = await db.People.AsNoTracking().SingleAsync(p => p.Id == childId, ct);
        var authorPersonId = await db.UserAccounts.AsNoTracking()
            .Where(a => a.Id == identity.ActorId).Select(a => a.PersonId).SingleAsync(ct);
        var author = await db.People.AsNoTracking().SingleAsync(p => p.Id == authorPersonId, ct);

        async Task<Records.PersonRow?> Resolve(string? id, bool recipient)
        {
            if (id is null) return null;
            var person = await db.People.AsNoTracking().SingleOrDefaultAsync(
                p => p.Id == id && p.VerifiedIdentity, ct);
            if (person is null || !(recipient && id == childId) &&
                (person.Kind is not ("parent" or "staff") ||
                 !await db.Events.AsNoTracking().AnyAsync(e =>
                     e.CaseId == request.CaseId && e.ParticipantId == id &&
                     e.StKnownAt <= now && e.BtEffectiveAt <= now &&
                     !db.Events.Any(s => s.CaseId == request.CaseId && s.PrevEventId == e.Id), ct)))
                throw new UnauthorizedAccessException("Verified case-linked person required.");
            return person;
        }

        var participant = await Resolve(content.ParticipantId, false);
        var recipient = await Resolve(content.ContactRecipientId, true);
        foreach (var fact in request.Facts)
            if (fact is null || fact.Id.Length > 100 || fact.Text.Length > 4000 ||
                !(fact.AttributedTo == "osc" || fact.AttributedTo == identity.ActorId ||
                  (fact.AttributedTo == "parent" && participant?.Kind == "parent") ||
                  (fact.AttributedTo == "staffer" && participant?.Kind == "staff")))
                throw new ArgumentException("Fact attribution requires the actual linked speaker.");

        if (content.EvidenceEventId is { } source &&
            (source == request.PreviousEventId ||
             !await db.Events.AsNoTracking().AnyAsync(e =>
                 e.Id == source && e.CaseId == request.CaseId &&
                 e.StKnownAt <= now && e.BtEffectiveAt <= now &&
                 !db.Events.Any(s => s.CaseId == request.CaseId && s.PrevEventId == e.Id), ct)))
            throw new UnauthorizedAccessException("Current case-bound evidence event required.");

        return new PaponeNote(content, childId,
            child.VerifiedIdentity ? child.DisplayName : null,
            participant?.DisplayName, recipient?.DisplayName,
            author.VerifiedIdentity ? author.DisplayName : null,
            "Service coordinator (authenticated role)",
            followup?.FactId ?? prior?.CommitmentFactId,
            followup?.DueAt ?? prior?.CommitmentDueAt);
    }
}
