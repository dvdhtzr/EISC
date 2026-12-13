using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record ReferralAdmissionCommand(
    string EvidenceId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record ReferralAdmissionResult(
    string CaseId,
    string ChildId,
    string CoordinatorId,
    DateOnly ReferralDate,
    int Version,
    string[] AssignmentScopes,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    private sealed record VerifiedReferral(
        string CaseId,
        string ChildId,
        string CoordinatorId,
        string ReviewerId,
        DateOnly ReferralDate);

    public async Task<ReferralAdmissionResult>
        AdmitReferralAsync(
            RepositoryIdentity identity,
            ReferralAdmissionCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.EvidenceId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Invalid idempotency key.");

        await using var db = Open(identity);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        // No case exists yet. A separately registered
        // referral explicitly authorizes this coordinator.
        var active = await db.UserAccounts
            .AsNoTracking()
            .AnyAsync(
                u => u.Id == identity.ActorId &&
                     u.DisabledAt == null &&
                     u.Argon2Hash != null &&
                     u.TotpSecret != null &&
                     u.Roles.Contains("coordinator"),
                ct);

        if (!active)
            throw new UnauthorizedAccessException(
                "Active coordinator required.");

        var evidenceJson = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT jsonb_build_object(
                    'CaseId',e.case_id,
                    'ChildId',e.child_id,
                    'CoordinatorId',e.coordinator_id,
                    'ReviewerId',e.reviewer_id,
                    'ReferralDate',e.referral_date
                )::text AS "Value"
                FROM referral_admission_evidence e
                WHERE e.id = {command.EvidenceId}
                  AND e.coordinator_id = {identity.ActorId}
                  AND e.created_at <= {now}
                """)
            .SingleOrDefaultAsync(ct);

        if (evidenceJson is null)
            throw new UnauthorizedAccessException(
                "Verified referral not available.");

        var referral =
            JsonSerializer.Deserialize<VerifiedReferral>(
                evidenceJson)
            ?? throw new InvalidOperationException(
                "Invalid verified referral.");

        var receiptId = Hash(new
        {
            Operation = "admit_referral_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            command
        });

        var previous = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM referral_admission_receipt
                WHERE id = {receiptId}
                """)
            .SingleOrDefaultAsync(ct);

        if (previous is not null)
        {
            if (previous != requestHash)
                throw new InvalidOperationException(
                    "Conflicting referral admission request.");

            // A retained case is still subject to
            // current case authorization on replay.
            await AuthorizeAsync(
                db, identity, referral.CaseId, now, ct);

            var json = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM referral_admission_receipt
                    WHERE id = {receiptId}
                    """)
                .SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<
                    ReferralAdmissionResult>(json)
                ?? throw new InvalidOperationException(
                    "Invalid referral receipt.");

            AddAudit(
                db, identity,
                "referral_admission_replay",
                "case", referral.CaseId,
                requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        if (command.ExpectedVersion != "0")
            throw new InvalidOperationException(
                "New referral requires version zero.");

        var verified = await db.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM referral_admission_evidence e
                    JOIN user_account u
                      ON u.agency_id = e.agency_id
                     AND u.id = e.reviewer_id
                    JOIN person p
                      ON p.agency_id = e.agency_id
                     AND p.id = e.child_id
                    JOIN blob b
                      ON b.agency_id = e.agency_id
                     AND b.id = e.blob_id
                    WHERE e.id = {command.EvidenceId}
                      AND e.coordinator_id =
                          {identity.ActorId}
                      AND u.id <> {identity.ActorId}
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'supervisor' = ANY(u.roles)
                      AND p.kind = 'child'
                      AND p.verified_identity
                      AND b.bucket = 'originals'
                      AND b.superseded_at IS NULL
                ) AS "Value"
                """)
            .SingleAsync(ct);

        if (!verified)
            throw new InvalidOperationException(
                "Independent referral approval required.");

        var agency = await db.Agencies
            .AsNoTracking()
            .SingleAsync(ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now, zone).DateTime);

        if (referral.ReferralDate > today)
            throw new InvalidOperationException(
                "Referral date is in the future.");

        if (await db.Cases.AnyAsync(
                c => c.Id == referral.CaseId ||
                     (c.ChildId == referral.ChildId &&
                      c.ReferralDate == referral.ReferralDate),
                ct))
            throw new InvalidOperationException(
                "Referral already admitted.");

        string[] scopes =
            ["events", "intake", "evaluation"];

        var result = new ReferralAdmissionResult(
            referral.CaseId,
            referral.ChildId,
            referral.CoordinatorId,
            referral.ReferralDate,
            1,
            scopes,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO referral_admission_receipt (
                agency_id,id,evidence_id,actor_id,
                request_hash,result_json,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {command.EvidenceId},{identity.ActorId},
                {requestHash},CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """,
            ct);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "case" (
                agency_id,id,child_id,referral_date,
                assigned_coordinator_id,status,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{referral.CaseId},
                {referral.ChildId},{referral.ReferralDate},
                {identity.ActorId},'open',
                {identity.ActorId},{now})
            """,
            ct);

        foreach (var scope in scopes)
        {
            var assignmentId =
                "intake-" + receiptId + "-" + scope;

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO assignment (
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,
                    created_by,created_at)
                VALUES (
                    {identity.AgencyId},{assignmentId},
                    {referral.CaseId},{identity.ActorId},
                    'coordinator',{scope},{now},
                    {referral.ReviewerId},
                    {identity.ActorId},{now})
                """,
                ct);
        }

        AddAudit(
            db, identity,
            "admit_verified_referral",
            "case", referral.CaseId,
            requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}