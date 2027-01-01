using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record CompletionCommand(
    string CaseId,
    string Operation,
    string EvidenceId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record CompletionResult(
    string CaseId,
    string Operation,
    string State,
    string EvidenceId,
    string EventId,
    string? ServiceId,
    string? PlanId,
    int? PlanVersion,
    string? AuthorizationId,
    int? AuthorizationVersion,
    DateOnly BusinessDate,
    int Version,
    DateTimeOffset KnownAt);

public sealed record ClosureHistoryCommand(
    string CaseId,
    DateTimeOffset AsOf);

public sealed record ClosureHistoryResult(
    string CaseId,
    string Status,
    DateTimeOffset AsOf,
    DateTimeOffset? ClosedAt,
    bool ClosureRequiresReview);

public sealed record TransitionReadinessResult(
    string CaseId,
    string TransitionId,
    string Json);

public sealed partial class ScopedEventRepository
{
    private sealed record CompletionBinding(
        string EvidenceId,
        string EventId,
        string? ServiceId);

    public async Task<CompletionResult> CompleteCaseActionAsync(
        RepositoryIdentity identity,
        CompletionCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.EvidenceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Invalid completion key.");

        var (scope, evidenceKind, eventKind) =
            command.Operation switch
            {
                "link_prior_visit" =>
                    ("review",
                     "verified_prior_visit",
                     "therapy_visit"),

                "record_cpse_notification" =>
                    ("transition",
                     "verified_cpse_notification",
                     "cpse_notification_completed"),

                "record_packet_transfer" =>
                    ("transition",
                     "verified_packet_transfer",
                     "cpse_packet_transferred"),

                "close_ei" =>
                    ("transition",
                     "verified_ei_closure",
                     "ei_closure_approved"),

                _ => throw new ArgumentException(
                    "Unknown completion operation.")
            };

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
                "Explicit completion scope required.");

        var receiptId = Hash(new
        {
            Operation = "case_completion_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity, command });

        var previous = await db.Database.SqlQuery<string>(
            $"""
            SELECT request_hash AS "Value"
            FROM case_completion_action
            WHERE id = {receiptId}
            """).SingleOrDefaultAsync(ct);

        if (previous is not null)
        {
            if (previous != requestHash)
                throw new InvalidOperationException(
                    "Conflicting completion request.");

            var retainedJson =
                await db.Database.SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM case_completion_action
                    WHERE id = {receiptId}
                    """).SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<CompletionResult>(
                    retainedJson)
                ?? throw new InvalidOperationException(
                    "Invalid completion receipt.");

            AddAudit(
                db, identity,
                "case_completion_replay",
                "case", command.CaseId,
                requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        if (command.ExpectedVersion != "0")
            throw new InvalidOperationException(
                "Initial completion requires version zero.");

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(
                c => c.Id == command.CaseId, ct);

        if (row.AssignedCoordinatorId != identity.ActorId)
            throw new UnauthorizedAccessException(
                "Assigned coordinator required.");

        if (scope == "transition" &&
            row.Status != "open")
            throw new InvalidOperationException(
                "Case is not open.");

        var binding = (await ReadCompletionEvidenceAsync(
                db, identity, command.CaseId,
                evidenceKind, eventKind,
                command.EvidenceId, now, ct))
            .SingleOrDefault()
            ?? throw new InvalidOperationException(
                "Exact independent evidence required.");

        var evidence = await db.Events
            .AsNoTracking()
            .SingleAsync(
                e => e.Id == binding.EventId &&
                     e.CaseId == command.CaseId,
                ct);

        var facts =
            EventMapping.ToDomain(evidence).ConfirmedFacts;

        var agency = await db.Agencies
            .AsNoTracking()
            .SingleAsync(ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var day = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(
                evidence.BtEffectiveAt, zone).DateTime);

        string? planId = null;
        int? planVersion = null;
        string? authorizationId = null;
        int? authorizationVersion = null;

        string state;
        string stream;

        if (command.Operation == "link_prior_visit")
        {
            if (binding.ServiceId is null ||
                evidence.StartTs is null ||
                evidence.EndTs is null ||
                evidence.EndTs <= evidence.StartTs ||
                evidence.EndTs > now)
                throw new InvalidOperationException(
                    "Actual historical visit interval required.");

            var service = await db.Services
                .AsNoTracking()
                .SingleAsync(
                    s => s.Id == binding.ServiceId &&
                         s.CaseId == command.CaseId,
                    ct);

            if (service.Discipline == "service_coordination" ||
                service.AuthorizationId is null ||
                service.AuthorizationVersion is null ||
                !facts.Any(f =>
                    f.Id == "service:" + service.Id))
                throw new InvalidOperationException(
                    "Exact historical therapy service required.");

            var visitDay = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(
                    evidence.StartTs.Value, zone).DateTime);

            if (visitDay != day)
                throw new InvalidOperationException(
                    "Visit business-date mismatch.");

            var plan = await db.Plans
                .AsNoTracking()
                .SingleAsync(
                    p => p.Id == service.PlanId &&
                         p.Version == service.PlanVersion &&
                         p.CaseId == command.CaseId,
                    ct);

            var authorization = await db.Authorizations
                .AsNoTracking()
                .SingleAsync(
                    a => a.Id == service.AuthorizationId &&
                         a.Version ==
                             service.AuthorizationVersion &&
                         a.ServiceId == service.Id,
                    ct);

            if (day < plan.EffectiveFrom ||
                (plan.EffectiveTo is { } end &&
                 day > end) ||
                day < authorization.StartDate ||
                day > authorization.EndDate ||
                !facts.Any(f =>
                    f.Id ==
                    $"plan:{plan.Id}:{plan.Version}") ||
                !facts.Any(f =>
                    f.Id ==
                    $"authorization:{authorization.Id}:{authorization.Version}"))
                throw new InvalidOperationException(
                    "Original plan and authorization binding required.");

            if (await db.Database.SqlQuery<bool>(
                    $"""
                    SELECT EXISTS (
                        SELECT 1
                        FROM authorization_change_approval a
                        JOIN authorization_change_receipt r
                          ON r.agency_id = a.agency_id
                         AND r.approval_id = a.id
                        WHERE a.case_id = {command.CaseId}
                          AND a.service_id = {service.Id}
                          AND a.authorization_id =
                              {authorization.Id}
                          AND a.original_version =
                              {authorization.Version}
                          AND a.effective_on <= {day}
                          AND r.created_at <= {now}
                    ) AS "Value"
                    """).SingleAsync(ct))
                throw new InvalidOperationException(
                    "Visit requires replacement-version review.");

            planId = plan.Id;
            planVersion = plan.Version;
            authorizationId = authorization.Id;
            authorizationVersion = authorization.Version;

            stream = "visit:" + evidence.Id;
            state = "prior_visit_linked";
        }
        else
        {
            if (!await db.Database.SqlQuery<bool>(
                    $"""
                    SELECT EXISTS (
                        SELECT 1
                        FROM review_transition_action
                        WHERE case_id = {command.CaseId}
                          AND operation = 'plan_transition'
                    ) AS "Value"
                    """).SingleAsync(ct))
                throw new InvalidOperationException(
                    "Established transition plan required.");

            var notification = await EvaluateNotificationAsync(
                db, identity, row, now, ct);

            if (command.Operation ==
                "record_cpse_notification")
            {
                if (!notification.NotificationAllowed)
                    throw new InvalidOperationException(
                        "Current opt-out prevents notification.");

                if (await TransitionNotificationGateAsync(
                        db, command.CaseId, ct) is { } gate)
                    throw new InvalidOperationException(
                        "Notification refused: " + gate);

                if (!facts.Any(f =>
                    f.Id == "recipient:cpse"))
                    throw new InvalidOperationException(
                        "CPSE recipient evidence required.");

                stream = command.Operation;
                state = "notification_recorded";
            }
            else if (command.Operation ==
                     "record_packet_transfer")
            {
                // Conservative initial disclosure boundary:
                // only explicitly consented summary fields
                // to the named CPSE recipient are supported.
                if (!notification.NotificationAllowed ||
                    binding.ServiceId is null ||
                    evidence.Channel != "written" ||
                    !facts.Any(f =>
                        f.Id == "recipient:cpse") ||
                    !facts.Any(f =>
                        f.Id == "field:transition_summary") ||
                    facts.Count(f =>
                        f.Id.StartsWith(
                            "field:",
                            StringComparison.Ordinal)) != 1)
                    throw new InvalidOperationException(
                        "Exact permitted packet scope required.");

                var consentRows = await db.Consents
                    .AsNoTracking()
                    .Where(c =>
                        c.CaseId == command.CaseId &&
                        c.ServiceId == binding.ServiceId &&
                        c.Purpose == "cpse_transition" &&
                        c.CreatedAt <= now)
                    .ToListAsync(ct);

                var matches = consentRows
                    .GroupBy(c => c.Id)
                    .Select(g => g.MaxBy(c => c.Version)!)
                    .Where(c => facts.Any(f =>
                        f.Id ==
                        $"consent:{c.Id}:{c.Version}"))
                    .ToArray();

                if (matches.Length != 1)
                    throw new InvalidOperationException(
                        "Exact current consent required.");

                var consent = matches[0];
                if (await ReadConsentAuthorityStatusAsync(db,identity,consent,"coordinator",ct)
                    != "authority_current")
                    throw new InvalidOperationException("Current verified decision authority required for transfer.");

                var verified =
                    await db.Database.SqlQuery<bool>(
                        $"""
                        SELECT EXISTS (
                            SELECT 1
                            FROM case_document_evidence e
                            JOIN case_document_receipt r
                              ON r.agency_id = e.agency_id
                             AND r.evidence_id = e.id
                            JOIN consent c
                              ON c.agency_id = e.agency_id
                             AND c.case_id = e.case_id
                            JOIN blob b
                              ON b.agency_id = c.agency_id
                             AND b.id = c.evidence_blob_id
                            WHERE e.case_id =
                                {command.CaseId}
                              AND e.kind = 'consent'
                              AND c.id = {consent.Id}
                              AND c.version =
                                  {consent.Version}
                              AND c.service_id =
                                  {binding.ServiceId}
                              AND e.payload = (
                                  to_jsonb(c) -
                                  ARRAY[
                                      'agency_id',
                                      'created_at',
                                      'created_by'
                                  ])
                              AND r.created_at = c.created_at
                              AND r.actor_id = c.created_by
                              AND r.created_at <= {now}
                              AND b.bucket = 'originals'
                              AND b.superseded_at IS NULL
                        ) AS "Value"
                        """).SingleAsync(ct);

                var domainConsent = new ConsentRecord(
                    consent.Id,
                    consent.CaseId,
                    consent.ServiceId,
                    consent.Purpose,
                    consent.Recipients,
                    consent.Fields,
                    consent.Channel,
                    consent.SignerId,
                    consent.SignedAt,
                    consent.RevokedAt,
                    consent.Version,
                    consent.EvidenceBlobId,
                    new RecordStamp(
                        consent.AgencyId,
                        consent.CreatedAt,
                        consent.CreatedBy));

                var consentEvidence = new ConsentEvidence(
                    identity.AgencyId,
                    command.CaseId,
                    consent.Id,
                    consent.Version,
                    consent.EvidenceBlobId,
                    consent.SignerId,
                    verified,
                    verified);

                var request = new ConsentRequest(
                    identity.AgencyId,
                    command.CaseId,
                    binding.ServiceId,
                    "cpse_transition",
                    "cpse",
                    new[] { "transition_summary" },
                    "written",
                    evidence.BtEffectiveAt);

                if (!ConsentRules.Evaluate(
                        request,
                        domainConsent,
                        consentEvidence).Allowed ||
                    !ConsentRules.Evaluate(
                        request with { AsOf = now },
                        domainConsent,
                        consentEvidence).Allowed)
                    throw new InvalidOperationException(
                        "Verified consent does not permit transfer.");

                stream = "packet:" + binding.ServiceId;
                state = "packet_transfer_recorded";
            }
            else
            {
                // A written objection recorded on the transition page
                // ends the notification like a verified opt-out.
                var verifiedOptOut =
                    notification.Reason == "written_opt_out" ||
                    await TransitionNotificationGateAsync(
                        db, command.CaseId, ct) == "written_objection";

                var notificationRecorded =
                    await HasCurrentNotificationAsync(
                        db, command.CaseId, ct);

                if (!verifiedOptOut &&
                    (!notification.NotificationAllowed ||
                     !notificationRecorded))
                    throw new InvalidOperationException(
                        "Transition notification disposition unresolved.");

                if (await db.Tasks.AnyAsync(
                        t => t.CaseId == command.CaseId &&
                             t.Status == "open" &&
                             !(verifiedOptOut &&
                               t.Kind == "cpse_notification"),
                        ct))
                    throw new InvalidOperationException(
                        "Open operational tasks prevent closure.");

                var readiness = await db.Database.SqlQuery<bool>($"""
                    SELECT (eisc_read_transition_readiness(
                        {identity.ActorId},{command.CaseId},NULL)->>'ready')::boolean AS "Value"
                    """).SingleAsync(ct);
                if (!readiness)
                    throw new InvalidOperationException(
                        "R3.7 transition readiness holds prevent closure.");

                if (await ClosingGateAsync(db, command.CaseId, ct) is { } closingGate)
                    throw new InvalidOperationException(
                        "The closing facts are incomplete: " + closingGate);

                if (!facts.Any(f =>
                    f.Id == "closure_approved"))
                    throw new InvalidOperationException(
                        "Explicit verified closure approval required.");

                stream = command.Operation;
                state = "closed";
            }
        }

        if (await db.Database.SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1 FROM case_completion_action
                    WHERE evidence_id = {command.EvidenceId}
                       OR event_id = {evidence.Id}
                       OR (
                           case_id = {command.CaseId}
                           AND stream_id = {stream})
                ) AS "Value"
                """).SingleAsync(ct))
            throw new InvalidOperationException(
                "Completion already recorded.");

        var result = new CompletionResult(
            command.CaseId,
            command.Operation,
            state,
            command.EvidenceId,
            evidence.Id,
            binding.ServiceId,
            planId,
            planVersion,
            authorizationId,
            authorizationVersion,
            day,
            1,
            now);

        var json = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO case_completion_action (
                agency_id,id,case_id,stream_id,
                operation,service_id,evidence_id,
                event_id,actor_id,request_hash,
                result_json,created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.CaseId},{stream},
                {command.Operation},
                NULLIF({binding.ServiceId ?? ""},''),
                {command.EvidenceId},{evidence.Id},
                {identity.ActorId},{requestHash},
                CAST({json} AS jsonb),
                {identity.ActorId},{now})
            """, ct);

        if (command.Operation == "close_ei")
        {
            var changed =
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE "case"
                    SET status = 'closed'
                    WHERE id = {command.CaseId}
                      AND status = 'open'
                    """, ct);

            if (changed != 1)
                throw new InvalidOperationException(
                    "Case closure transition failed.");
        }

        AddAudit(
            db, identity,
            "record_case_completion",
            "case", command.CaseId,
            requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }

    // The closing screen lists exactly what a completion would accept.
    private static async Task<CompletionBinding[]>
        ReadCompletionEvidenceAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            string caseId,
            string evidenceKind,
            string eventKind,
            string? evidenceId,
            DateTimeOffset now,
            CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'EvidenceId',e.id,
                'EventId',e.event_id,
                'ServiceId',e.service_id
            )::text AS "Value"
            FROM case_stage_evidence e
            JOIN event v
              ON v.agency_id = e.agency_id
             AND v.case_id = e.case_id
             AND v.id = e.event_id
             AND v.source_blob_id = e.blob_id
            JOIN blob b
              ON b.agency_id = e.agency_id
             AND b.id = e.blob_id
            JOIN user_account u
              ON u.agency_id = e.agency_id
             AND u.id = e.reviewer_id
            WHERE e.case_id = {caseId}
              AND ({evidenceId ?? ""} = ''
                   OR e.id = {evidenceId ?? ""})
              AND e.kind = {evidenceKind}
              AND v.kind = {eventKind}
              AND v.st_known_at <= {now}
              AND v.bt_effective_at <= {now}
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
                        a."end" IS NULL
                        OR a."end" > {now})
              )
              AND NOT EXISTS (
                  SELECT 1 FROM event successor
                  WHERE successor.agency_id = v.agency_id
                    AND successor.case_id = v.case_id
                    AND successor.prev_event_id = v.id)
            """).ToListAsync(ct);

        return rows.Select(row =>
            JsonSerializer.Deserialize<CompletionBinding>(row)
            ?? throw new InvalidOperationException(
                "Invalid completion binding.")).ToArray();
    }

    private static async Task<TransitionDecision>
        EvaluateNotificationAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            CaseRow row,
            DateTimeOffset now,
            CancellationToken ct)
    {
        var record = new CaseRecord(
            row.Id, row.ChildId, row.EiNumber,
            row.ReferralDate,
            row.AssignedCoordinatorId,
            row.Status,
            new RecordStamp(
                row.AgencyId,
                row.CreatedAt,
                row.CreatedBy));

        var optOutEvents = await db.Events
            .AsNoTracking()
            .Where(e =>
                e.CaseId == row.Id &&
                e.Kind == "written_opt_out" &&
                e.StKnownAt <= now)
            .ToListAsync(ct);

        var optOuts = new List<WrittenOptOut>();

        foreach (var optOut in optOutEvents)
        {
            var registered =
                await ReadStageEvidenceAsync(
                    db, identity,
                    row.Id,
                    "written_opt_out",
                    now, optOut.Id, ct);

            optOuts.Add(new WrittenOptOut(
                identity.AgencyId,
                row.Id,
                optOut.BtEffectiveAt,
                optOut.SourceBlobId,
                optOut.SourceBlobId is { } blob &&
                registered.Contains(
                    blob, StringComparer.Ordinal)));
        }

        return TransitionRules.EvaluateNotification(
            record,
            now,
            optOuts,
            Array.Empty<TransitionWork>());
    }

    private static Task<bool> HasCurrentNotificationAsync(
        EiscDbContext db,
        string caseId,
        CancellationToken ct) =>
        db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1
                FROM case_completion_action r
                JOIN event v
                  ON v.agency_id = r.agency_id
                 AND v.id = r.event_id
                 AND v.case_id = r.case_id
                WHERE r.case_id = {caseId}
                  AND r.operation =
                      'record_cpse_notification'
                  AND NOT EXISTS (
                      SELECT 1 FROM event successor
                      WHERE successor.agency_id =
                          v.agency_id
                        AND successor.case_id =
                          v.case_id
                        AND successor.prev_event_id =
                          v.id)
            ) AS "Value"
            """).SingleAsync(ct);

    public async Task<TransitionReadinessResult>
        ReadTransitionReadinessAsync(
            RepositoryIdentity identity,
            string caseId,
            string transitionId,
            CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db, ct);
        await AuthorizeAsync(db, identity, caseId, now, ct);
        if (!await HasDocumentScopeAsync(db, identity, caseId, "transition", now, ct))
            throw new UnauthorizedAccessException("Transition assignment required.");
        var json = await db.Database.SqlQuery<string>($"""
            SELECT eisc_read_transition_readiness(
                {identity.ActorId},{caseId},{transitionId})::text AS "Value"
            """).SingleAsync(ct);
        AddAudit(db, identity, "read_transition_readiness", "case", caseId,
            Hash(new { caseId, transitionId }), now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(caseId, transitionId, json);
    }

    public async Task<ClosureHistoryResult>
        ReadClosureHistoryAsync(
            RepositoryIdentity identity,
            ClosureHistoryCommand command,
            CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                "transition", now, ct))
            throw new UnauthorizedAccessException(
                "Transition assignment required.");

        if (command.AsOf > now ||
            !await db.Cases.AnyAsync(
                c => c.Id == command.CaseId &&
                     c.CreatedAt <= command.AsOf,
                ct))
            throw new InvalidOperationException(
                "Invalid case history cutoff.");

        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT result_json::text AS "Value"
            FROM case_completion_action
            WHERE case_id = {command.CaseId}
              AND operation = 'close_ei'
              AND created_at <= {command.AsOf}
            """).SingleOrDefaultAsync(ct);

        var closure = json is null
            ? null
            : JsonSerializer.Deserialize<CompletionResult>(
                json);

        var requiresReview = closure is not null &&
            await db.Events.AnyAsync(
                e => e.CaseId == command.CaseId &&
                     e.PrevEventId == closure.EventId &&
                     e.StKnownAt <= command.AsOf,
                ct);

        var result = new ClosureHistoryResult(
            command.CaseId,
            closure is null ? "open" : "closed",
            command.AsOf,
            closure?.KnownAt,
            requiresReview);

        AddAudit(
            db, identity,
            "read_case_closure_history",
            "case", command.CaseId,
            Hash(command), now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
