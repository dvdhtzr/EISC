using System.Globalization;
using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record AuthorizationApprovalCommand(
    string CaseId,
    string ApprovalId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record AuthorizationApprovalResult(
    string CaseId,
    string ServiceId,
    string AuthorizationId,
    int OriginalVersion,
    int ReplacementVersion,
    int ReplacementUnits,
    DateOnly EffectiveOn,
    DateOnly EndDate,
    string ApprovalId,
    DateTimeOffset KnownAt);

public sealed record AuthorizationHistoryCommand(
    string CaseId,
    string ServiceId,
    DateOnly BusinessDate,
    DateTimeOffset AsOf);

public sealed record AuthorizationHistoryResult(
    string CaseId,
    string ServiceId,
    string AuthorizationId,
    int Version,
    int Units,
    DateOnly StartDate,
    DateOnly EndDate,
    DateOnly BusinessDate,
    DateTimeOffset AsOf,
    bool ReplacementEffective,
    bool AppliesOn);

public sealed partial class ScopedEventRepository
{
    private sealed record ApprovalBinding(
        string ServiceId,
        string AuthorizationId,
        int OriginalVersion,
        string ChangeEvidenceId,
        string EventId,
        DateOnly EffectiveOn,
        DateOnly EndDate,
        int ReplacementUnits,
        DateTimeOffset ApprovedAt,
        string ApproverId,
        string ApprovalBlobId);

    private static AuthorizationRecord ApprovalDomain(
        AuthorizationRow row) =>
        new(
            row.Id,
            row.ServiceId,
            new DateWindow(
                row.StartDate, row.EndDate),
            row.BalanceUnits,
            row.Version,
            new RecordStamp(
                row.AgencyId,
                row.CreatedAt,
                row.CreatedBy));

    public async Task<AuthorizationApprovalResult>
        RegisterAuthorizationApprovalAsync(
            RepositoryIdentity identity,
            AuthorizationApprovalCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.ApprovalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200 ||
            !int.TryParse(
                command.ExpectedVersion,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var expected) ||
            expected < 1)
            throw new ArgumentException(
                "Invalid approval request identity.");

        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                "review", now, ct))
            throw new UnauthorizedAccessException(
                "Review assignment required.");

        var receiptId = Hash(new
        {
            Operation = "authorization_approval_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity, command });

        var existingHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM authorization_change_receipt
                WHERE id = {receiptId}
                """).SingleOrDefaultAsync(ct);

        if (existingHash is not null)
        {
            if (existingHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting approval request.");

            var retainedJson = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM authorization_change_receipt
                    WHERE id = {receiptId}
                    """).SingleAsync(ct);

            var retained = JsonSerializer.Deserialize<
                AuthorizationApprovalResult>(retainedJson)
                ?? throw new InvalidOperationException(
                    "Invalid approval receipt.");

            AddAudit(
                db, identity,
                "authorization_approval_replay",
                "service", retained.ServiceId,
                requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return retained;
        }

        // Exact authorized replay is handled above.
        // Closure prevents a new approval, not retrieval
        // of an already committed approval receipt.
        if (!await db.Cases.AsNoTracking().AnyAsync(
                c => c.Id == command.CaseId &&
                     c.Status == "open" &&
                     c.AssignedCoordinatorId == identity.ActorId,
                ct))
            throw new InvalidOperationException(
                "Open assigned case required for new approval.");

        var approvalJson = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'ServiceId',a.service_id,
                'AuthorizationId',a.authorization_id,
                'OriginalVersion',a.original_version,
                'ChangeEvidenceId',a.change_evidence_id,
                'EventId',e.event_id,
                'EffectiveOn',a.effective_on,
                'EndDate',a.end_date,
                'ReplacementUnits',a.replacement_units,
                'ApprovedAt',a.approved_at,
                'ApproverId',a.approver_id,
                'ApprovalBlobId',a.approval_blob_id
            )::text AS "Value"
            FROM authorization_change_approval a
            JOIN case_stage_evidence e
              ON e.agency_id = a.agency_id
             AND e.id = a.change_evidence_id
             AND e.case_id = a.case_id
             AND e.service_id = a.service_id
            JOIN event v
              ON v.agency_id = e.agency_id
             AND v.case_id = e.case_id
             AND v.id = e.event_id
             AND v.source_blob_id = e.blob_id
            JOIN blob b
              ON b.agency_id = a.agency_id
             AND b.id = a.approval_blob_id
            JOIN blob signed_blob
              ON signed_blob.agency_id = e.agency_id
             AND signed_blob.id = e.blob_id
            JOIN user_account u
              ON u.agency_id = a.agency_id
             AND u.id = a.reviewer_id
            WHERE a.id = {command.ApprovalId}
              AND a.case_id = {command.CaseId}
              AND a.created_at <= {now}
              AND e.created_at <= a.created_at
              AND e.kind = 'verified_change_request'
              AND v.kind = 'parent_signed_change'
              AND v.st_known_at <= a.created_at
              AND b.bucket = 'originals'
              AND signed_blob.bucket = 'originals'
              AND b.superseded_at IS NULL
              AND signed_blob.superseded_at IS NULL
              AND b.id <> signed_blob.id
              AND u.id <> {identity.ActorId}
              AND u.disabled_at IS NULL
              AND u.argon2_hash IS NOT NULL
              AND u.totp_secret IS NOT NULL
              AND 'supervisor' = ANY(u.roles)
              AND EXISTS (
                  SELECT 1 FROM assignment x
                  WHERE x.agency_id = a.agency_id
                    AND x.case_id = a.case_id
                    AND x.agency_user_id = u.id
                    AND x.role = 'supervisor'
                    AND x.scope = 'documents_review'
                    AND x."start" <= {now}
                    AND (
                        x."end" IS NULL
                        OR x."end" > {now})
              )
              AND NOT EXISTS (
                  SELECT 1 FROM event correction
                  WHERE correction.agency_id = v.agency_id
                    AND correction.case_id = v.case_id
                    AND correction.prev_event_id = v.id)
            """).SingleOrDefaultAsync(ct);

        if (approvalJson is null)
            throw new InvalidOperationException(
                "Exact verified approval is required.");

        var approval = JsonSerializer.Deserialize<
            ApprovalBinding>(approvalJson)
            ?? throw new InvalidOperationException(
                "Invalid approval binding.");

        if (approval.OriginalVersion != expected)
            throw new InvalidOperationException(
                "Expected authorization version mismatch.");

        var service = await db.Services
            .AsNoTracking()
            .SingleOrDefaultAsync(
                s => s.Id == approval.ServiceId &&
                     s.CaseId == command.CaseId,
                ct);

        if (service is null ||
            service.Discipline is not (
                "speech" or
                "special_instruction" or
                "physical_therapy" or
                "occupational_therapy") ||
            service.AuthorizationId !=
                approval.AuthorizationId ||
            service.AuthorizationVersion != expected)
            throw new InvalidOperationException(
                "Original therapy authorization required.");

        var routedJson = await db.Database.SqlQuery<string>(
            $"""
            SELECT result_json::text AS "Value"
            FROM review_transition_action
            WHERE case_id = {command.CaseId}
              AND service_id = {service.Id}
              AND evidence_id = {approval.ChangeEvidenceId}
              AND operation = 'route_to_eiod'
            ORDER BY revision DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        if (routedJson is null)
            throw new InvalidOperationException(
                "Prior internal EIOD routing required.");

        var routed = JsonSerializer.Deserialize<
            ReviewTransitionResult>(routedJson)
            ?? throw new InvalidOperationException(
                "Invalid review routing receipt.");

        if (routed.AuthorizationId !=
                approval.AuthorizationId ||
            routed.AuthorizationVersion != expected ||
            string.IsNullOrWhiteSpace(
                routed.RequestedFrequency))
            throw new InvalidOperationException(
                "Approval does not match routed request.");

        if (await db.Authorizations.AnyAsync(
                a => a.Id == approval.AuthorizationId &&
                     a.Version > expected,
                ct))
            throw new InvalidOperationException(
                "Replacement already registered.");

        var original = await db.Authorizations
            .AsNoTracking()
            .SingleAsync(
                a => a.Id == approval.AuthorizationId &&
                     a.ServiceId == service.Id &&
                     a.Version == expected,
                ct);

        var signedEvent = await db.Events
            .AsNoTracking()
            .SingleAsync(
                e => e.Id == approval.EventId &&
                     e.CaseId == command.CaseId,
                ct);

        if (signedEvent.ParticipantId is null ||
            signedEvent.SourceBlobId is null ||
            approval.EffectiveOn < original.StartDate ||
            approval.EffectiveOn > original.EndDate)
            throw new InvalidOperationException(
                "Invalid replacement authorization period.");

        var signed = new ParentSignedChange(
            identity.AgencyId,
            service.Id,
            original.Id,
            original.Version,
            signedEvent.BtEffectiveAt,
            signedEvent.ParticipantId,
            signedEvent.SourceBlobId,
            routed.RequestedFrequency,
            true,
            true);

        var replacement = new AuthorizationRecord(
            original.Id,
            service.Id,
            new DateWindow(
                approval.EffectiveOn,
                approval.EndDate),
            approval.ReplacementUnits,
            checked(expected + 1),
            new RecordStamp(
                identity.AgencyId, now, identity.ActorId));

        var verified = new ApprovedAuthorizationChange(
            replacement,
            approval.EffectiveOn,
            approval.ApprovedAt,
            now,
            approval.ApproverId,
            approval.ApprovalBlobId,
            true,
            signed);

        // Evaluate the proposed version at its effective date.
        // This validates approval lineage without making a
        // future authorization effective prematurely.
        var decision = AuthorizationRules.Evaluate(
            ApprovalDomain(original),
            signed,
            verified,
            approval.EffectiveOn,
            now);

        if (!decision.ChangeEffective)
            throw new InvalidOperationException(
                "Authorization approval rejected: " +
                decision.Reason);

        var result = new AuthorizationApprovalResult(
            command.CaseId,
            service.Id,
            original.Id,
            original.Version,
            replacement.Version,
            replacement.BalanceUnits,
            replacement.Period.Start,
            replacement.Period.End,
            command.ApprovalId,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO authorization_change_receipt (
                agency_id,id,approval_id,actor_id,
                request_hash,result_json,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.ApprovalId},{identity.ActorId},
                {requestHash},CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """, ct);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "authorization" (
                agency_id,id,service_id,version,
                start_date,end_date,balance_units,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{replacement.Id},
                {service.Id},{replacement.Version},
                {replacement.Period.Start},
                {replacement.Period.End},
                {replacement.BalanceUnits},
                {identity.ActorId},{now})
            """, ct);

        AddAudit(
            db, identity,
            "register_authorization_approval",
            "service", service.Id,
            requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<AuthorizationHistoryResult>
        ReadAuthorizationHistoryAsync(
            RepositoryIdentity identity,
            AuthorizationHistoryCommand command,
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
                "review", now, ct))
            throw new UnauthorizedAccessException(
                "Review assignment required.");

        if (command.AsOf > now)
            throw new ArgumentException(
                "Known-time cutoff cannot be in the future.");

        var service = await db.Services
            .AsNoTracking()
            .SingleOrDefaultAsync(
                s => s.Id == command.ServiceId &&
                     s.CaseId == command.CaseId &&
                     s.CreatedAt <= command.AsOf,
                ct);

        if (service is null ||
            service.AuthorizationId is null ||
            service.AuthorizationVersion is null)
            throw new UnauthorizedAccessException(
                "Authorized service unavailable.");

        var original = await db.Authorizations
            .AsNoTracking()
            .SingleAsync(
                a => a.Id == service.AuthorizationId &&
                     a.ServiceId == service.Id &&
                     a.Version == service.AuthorizationVersion &&
                     a.CreatedAt <= command.AsOf,
                ct);

        // Only committed, verified replacements that were
        // known at the cutoff and effective on the business
        // date can supersede the original binding.
        var replacement = await db.Database.SqlQuery<int>(
            $"""
            SELECT a.original_version + 1 AS "Value"
            FROM authorization_change_approval a
            JOIN authorization_change_receipt r
              ON r.agency_id = a.agency_id
             AND r.approval_id = a.id
            WHERE a.case_id = {command.CaseId}
              AND a.service_id = {service.Id}
              AND a.authorization_id = {original.Id}
              AND a.original_version = {original.Version}
              AND a.effective_on <= {command.BusinessDate}
              AND a.approved_at <= {command.AsOf}
              AND r.created_at <= {command.AsOf}
            """).SingleOrDefaultAsync(ct);

        var selected = original;

        if (replacement != 0)
            selected = await db.Authorizations
                .AsNoTracking()
                .SingleAsync(
                    a => a.Id == original.Id &&
                         a.ServiceId == service.Id &&
                         a.Version == replacement &&
                         a.CreatedAt <= command.AsOf,
                    ct);

        var result = new AuthorizationHistoryResult(
            command.CaseId,
            service.Id,
            selected.Id,
            selected.Version,
            selected.BalanceUnits,
            selected.StartDate,
            selected.EndDate,
            command.BusinessDate,
            command.AsOf,
            replacement != 0,
            command.BusinessDate >= selected.StartDate &&
            command.BusinessDate <= selected.EndDate);

        AddAudit(
            db, identity,
            "read_authorization_history",
            "service", service.Id,
            Hash(command), now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}