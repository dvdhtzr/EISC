using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record ClosingEvidence(
    string EvidenceId,
    DateTimeOffset OccurredAt,
    DateTimeOffset RegisteredAt,
    string ReviewerId,
    string? Finding);

public sealed record ClosingTask(
    string Id,
    string Kind,
    string OwnerId,
    DateTimeOffset DueAt);

public sealed record ClosingPlan(
    DateTimeOffset? RecordedAt,
    DateOnly? NotificationDeadline,
    DateOnly? EligibilityStart,
    bool? LateReferral);

public sealed record ClosingStep(
    string Operation,
    DateTimeOffset? RecordedAt,
    string[] Blockers,
    ClosingEvidence[] Evidence);

public sealed record CaseClosingSnapshot(
    string CaseId,
    string? ChildName,
    string Status,
    string TimeZone,
    DateTimeOffset KnownAt,
    bool OptOutVerified,
    ClosingPlan Plan,
    ClosingTask[] OpenTasks,
    string[] ReadinessHolds,
    ClosingStep[] Steps);

public sealed partial class ScopedEventRepository
{
    // Read-only guidance for the closing screen. CompleteCaseActionAsync and
    // ExecuteReviewTransitionAsync still decide every write on their own.
    public async Task<CaseClosingSnapshot> ReadCaseClosingAsync(
        RepositoryIdentity identity,
        string caseId,
        CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(db, identity, caseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, caseId, "transition", now, ct))
            throw new UnauthorizedAccessException(
                "Transition assignment required.");

        var row = await db.Cases.AsNoTracking()
            .SingleAsync(c => c.Id == caseId, ct);

        var child = await db.People.AsNoTracking()
            .SingleAsync(p => p.Id == row.ChildId && p.Kind == "child", ct);

        var timezone = await db.Agencies.AsNoTracking()
            .Where(a => a.Id == identity.AgencyId)
            .Select(a => a.IanaTz)
            .SingleAsync(ct);

        var tasks = await db.Tasks.AsNoTracking()
            .Where(t => t.CaseId == caseId && t.Status == "open")
            .OrderBy(t => t.DueAt).ThenBy(t => t.Id)
            .Select(t => new ClosingTask(t.Id, t.Kind, t.OwnerId, t.DueAt))
            .ToArrayAsync(ct);

        var notification = await EvaluateNotificationAsync(
            db, identity, row, now, ct);
        var optOutVerified = notification.Reason == "written_opt_out";
        // The notice to the parent and its 30-day period. A written objection, like a verified opt-out, means the
        // district is never notified.
        var gate = await TransitionNotificationGateAsync(db, caseId, ct);
        var objected = gate == "written_objection";

        var common = new List<string>();
        if (row.Status != "open")
            common.Add("case_not_open");
        if (row.AssignedCoordinatorId != identity.ActorId)
            common.Add("assigned_coordinator_required");

