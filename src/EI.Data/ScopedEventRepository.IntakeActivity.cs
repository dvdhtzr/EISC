using EI.Domain;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record IntakeActivityItem(string EventId, string Kind, string Channel, DateOnly OccurredOn);

public sealed record IntakeCompletionItem(string TaskId, string Status, string[] ReadyEventIds);

public sealed partial class ScopedEventRepository
{
    private const string IntakeContactFact = "intake_initial_contact";
    private const string IntakeAppointmentFact = "intake_initial_appointment";

    private static bool IsIntakeFact(ConfirmedFact fact) =>
        fact.Id is IntakeContactFact or IntakeAppointmentFact;

    private static DateOnly LocalDay(DateTimeOffset value, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, zone).DateTime);

    private static bool IsReportedIntakeContact(string kind, string channel,
        string? participantId, PaponeContent? content, IEnumerable<ConfirmedFact> facts) =>
        kind == "service_coordination" && (channel is "live_phone" or "in_person") &&
        participantId is not null && content is not null && content.ParticipantId == participantId &&
        !string.IsNullOrWhiteSpace(content.ParticipantResponse) &&
        facts.Any(f => f is not null && f.AttributedTo == "parent");

    private static async Task ValidateIntakeReportAsync(EiscDbContext db,
        RepositoryIdentity identity, AppendEventRequest request, DateTimeOffset now,
        CancellationToken ct)
    {
        var markers = request.Facts.Where(f => f is not null && IsIntakeFact(f)).ToArray();
        if (markers.Length == 0) return;
        if (!await HasDocumentScopeAsync(db, identity, request.CaseId, "intake", now, ct))
            throw new UnauthorizedAccessException("Explicit intake assignment required.");
        var record = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == request.CaseId, ct);
        var tz = await db.Agencies.AsNoTracking().Select(a => a.IanaTz).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tz);
        if (record.Status != "open" || !IsReportedIntakeContact(request.Kind, request.Channel,
                request.ParticipantId, request.Papone, request.Facts) ||
            request.BusinessEffectiveAt > now || LocalDay(request.BusinessEffectiveAt, zone) < record.ReferralDate ||
            request.Start > now || request.End > now ||
            (request.Start is { } start && LocalDay(start, zone) != LocalDay(request.BusinessEffectiveAt, zone)) ||
            markers.Any(f => (f.AttributedTo != "osc" && f.AttributedTo != identity.ActorId) ||
                string.IsNullOrWhiteSpace(f.Text)))
            throw new ArgumentException("Intake milestone requires actual reported family contact on or after referral.");
        if (!await db.People.AsNoTracking().AnyAsync(p => p.Id == request.ParticipantId &&
            p.Kind == "parent" && p.VerifiedIdentity, ct))
            throw new UnauthorizedAccessException("Verified family participant required.");
        // The appointment marker on a phone contact records the family-driven
        // reason for that mode. Neither the text nor the marker grants consent.
        // BuildPaponeAsync separately validates the actual case-bound speaker.
    }

    private static async Task<IntakeCompletionItem[]> ReadIntakeCompletionAsync(EiscDbContext db,
        RepositoryIdentity identity, CaseHistoryResult history, IntakeActivityItem[] activity,
        CancellationToken ct)
    {
        var items = new List<IntakeCompletionItem>();
        foreach (var task in history.Tasks.Where(t => t.Kind is "initial_contact" or "initial_appointment"))
        {
            var reports = activity.Where(a => a.Kind == "reported_" + task.Kind)
                .Select(a => a.EventId).Distinct(StringComparer.Ordinal).ToArray();
            if (task.Status == "closed")
            {
                var receipt = task.ClosingEvidenceEventId is { } closing &&
                    await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (
                        SELECT 1 FROM task_close_receipt
                        WHERE case_id={history.CaseId} AND task_id={task.Id}
                          AND event_id={closing} AND stage_evidence_id IS NOT NULL
                    ) AS "Value"
                    """).SingleAsync(ct);
                var status = receipt && reports.Any(r => r == task.ClosingEvidenceEventId)
                    ? "closed_historical" : "reconciliation_required";
                if (receipt && status == "reconciliation_required")
                {
                    var reconciliation = await db.Database.SqlQuery<string>($"""
                        SELECT COALESCE(eisc_intake_reconciliation_projection({history.CaseId},{task.Id},{identity.ActorId}),'') AS "Value"
                        """).SingleAsync(ct);
                    if (reports.Any(r => reconciliation == "verified:" + r))
                        status = "reconciled_historical";
                    else if (reconciliation.StartsWith("rejected:", StringComparison.Ordinal))
                        status = "reconciliation_rejected";
                }
                items.Add(new(task.Id, status, []));
                continue;
            }

            var ready = new List<string>();
            var consumed = false;
            foreach (var report in reports)
            {
                var review = await db.Database.SqlQuery<string>($"""
                    SELECT COALESCE(eisc_intake_completion_review({task.Id},{report},{identity.ActorId}),'') AS "Value"
                    """).SingleAsync(ct);
                if (string.IsNullOrEmpty(review)) continue;
                if (await db.TaskCloseEvidenceUsedAsync(report, task.Kind, ct))
                    consumed = true;
                else
                    ready.Add(report);
            }
            items.Add(new(task.Id, ready.Count > 0 ? "ready" : consumed
                ? "shared_evidence_hold" : reports.Length == 0 ? "not_reported" : "review_required",
                ready.ToArray()));
        }
        return items.ToArray();
    }

    private static async Task<IntakeActivityItem[]> ReadIntakeActivityAsync(EiscDbContext db,
        string caseId, DateOnly referralDate, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Events.AsNoTracking().Where(e => e.CaseId == caseId &&
            e.StKnownAt <= now && e.BtEffectiveAt <= now &&
            (e.Kind == "contact_attempt" || e.Kind == "voicemail" || e.Kind == "service_coordination") &&
            !db.Events.Any(s => s.CaseId == caseId && s.PrevEventId == e.Id && s.StKnownAt <= now))
            .OrderBy(e => e.BtEffectiveAt).ThenBy(e => e.Id).ToArrayAsync(ct);
        var participantIds = rows.Select(e => e.ParticipantId).OfType<string>().Distinct().ToArray();
        var people = await db.People.AsNoTracking().Where(p => p.Kind == "parent" && p.VerifiedIdentity &&
            participantIds.Contains(p.Id)).Select(p => p.Id).ToArrayAsync(ct);
        var items = new List<IntakeActivityItem>();
        foreach (var row in rows)
        {
            var day = LocalDay(row.BtEffectiveAt, zone);
            if (day < referralDate || row.StartTs > now || row.EndTs > now ||
                (row.StartTs is { } start && LocalDay(start, zone) != day) ||
                (row.StartTs is { } from && row.EndTs is { } to && to <= from)) continue;
            if (row.ParticipantId is null && ((row.Kind == "contact_attempt" && row.Channel == "phone_attempt") ||
                (row.Kind == "voicemail" && row.Channel == "voicemail")))
            {
                items.Add(new(row.Id, "attempt", row.Channel, day));
                continue;
            }
            var entry = EventMapping.ToDomain(row);
            if (!IsReportedIntakeContact(entry.Kind, entry.Channel, entry.ParticipantId,
                entry.Papone?.Content, entry.ConfirmedFacts) || entry.ParticipantId is null || !people.Contains(entry.ParticipantId)) continue;
            foreach (var fact in entry.ConfirmedFacts.Where(IsIntakeFact))
                if (fact.AttributedTo == "osc" || fact.AttributedTo == entry.AuthorId)
                    items.Add(new(row.Id, fact.Id == IntakeContactFact ? "reported_initial_contact" :
                        "reported_initial_appointment", row.Channel, day));
        }
        return items.ToArray();
    }
}
