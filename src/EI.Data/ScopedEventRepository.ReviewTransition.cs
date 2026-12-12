using System.Globalization;
using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record ReviewTransitionCommand(
    string CaseId,
    string Operation,
    string? ServiceId,
    string? EvidenceId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record ReviewTransitionResult(
    string CaseId,
    string Operation,
    string State,
    int Revision,
    string? ServiceId,
    string? EvidenceId,
    string? AuthorizationId,
    int? AuthorizationVersion,
    int? AuthorizationUnits,
    string? RequestedFrequency,
    bool AuthorizationChanged,
    TransitionSchedule? Schedule,
    TransitionDecision? Notification,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    public async Task<ReviewTransitionResult>
        ExecuteReviewTransitionAsync(
            RepositoryIdentity identity,
            ReviewTransitionCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200 ||
            !int.TryParse(
                command.ExpectedVersion,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var expected) ||
            expected < 0)
            throw new ArgumentException(
                "Invalid workflow request identity.");

        var review = command.Operation is
            "record_change_request" or "route_to_eiod";

        if (!review &&
            command.Operation != "plan_transition")
            throw new ArgumentException(
                "Unknown workflow operation.");

        if (review)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                command.ServiceId);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                command.EvidenceId);
        }
        else if (command.ServiceId is not null ||
                 command.EvidenceId is not null)
        {
            throw new ArgumentException(
                "Transition planning is case-scoped.");
        }

        var scope = review ? "review" : "transition";
        var stream = review
            ? "review:" + command.ServiceId
            : "transition";

        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                scope, now, ct))
            throw new UnauthorizedAccessException(
                "Explicit workflow assignment required.");

        var receiptId = Hash(new
        {
            Operation = "review_transition_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity, command });

        var previousHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM review_transition_action
                WHERE id = {receiptId}
                """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting workflow request.");

            var json = await db.Database.SqlQuery<string>(
                $"""
                SELECT result_json::text AS "Value"
                FROM review_transition_action
                WHERE id = {receiptId}
                """).SingleAsync(ct);

            var retained = JsonSerializer.Deserialize<
                ReviewTransitionResult>(json)
                ?? throw new InvalidOperationException(
                    "Invalid retained workflow result.");

            AddAudit(
                db, identity,
                "review_transition_replay",
                "case", command.CaseId,
                requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        var priorJson = await db.Database.SqlQuery<string>(
            $"""
            SELECT result_json::text AS "Value"
            FROM review_transition_action
            WHERE case_id = {command.CaseId}
              AND stream_id = {stream}
            ORDER BY revision DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        var prior = priorJson is null
            ? null
            : JsonSerializer.Deserialize<
                ReviewTransitionResult>(priorJson)
                ?? throw new InvalidOperationException(
                    "Invalid workflow history.");

        if ((prior?.Revision ?? 0) != expected)
            throw new InvalidOperationException(
                "Expected workflow revision mismatch.");

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(
                c => c.Id == command.CaseId,
                ct);

        if (row.Status != "open" ||
            row.AssignedCoordinatorId != identity.ActorId)
            throw new UnauthorizedAccessException(
                "Open assigned case required.");

        var record = new CaseRecord(
            row.Id, row.ChildId, row.EiNumber,
            row.ReferralDate, row.AssignedCoordinatorId,
            row.Status,
            new RecordStamp(
                row.AgencyId, row.CreatedAt, row.CreatedBy));

        var agency = await db.Agencies
            .AsNoTracking()
            .SingleAsync(ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now, zone).DateTime);

        string state;
        string? authorizationId = null;
        int? authorizationVersion = null;
        int? authorizationUnits = null;
        string? requestedFrequency = null;
        TransitionSchedule? schedule = null;
        TransitionDecision? notification = null;

        if (review)
        {
            if (command.Operation == "record_change_request" &&
                prior is not null)
                throw new InvalidOperationException(
                    "Existing change request requires review.");

            if (command.Operation == "route_to_eiod" &&
                (prior?.Operation != "record_change_request" ||
                 prior.EvidenceId != command.EvidenceId))
                throw new InvalidOperationException(
                    "Matching recorded change request required.");

            var service = await db.Services
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    s => s.CaseId == command.CaseId &&
                         s.Id == command.ServiceId,
                    ct);

            if (service is null ||
                service.AuthorizationId is null ||
                service.AuthorizationVersion is null ||
                service.Discipline == "service_coordination")
                throw new InvalidOperationException(
                    "Authorized service required.");

            var auth = await db.Authorizations
                .AsNoTracking()
                .SingleAsync(
                    a => a.Id == service.AuthorizationId &&
                         a.Version ==
                             service.AuthorizationVersion &&
                         a.ServiceId == service.Id,
                    ct);

            // Verification is independently registered,
            // with explicit case and service provenance.
            var eventId = await db.Database.SqlQuery<string>(
                $"""
                SELECT e.event_id AS "Value"
                FROM case_stage_evidence e
                JOIN blob b
                  ON b.agency_id = e.agency_id
                 AND b.id = e.blob_id
                JOIN event v
                  ON v.agency_id = e.agency_id
                 AND v.case_id = e.case_id
                 AND v.id = e.event_id
                 AND v.source_blob_id = e.blob_id
                JOIN user_account u
                  ON u.agency_id = e.agency_id
                 AND u.id = e.reviewer_id
                WHERE e.id = {command.EvidenceId!}
                  AND e.case_id = {command.CaseId}
                  AND e.service_id = {service.Id}
                  AND e.kind = 'verified_change_request'
                  AND v.kind = 'parent_signed_change'
                  AND e.created_at <= {now}
                  AND b.bucket = 'originals'
                  AND b.superseded_at IS NULL
                  AND u.id <> {identity.ActorId}
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND 'supervisor' = ANY(u.roles)
                  AND EXISTS (
                      SELECT 1 FROM assignment a
                      WHERE a.agency_id = e.agency_id
                        AND a.case_id = e.case_id
                        AND a.agency_user_id = u.id
                        AND a.role = 'supervisor'
                        AND a.scope = 'documents_review'
                        AND a."start" <= {now}
                        AND (
                            a."end" IS NULL OR
                            a."end" > {now})
                  )
                """).SingleOrDefaultAsync(ct);

            if (eventId is null)
                throw new InvalidOperationException(
                    "Independent signed change evidence required.");

            var evidence = await db.Events
                .AsNoTracking()
                .SingleAsync(e => e.Id == eventId, ct);

            if (evidence.StKnownAt > now ||
                evidence.BtEffectiveAt > now ||
                evidence.ParticipantId is null ||
                evidence.SourceBlobId is null ||
                await db.Events.AnyAsync(
                    e => e.CaseId == command.CaseId &&
                         e.PrevEventId == eventId, ct))
                throw new InvalidOperationException(
                    "Current signed change evidence required.");

            var signer = await db.People
                .AsNoTracking()
                .AnyAsync(
                    p => p.Id == evidence.ParticipantId &&
                         p.Kind == "parent" &&
                         p.VerifiedIdentity,
                    ct);

            var facts =
                EventMapping.ToDomain(evidence).ConfirmedFacts;

            var frequency = facts.SingleOrDefault(
                f => f.Id == "requested_frequency" &&
                     f.AttributedTo == "parent");

            if (!signer || frequency is null ||
                !facts.Any(f => f.Id == "service:" + service.Id) ||
                !facts.Any(f => f.Id ==
                    $"authorization:{auth.Id}:{auth.Version}"))
                throw new InvalidOperationException(
                    "Exact signed authorization request required.");

            var current = new AuthorizationRecord(
                auth.Id,
                auth.ServiceId,
                new DateWindow(
                    auth.StartDate, auth.EndDate),
                auth.BalanceUnits,
                auth.Version,
                new RecordStamp(
                    auth.AgencyId,
                    auth.CreatedAt,
                    auth.CreatedBy));

            // These verification assertions originate from
            // the trusted registration, not the HTTP body.
            var request = new ParentSignedChange(
                identity.AgencyId,
                service.Id,
                auth.Id,
                auth.Version,
                evidence.BtEffectiveAt,
                evidence.ParticipantId,
                evidence.SourceBlobId,
                frequency.Text,
                true,
                true);

            var decision = AuthorizationRules.Evaluate(
                current, request, null, today, now);

            if (decision.ChangeEffective ||
                decision.Reason != "awaiting_approved_change")
                throw new InvalidOperationException(
                    "Change request is not ready for routing.");

            authorizationId = auth.Id;
            authorizationVersion = auth.Version;
            authorizationUnits = auth.BalanceUnits;
            requestedFrequency = frequency.Text;

            if (prior is not null &&
                (prior.AuthorizationId != authorizationId ||
                 prior.AuthorizationVersion != authorizationVersion))
                throw new InvalidOperationException(
                    "Authorization lineage changed before routing.");

            state = command.Operation == "record_change_request"
                ? "awaiting_approved_change"
                : "pending_eiod_review";
        }
        else
        {
            if (prior is not null)
                throw new InvalidOperationException(
                    "Transition plan already established.");

            var child = await db.People
                .AsNoTracking()
                .SingleAsync(
                    p => p.Id == record.ChildId &&
                         p.Kind == "child",
                    ct);

            if (child.BirthDate is not { } birthDate)
                throw new InvalidOperationException(
                    "Child birth date required.");

            var policy = await LoadStagePolicyAsync(
                db, "transition", today, now, ct);

            schedule = TransitionRules.Schedule(
                record, birthDate, today, policy);

            var entries = await db.Events
                .AsNoTracking()
                .Where(e =>
                    e.CaseId == record.Id &&
                    e.Kind == "written_opt_out" &&
                    e.StKnownAt <= now)
                .OrderBy(e => e.Id)
                .ToListAsync(ct);

            var optOuts = new List<WrittenOptOut>();

            foreach (var entry in entries)
            {
                var verified = await ReadStageEvidenceAsync(
                    db, identity, record.Id,
                    "written_opt_out", now, entry.Id, ct);

                optOuts.Add(new WrittenOptOut(
                    identity.AgencyId,
                    record.Id,
                    entry.BtEffectiveAt,
                    entry.SourceBlobId,
                    entry.SourceBlobId is { } blob &&
                    verified.Contains(
                        blob, StringComparer.Ordinal)));
            }

            var tasks = await db.Tasks
                .AsNoTracking()
                .Where(t =>
                    t.CaseId == record.Id &&
                    t.OwnerId == identity.ActorId &&
                    t.Status == "open" &&
                    (t.Kind == "cpse_notification" ||
                     t.Kind == "transition_family_planning"))
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            notification = TransitionRules.EvaluateNotification(
                record, now, optOuts,
                tasks.Select(t => new TransitionWork(
                    t.Id,
                    t.Kind == "cpse_notification"
                        ? TransitionWorkKind.CpseNotification
                        : TransitionWorkKind.FamilyPlanning)));

            state = notification.NotificationAllowed
                ? "planned"
                : "planned_notification_blocked";
        }

        var result = new ReviewTransitionResult(
            command.CaseId,
            command.Operation,
            state,
            checked(expected + 1),
            command.ServiceId,
            command.EvidenceId,
            authorizationId,
            authorizationVersion,
            authorizationUnits,
            requestedFrequency,
            false,
            schedule,
            notification,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO review_transition_action (
                agency_id,id,case_id,stream_id,service_id,
                operation,revision,evidence_id,actor_id,
                request_hash,result_json,created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{stream},
                NULLIF({command.ServiceId ?? ""},''),
                {command.Operation},{result.Revision},
                NULLIF({command.EvidenceId ?? ""},''),
                {identity.ActorId},{requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """,
            ct);

        AddAudit(
            db, identity,
            "record_review_transition_action",
            "case", command.CaseId,
            requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}