        var planJson = await db.Database.SqlQuery<string>(
            $"""
            SELECT result_json::text AS "Value"
            FROM review_transition_action
            WHERE case_id = {caseId}
              AND operation = 'plan_transition'
            ORDER BY revision DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        var planBlockers = new List<string>(common);
        ClosingPlan plan;

        if (planJson is not null)
        {
            var recorded = JsonSerializer.Deserialize<
                ReviewTransitionResult>(planJson)
                ?? throw new InvalidOperationException(
                    "Invalid workflow history.");

            plan = new ClosingPlan(
                recorded.KnownAt,
                recorded.Schedule?.NotificationDeadline,
                recorded.Schedule?.CpseEligibility.Start,
                recorded.Schedule?.LateReferral);
        }
        else
        {
            TransitionSchedule? preview = null;

            if (child.BirthDate is not { } birthDate)
            {
                planBlockers.Add("birth_date_required");
            }
            else
            {
                var today = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(
                        now, TimeZoneInfo.FindSystemTimeZoneById(timezone))
                        .DateTime);

                try
                {
                    preview = TransitionRules.Schedule(
                        new CaseRecord(
                            row.Id, row.ChildId, row.EiNumber,
                            row.ReferralDate, row.AssignedCoordinatorId,
                            row.Status,
                            new RecordStamp(
                                row.AgencyId, row.CreatedAt, row.CreatedBy)),
                        birthDate, today,
                        await LoadStagePolicyAsync(
                            db, "transition", today, now, ct));
                }
                catch (Exception error) when (error is
                    InvalidOperationException or ArgumentException or
                    KeyNotFoundException or FormatException)
                {
                    planBlockers.Add("transition_policy_review_required");
                }
            }

            plan = new ClosingPlan(
                null,
                preview?.NotificationDeadline,
                preview?.CpseEligibility.Start,
                preview?.LateReferral);
        }

        var planned = plan.RecordedAt is not null;

        async Task<(DateTimeOffset? RecordedAt, ClosingEvidence[] Evidence)>
            Completion(string operation, string evidenceKind, string eventKind)
        {
            var recordedAt = await db.Database.SqlQuery<DateTimeOffset?>(
                $"""
                SELECT max(created_at) AS "Value"
                FROM case_completion_action
                WHERE case_id = {caseId}
                  AND operation = {operation}
                """).SingleAsync(ct);

            if (recordedAt is not null)
                return (recordedAt, []);

            var evidence = new List<ClosingEvidence>();

            foreach (var binding in await ReadCompletionEvidenceAsync(
                db, identity, caseId, evidenceKind, eventKind, null, now, ct))
            {
                var source = await db.Events.AsNoTracking()
                    .SingleAsync(e => e.Id == binding.EventId, ct);

                evidence.Add(new ClosingEvidence(
                    binding.EvidenceId,
                    source.BtEffectiveAt,
                    source.StKnownAt,
                    source.AuthorId,
                    EventMapping.ToDomain(source)
                        .ConfirmedFacts.FirstOrDefault()?.Text));
            }

            return (null, evidence
                .OrderByDescending(e => e.RegisteredAt).ToArray());
        }

        var notified = await Completion(
            "record_cpse_notification",
            "verified_cpse_notification",
            "cpse_notification_completed");

        var closed = await Completion(
            "close_ei", "verified_ei_closure", "ei_closure_approved");

        var notificationBlockers = new List<string>(common);
        if (!planned)
            notificationBlockers.Add("transition_plan_required");
        if (!notification.NotificationAllowed)
            notificationBlockers.Add(notification.Reason);
        else
        {
            if (gate is not null)
                notificationBlockers.Add(gate);
            if (notified.Evidence.Length == 0)
                notificationBlockers.Add("notification_evidence_required");
        }

        // The readiness function needs the child's birth date.
        var holds = child.BirthDate is null
            ? []
            : JsonSerializer.Deserialize<string[]>(
                await db.Database.SqlQuery<string>(
                    $"""
                    SELECT (eisc_read_transition_readiness(
                        {identity.ActorId},{caseId},NULL)->'holds')::text
                        AS "Value"
                    """).SingleAsync(ct)) ?? [];

        var closureBlockers = new List<string>(common);
        if (!planned)
            closureBlockers.Add("transition_plan_required");
        if (!optOutVerified && !objected)
        {
            if (!notification.NotificationAllowed)
                closureBlockers.Add(notification.Reason);
            else if (notified.RecordedAt is null)
                closureBlockers.Add("notification_required");
            else if (!await HasCurrentNotificationAsync(db, caseId, ct))
                closureBlockers.Add("notification_review_required");
        }
        if (tasks.Any(t => !((optOutVerified || objected) && t.Kind == "cpse_notification")))
            closureBlockers.Add("open_tasks");
        if (holds.Length != 0)
            closureBlockers.Add("readiness_holds");
        if (closed.Evidence.Length == 0)
            closureBlockers.Add("closure_evidence_required");
        // The closing reason, a signed form for a withdrawal, and the official exit, from the closing facts.
        if (await ClosingGateAsync(db, caseId, ct) is { } closingGate)
            closureBlockers.Add(closingGate);

        ClosingStep Step(string operation, DateTimeOffset? recordedAt,
            List<string> blockers, ClosingEvidence[] evidence) =>
            new(operation, recordedAt,
                recordedAt is null ? blockers.ToArray() : [], evidence);

        var result = new CaseClosingSnapshot(
            caseId,
            child.VerifiedIdentity ? child.DisplayName : null,
            row.Status,
            timezone,
            now,
            optOutVerified,
            plan,
            tasks,
            holds,
            [
                Step("plan_transition", plan.RecordedAt, planBlockers, []),
                Step("record_cpse_notification", notified.RecordedAt,
                    notificationBlockers, notified.Evidence),
                Step("close_ei", closed.RecordedAt,
                    closureBlockers, closed.Evidence)
            ]);

        AddAudit(
            db, identity, "read_case_closing", "case", caseId,
            Hash(result), now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
