using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StaffingActionCommand(
    string CaseId,
    string ServiceId,
    string Operation,
    string EvidenceEventId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record StaffingActionResult(
    string CaseId,
    string ServiceId,
    int Revision,
    string Operation,
    string State,
    string? ProviderId,
    string EvidenceEventId,
    DateTimeOffset KnownAt);

public sealed record StaffingHistoryState(
    StaffingActionResult? Latest,
    bool RequiresReview);

public sealed partial class ScopedEventRepository
{
    private static async Task<StaffingHistoryState>
        ReadStaffingHistoryAsync(
            EiscDbContext db,
            string caseId,
            string serviceId,
            CancellationToken ct)
    {
        var json = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT result_json::text AS "Value"
                FROM staffing_action
                WHERE case_id = {caseId}
                  AND service_id = {serviceId}
                ORDER BY revision DESC
                LIMIT 1
                """)
            .SingleOrDefaultAsync(ct);

        var latest = json is null
            ? null
            : JsonSerializer.Deserialize<
                StaffingActionResult>(json)
                ?? throw new InvalidOperationException(
                    "Invalid staffing history.");

        var requiresReview = await db.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM staffing_action s
                    JOIN event e
                      ON e.agency_id = s.agency_id
                     AND e.case_id = s.case_id
                     AND e.prev_event_id =
                         s.evidence_event_id
                    WHERE s.case_id = {caseId}
                      AND s.service_id = {serviceId}
                ) AS "Value"
                """)
            .SingleAsync(ct);

        return new StaffingHistoryState(
            latest, requiresReview);
    }

    public async Task<StaffingActionResult>
        ExecuteStaffingActionAsync(
            RepositoryIdentity identity,
            StaffingActionCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.ServiceId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.EvidenceEventId);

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
                "Invalid staffing request identity.");

        var requiredKind = command.Operation switch
        {
            "open_search" =>
                "staffing_search_requested",

            "record_offer" =>
                "staffing_offer_reported",

            "record_family_choice" =>
                "staffing_family_choice_reported",

            "open_replacement_search" =>
                "staffing_replacement_requested",

            _ => throw new ArgumentException(
                "Unknown staffing operation.")
        };

        await using var db = Open(identity);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                "staffing", now, ct))
            throw new UnauthorizedAccessException(
                "Explicit staffing assignment required.");

        var service = await db.Services
            .AsNoTracking()
            .SingleOrDefaultAsync(
                s => s.Id == command.ServiceId &&
                     s.CaseId == command.CaseId,
                ct);

        if (service is null ||
            service.Discipline == "service_coordination")
            throw new UnauthorizedAccessException(
                "Staffing service access denied.");

        var receiptId = Hash(new
        {
            Operation = "staffing_action_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            command
        });

        var previousHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM staffing_action
                WHERE id = {receiptId}
                """)
            .SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting staffing request.");

            var json = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM staffing_action
                    WHERE id = {receiptId}
                    """)
                .SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<
                    StaffingActionResult>(json)
                ?? throw new InvalidOperationException(
                    "Invalid staffing receipt.");

            AddAudit(
                db,
                identity,
                "staffing_action_replay",
                "service",
                command.ServiceId,
                requestHash,
                now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        var history = await ReadStaffingHistoryAsync(
            db, command.CaseId, command.ServiceId, ct);

        var previous = history.Latest;

        if (history.RequiresReview)
            throw new InvalidOperationException(
                "Staffing history requires correction review.");

        if ((previous?.Revision ?? 0) != expected)
            throw new InvalidOperationException(
                "Expected staffing revision mismatch.");

        // This workflow concerns staffing before a
        // confirmed first visit. It does not discharge
        // or replace a provider already delivering care.
        var confirmedVisit = await db.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM event v
                    WHERE v.case_id = {command.CaseId}
                      AND v.kind = 'first_visit'
                      AND v.st_known_at <= {now}
                      AND (
                          v.id =
                              {service.FirstVisitEvidenceEventId ?? ""}
                          OR EXISTS (
                              SELECT 1
                              FROM task_close_receipt r
                              JOIN task t
                                ON t.agency_id = r.agency_id
                               AND t.id = r.task_id
                              WHERE r.agency_id =
                                  v.agency_id
                                AND r.event_id = v.id
                                AND t.case_id = v.case_id
                                AND t.service_id =
                                    {command.ServiceId}
                                AND t.kind =
                                    'confirm_first_visit'
                          )
                      )
                      AND NOT EXISTS (
                          SELECT 1 FROM event successor
                          WHERE successor.agency_id =
                              v.agency_id
                            AND successor.case_id =
                                v.case_id
                            AND successor.prev_event_id =
                                v.id
                      )
                ) AS "Value"
                """).SingleAsync(ct);

        if (confirmedVisit)
            throw new InvalidOperationException(
                "Service already has a confirmed first visit.");

        var evidence = await db.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(
                e => e.Id == command.EvidenceEventId &&
                     e.CaseId == command.CaseId &&
                     e.AuthorId == identity.ActorId,
                ct);

        if (evidence is null ||
            evidence.Kind != requiredKind ||
            evidence.BtEffectiveAt > now ||
            evidence.StKnownAt > now)
            throw new InvalidOperationException(
                "Matching current staffing event required.");

        if (await db.Events.AnyAsync(
                e => e.CaseId == command.CaseId &&
                     e.PrevEventId == evidence.Id,
                ct))
            throw new InvalidOperationException(
                "Staffing event has been superseded.");

        if (await db.Database.SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1 FROM staffing_action
                    WHERE evidence_event_id = {evidence.Id}
                ) AS "Value"
                """).SingleAsync(ct))
            throw new InvalidOperationException(
                "Staffing event already consumed.");

        if (previous is not null)
        {
            var priorEvent = await db.Events
                .AsNoTracking()
                .SingleAsync(
                    e => e.Id ==
                        previous.EvidenceEventId,
                    ct);

            if (evidence.StKnownAt <= priorEvent.StKnownAt ||
                evidence.BtEffectiveAt <
                    priorEvent.BtEffectiveAt)
                throw new InvalidOperationException(
                    "Staffing evidence order is invalid.");
        }

        var facts =
            EventMapping.ToDomain(evidence).ConfirmedFacts;

        if (!facts.Any(f =>
                f.Id == "service:" + command.ServiceId))
            throw new InvalidOperationException(
                "Explicit service evidence required.");

        string state;
        string? providerId = null;

        switch (command.Operation)
        {
            case "open_search":
                if (previous is not null)
                    throw new InvalidOperationException(
                        "Staffing search already exists.");

                state = "searching";
                break;

            case "record_offer":
                if (previous?.State is not (
                    "searching" or
                    "replacement_searching" or
                    "offer_reported"))
                    throw new InvalidOperationException(
                        "Open search required.");

                providerId = evidence.ParticipantId;

                if (providerId is null ||
                    !await db.People.AsNoTracking()
                        .AnyAsync(
                            p => p.Id == providerId &&
                                 p.Kind == "staff" &&
                                 p.VerifiedIdentity,
                            ct) ||
                    !facts.Any(f =>
                        f.Id == "provider:" + providerId))
                    throw new InvalidOperationException(
                        "Reported provider binding required.");

                state = "offer_reported";
                break;

            case "record_family_choice":
                if (previous?.State != "offer_reported" ||
                    previous.ProviderId is null)
                    throw new InvalidOperationException(
                        "Current reported offer required.");

                providerId = previous.ProviderId;

                if (evidence.ParticipantId is null ||
                    !await db.People.AsNoTracking()
                        .AnyAsync(
                            p => p.Id ==
                                evidence.ParticipantId &&
                                p.Kind == "parent" &&
                                p.VerifiedIdentity,
                            ct) ||
                    !facts.Any(f =>
                        f.Id == "provider:" + providerId &&
                        f.AttributedTo == "parent"))
                    throw new InvalidOperationException(
                        "Reported family choice binding required.");

                var accepted = facts.Any(f =>
                    f.Id == "choice:accept" &&
                    f.AttributedTo == "parent");

                var declined = facts.Any(f =>
                    f.Id == "choice:decline" &&
                    f.AttributedTo == "parent");

                if (accepted == declined)
                    throw new InvalidOperationException(
                        "One unambiguous reported choice required.");

                state = accepted
                    ? "choice_reported"
                    : "offer_declined";

                break;

            case "open_replacement_search":
                if (previous?.State is not (
                    "offer_reported" or
                    "choice_reported" or
                    "offer_declined"))
                    throw new InvalidOperationException(
                        "Prior offer or choice required.");

                if (!facts.Any(f =>
                        f.Id == "replacement_required" &&
                        (f.AttributedTo == identity.ActorId ||
                         f.AttributedTo == "osc")))
                    throw new InvalidOperationException(
                        "Replacement reason required.");

                state = "replacement_searching";
                break;

            default:
                throw new ArgumentException(
                    "Unsupported staffing operation.");
        }

        // These are reported operational facts only.
        // No signed consent, provider credential,
        // assignment, visit or financial approval is created.
        var result = new StaffingActionResult(
            command.CaseId,
            command.ServiceId,
            checked(expected + 1),
            command.Operation,
            state,
            providerId,
            evidence.Id,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO staffing_action (
                agency_id,id,case_id,service_id,
                revision,operation,state,provider_id,
                evidence_event_id,actor_id,
                request_hash,result_json,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{command.ServiceId},
                {result.Revision},{command.Operation},
                {state},NULLIF({providerId ?? ""},''),
                {evidence.Id},{identity.ActorId},
                {requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """,
            ct);

        AddAudit(
            db,
            identity,
            "record_staffing_action",
            "service",
            command.ServiceId,
            requestHash,
            now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}