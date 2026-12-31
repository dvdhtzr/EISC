using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

public sealed record EvaluationDelayWarning(
    string Reason,
    DateOnly? PacketDueDate,
    bool FollowupAssignable = false);

public sealed record PaponeSigningReviewProjection(
    string EventId, string ReviewId, int Version, string Decision,
    DateTimeOffset ReviewedAt, string ReviewerId, string? SignerId,
    DateTimeOffset? SignedAt, string? SigningSystem, string? PolicyId,
    int? PolicyVersion, string Status);

public sealed record CoordinatorCaseSnapshot(
    string CaseId,
    string? ChildName,
    DateOnly ReferralDate,
    string Status,
    string TimeZone,
    string[] Scopes,
    DateTimeOffset KnownAt,
    CaseHistoryResult History,
    EvaluationDelayWarning? EvaluationDelay,
    EI.Domain.CaseEvent[] PaponeHistory,
    PaponeSigningReviewProjection[] PaponeSigningReviews,
    IntakeActivityItem[]? IntakeActivity = null,
    IntakeCompletionItem[]? IntakeCompletion = null,
    ReferralRoutingProjection? ReferralRouting = null,
    IReadOnlyDictionary<string, string>? Commitments = null,
    string? PlanAddress = null,
    string? AssignmentCheck = null,
    JsonElement? Facts = null);

public sealed partial class ScopedEventRepository
{
    public async Task<CoordinatorCaseSnapshot>
        ReadCoordinatorCaseAsync(
            RepositoryIdentity identity,
            string caseId,
            CancellationToken ct = default)
    {
        await using var db = Open(identity);

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        // Reuse the accepted historical projection,
        // including current case assignment, task ownership
        // and separate document access authorization.
        var history = await ReadCaseHistoryCoreAsync(
            db, identity, caseId, now, now, ct);

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(c => c.Id == caseId, ct);

        var childName = await db.People
            .AsNoTracking()
            .Where(p =>
                p.Id == row.ChildId
                && p.Kind == "child"
                && p.VerifiedIdentity)
            .Select(p => p.DisplayName)
            .SingleOrDefaultAsync(ct);

        var timezone = await db.Agencies
            .AsNoTracking()
            .Where(a => a.Id == identity.AgencyId)
            .Select(a => a.IanaTz)
            .SingleAsync(ct);

        var scopes = await db.Assignments
            .AsNoTracking()
            .Where(a =>
                a.CaseId == caseId
                && a.AgencyUserId == identity.ActorId
                && a.Role == "coordinator"
                && a.Start <= now
                && (a.End == null || a.End > now))
            .Select(a => a.Scope)
            .Distinct()
            .OrderBy(scope => scope)
            .ToArrayAsync(ct);

        EvaluationDelayWarning? evaluationDelay = null;

        // A clinical document is not disclosed merely because
        // the coordinator receives a workflow delay warning.
        if (row.Status == "open" &&
            scopes.Contains("evaluation"))
        {
            var healthSources = await ReadStageEvidenceAsync(
                db,identity,caseId,"signed_health_evidence",
                now,null,ct);

            if (healthSources.Length != 1)
            {
                var deadline = await ReadEvaluationPacketDeadlineAsync(
                    db,row,now,ct);

                evaluationDelay = new EvaluationDelayWarning(
                    healthSources.Length == 0
                        ? "missing_signed_health_evidence"
                        : "health_evidence_review_required",
                    deadline?.Due,
                    deadline is not null &&
                    row.AssignedCoordinatorId == identity.ActorId &&
                    !await db.Tasks.AnyAsync(t => t.CaseId == caseId &&
                        t.Kind == "obtain_signed_health_evidence", ct));
            }
        }

        // Current authorization was established by ReadCaseHistoryCoreAsync.
        // Preserve superseded structured note versions for review, not export.
        var priorNotes = await db.Events.AsNoTracking().Where(e =>
            e.CaseId == caseId && e.PaponeJson != null && e.StKnownAt <= now &&
            db.Events.Any(s => s.CaseId == caseId && s.PrevEventId == e.Id &&
                s.StKnownAt <= now))
            .OrderByDescending(e => e.StKnownAt).ToArrayAsync(ct);

        string signingJson;
        try
        {
            signingJson = await db.Database.SqlQuery<string>($"""
                SELECT eisc_papone_signing_projection({caseId},{identity.ActorId})::text AS "Value"
                """).SingleAsync(ct);
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            throw new UnauthorizedAccessException("Signing metadata access denied.");
        }
        var signingReviews = JsonSerializer.Deserialize<PaponeSigningReviewProjection[]>(
            signingJson,new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Invalid signing review metadata.");
        var visibleNoteIds = history.Events.Where(e => e.Papone is not null).Select(e => e.Id)
            .Concat(priorNotes.Select(e => e.Id)).ToHashSet(StringComparer.Ordinal);
        signingReviews = signingReviews.Where(r => visibleNoteIds.Contains(r.EventId)).ToArray();

        var intakeActivity = scopes.Contains("intake")
            ? await ReadIntakeActivityAsync(db, caseId, row.ReferralDate,
                TimeZoneInfo.FindSystemTimeZoneById(timezone), now, ct)
            : null;

        var intakeCompletion = intakeActivity is null ? null :
            await ReadIntakeCompletionAsync(db, identity, history, intakeActivity, ct);

        var referralRouting = await ReadReferralRoutingAsync(db,identity,row,now,ct);

        // Whether the current address is still the one at the latest plan signing.
        var planAddress = await db.Database.SqlQuery<string?>($"""
            SELECT eisc_family_plan_status({identity.ActorId},{caseId}) AS "Value"
            """).SingleAsync(ct);
        var assignmentCheck = await db.Database.SqlQuery<string?>($"""
            SELECT eisc_assignment_check_status({identity.ActorId},{caseId}) AS "Value"
            """).SingleAsync(ct);

        // What the coordinator checks before a call, each fact with who verified or reported it.
        var known = await db.Database.SqlQuery<string?>($"""
            SELECT eisc_call_facts({identity.ActorId},{caseId})::text AS "Value"
            """).SingleAsync(ct);
        JsonElement? facts = known is null ? null : JsonSerializer.Deserialize<JsonElement>(known);

        var agreed = await ReadCommitmentsAsync(
            db, history.Tasks.Select(t => t.DeadlineBasis), ct);

        // By task. The task projection itself is a versioned tool contract.
        var commitments = history.Tasks
            .Where(t => agreed.ContainsKey(t.DeadlineBasis))
            .ToDictionary(t => t.Id, t => agreed[t.DeadlineBasis],
                StringComparer.Ordinal);

        AddAudit(
            db,
            identity,
            "coordinator_workspace_read",
            "case",
            caseId,
            Hash(new
            {
                caseId,
                knownAt = now,
                evaluationDelay,
                signingReviews,
                intakeActivity,
                intakeCompletion,
                referralRouting,
                planAddress,
                assignmentCheck,
                facts
            }),
            now);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new CoordinatorCaseSnapshot(
            row.Id,
            childName,
            row.ReferralDate,
            row.Status,
            timezone,
            scopes,
            now,
            history,
            evaluationDelay,
            priorNotes.Select(EventMapping.ToDomain).ToArray(),
            signingReviews,
            intakeActivity, intakeCompletion, referralRouting, commitments, planAddress, assignmentCheck, facts);
    }
}
