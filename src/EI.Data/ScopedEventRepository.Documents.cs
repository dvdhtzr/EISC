using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Data.Records;
using EI.Domain;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record DocumentWriteCommand(
    string CaseId,
    string EvidenceId,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record DocumentWriteResult(
    string CaseId,
    string Kind,
    string RecordId,
    int Version,
    string EvidenceId,
    DateTimeOffset KnownAt);

public sealed record PlanHistoryItem(
    string Id,
    int Version,
    DateTimeOffset SignedAt,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string DocumentBlobId);

public sealed record ConsentHistoryItem(
    string Id,
    int Version,
    string ServiceId,
    string Purpose,
    string[] Recipients,
    string[] Fields,
    string Channel,
    string SignerId,
    DateTimeOffset SignedAt,
    DateTimeOffset? RevokedAt,
    string EvidenceBlobId,
    string CurrentAuthorityStatus);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions DocumentJson =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow
        };

    private sealed record PlanPayload(
        string Id,
        string CaseId,
        int Version,
        DateTimeOffset SignedAt,
        DateOnly EffectiveFrom,
        DateOnly? EffectiveTo,
        string DocumentBlobId);

    private sealed record ConsentPayload(
        string Id,
        string CaseId,
        int Version,
        string ServiceId,
        string Purpose,
        string[] Recipients,
        string[] Fields,
        string Channel,
        string SignerId,
        DateTimeOffset SignedAt,
        DateTimeOffset? RevokedAt,
        string EvidenceBlobId);

    private static Task<bool> HasDocumentScopeAsync(
        EiscDbContext db,
        RepositoryIdentity identity,
        string caseId,
        string scope,
        DateTimeOffset now,
        CancellationToken ct) =>
        db.Assignments.AsNoTracking().AnyAsync(
            a => a.CaseId == caseId &&
                 a.AgencyUserId == identity.ActorId &&
                 a.Role == "coordinator" &&
                 a.Scope == scope &&
                 a.Start <= now &&
                 (a.End == null || a.End > now),
            ct);

    public async Task<DocumentWriteResult> BindDocumentAsync(
        RepositoryIdentity identity,
        string kind,
        DocumentWriteCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.EvidenceId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200 ||
            kind is not ("plan" or "consent") ||
            !int.TryParse(
                command.ExpectedVersion,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var expected) ||
            expected < 0)
            throw new ArgumentException(
                "Invalid document write identity.");

        await using var db = Open(identity);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        var scope = kind == "plan"
            ? "plans"
            : "consents";

        if (!await HasDocumentScopeAsync(
                db, identity, command.CaseId,
                scope, now, ct))
            throw new UnauthorizedAccessException(
                "Explicit document assignment required.");

        var receiptId = Hash(new
        {
            Operation = "bind_verified_document_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            kind,
            command
        });

        var previousHash = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT request_hash AS "Value"
                FROM case_document_receipt
                WHERE id = {receiptId}
                """)
            .SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting document request.");

            var previous = await db.Database
                .SqlQuery<string>(
                    $"""
                    SELECT result_json::text AS "Value"
                    FROM case_document_receipt
                    WHERE id = {receiptId}
                    """)
                .SingleAsync(ct);

            var retained =
                JsonSerializer.Deserialize<DocumentWriteResult>(
                    previous)
                ?? throw new InvalidOperationException(
                    "Invalid document receipt.");

            AddAudit(
                db, identity,
                "document_write_replay",
                kind,
                retained.RecordId,
                requestHash,
                now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        // The evidence must have been registered separately.
        // Its reviewer must also retain an active, explicit
        // supervisor assignment for the case.
        var payload = await db.Database
            .SqlQuery<string>(
                $"""
                SELECT e.payload::text AS "Value"
                FROM case_document_evidence e
                JOIN blob b
                  ON b.agency_id = e.agency_id
                 AND b.id = e.blob_id
                JOIN user_account u
                  ON u.agency_id = e.agency_id
                 AND u.id = e.reviewer_id
                WHERE e.id = {command.EvidenceId}
                  AND e.case_id = {command.CaseId}
                  AND e.kind = {kind}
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
                """)
            .SingleOrDefaultAsync(ct);

        if (payload is null)
            throw new InvalidOperationException(
                "Verified document evidence unavailable.");

        var consumed = await db.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM case_document_receipt
                    WHERE evidence_id = {command.EvidenceId}
                ) AS "Value"
                """)
            .SingleAsync(ct);

        if (consumed)
            throw new InvalidOperationException(
                "Document evidence already consumed.");

        var stamp = new RecordStamp(
            identity.AgencyId,
            now,
            identity.ActorId);

        string recordId;
        int version;
        int? authorityVersion = null;

        if (kind == "plan")
        {
            var p = JsonSerializer.Deserialize<PlanPayload>(
                payload, DocumentJson)
                ?? throw new InvalidOperationException(
                    "Invalid plan evidence.");

            _ = new PlanRecord(
                p.Id,
                p.CaseId,
                p.Version,
                p.SignedAt,
                p.EffectiveFrom,
                p.EffectiveTo,
                p.DocumentBlobId,
                stamp);

            var previous = await db.Set<PlanRow>()
                .AsNoTracking()
                .Where(x => x.Id == p.Id)
                .OrderByDescending(x => x.Version)
                .FirstOrDefaultAsync(ct);

            if (p.CaseId != command.CaseId ||
                p.SignedAt > now ||
                p.SignedAt == default ||
                p.EffectiveFrom == default ||
                (previous?.Version ?? 0) != expected ||
                p.Version != checked(expected + 1) ||
                (previous is not null &&
                 (previous.CaseId != p.CaseId ||
                  p.SignedAt < previous.SignedAt ||
                  p.EffectiveFrom < previous.EffectiveFrom)))
                throw new InvalidOperationException(
                    "Plan version or evidence binding mismatch.");

            recordId = p.Id;
            version = p.Version;
        }
        else
        {
            var p = JsonSerializer.Deserialize<ConsentPayload>(
                payload, DocumentJson)
                ?? throw new InvalidOperationException(
                    "Invalid consent evidence.");

            _ = new ConsentRecord(
                p.Id,
                p.CaseId,
                p.ServiceId,
                p.Purpose,
                p.Recipients,
                p.Fields,
                p.Channel,
                p.SignerId,
                p.SignedAt,
                p.RevokedAt,
                p.Version,
                p.EvidenceBlobId,
                stamp);

            var service = await db.Services
                .AsNoTracking()
                .AnyAsync(
                    s => s.Id == p.ServiceId &&
                         s.CaseId == command.CaseId,
                    ct);

            var requiresAuthority = await db.Database.SqlQuery<bool>($"""
                SELECT eisc_requires_decision_authority({command.CaseId}) AS "Value"
                """).SingleAsync(ct);

            if (requiresAuthority && p.RevokedAt is null)
            {
                authorityVersion = await db.Database.SqlQuery<int>($"""
                    SELECT coalesce(eisc_decision_authority_version({command.CaseId},{p.SignerId},
                        {p.ServiceId},{p.Purpose},{p.SignedAt},{now},{identity.ActorId}),0) AS "Value"
                    """).SingleAsync(ct);
                if (authorityVersion == 0)
                    throw new InvalidOperationException("Verified decision authority required.");
            }

            var signer = await db.People
                .AsNoTracking()
                .AnyAsync(
                    x => x.Id == p.SignerId &&
                         (requiresAuthority ? x.Kind != "child" : x.Kind == "parent") &&
                         x.VerifiedIdentity,
                    ct);

            var previous = await db.Set<ConsentRow>()
                .AsNoTracking()
                .Where(x => x.Id == p.Id)
                .OrderByDescending(x => x.Version)
                .FirstOrDefaultAsync(ct);

            if (!service ||
                !signer ||
                p.CaseId != command.CaseId ||
                p.SignedAt > now ||
                p.SignedAt == default ||
                p.RevokedAt > now ||
                (previous?.Version ?? 0) != expected ||
                p.Version != checked(expected + 1) ||
                (previous is not null &&
                 (previous.CaseId != p.CaseId ||
                  previous.ServiceId != p.ServiceId ||
                  p.SignedAt < previous.SignedAt)))
                throw new InvalidOperationException(
                    "Consent version or evidence binding mismatch.");

            if (p.RevokedAt is not null)
            {
                // Revocation must bind to the original
                // consent and cannot expand its scope.
                if (previous is null ||
                    previous.RevokedAt is not null ||
                    p.SignedAt != previous.SignedAt ||
                    p.SignerId != previous.SignerId ||
                    p.Purpose != previous.Purpose ||
                    p.Channel != previous.Channel ||
                    !p.Recipients.SequenceEqual(
                        previous.Recipients,
                        StringComparer.Ordinal) ||
                    !p.Fields.SequenceEqual(
                        previous.Fields,
                        StringComparer.Ordinal))
                    throw new InvalidOperationException(
                        "Invalid consent revocation binding.");
            }
            else if (previous is not null &&
                     p.SignedAt <=
                         (previous.RevokedAt ??
                          previous.SignedAt))
            {
                throw new InvalidOperationException(
                    "New consent requires new signed evidence.");
            }

            recordId = p.Id;
            version = p.Version;
        }

        var result = new DocumentWriteResult(
            command.CaseId,
            kind,
            recordId,
            version,
            command.EvidenceId,
            now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO case_document_receipt (
                agency_id,id,case_id,evidence_id,
                actor_id,request_hash,result_json,
                created_by,created_at,decision_authority_version)
            VALUES (
                {identity.AgencyId},
                {receiptId},
                {command.CaseId},
                {command.EvidenceId},
                {identity.ActorId},
                {requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},
                {now},{authorityVersion})
            """,
            ct);

        // Copy only the approved immutable payload.
        // The database guard independently compares the
        // actual inserted row against that exact payload.
        var inserted = kind == "plan"
            ? await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO plan
                SELECT p.*
                FROM case_document_evidence e
                CROSS JOIN LATERAL jsonb_populate_record(
                    NULL::plan,
                    e.payload || jsonb_build_object(
                        'agency_id',{identity.AgencyId},
                        'created_by',{identity.ActorId},
                        'created_at',{now})
                ) AS p
                WHERE e.id = {command.EvidenceId}
                  AND e.case_id = {command.CaseId}
                  AND e.kind = 'plan'
                """,
                ct)
            : await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO consent
                SELECT p.*
                FROM case_document_evidence e
                CROSS JOIN LATERAL jsonb_populate_record(
                    NULL::consent,
                    e.payload || jsonb_build_object(
                        'agency_id',{identity.AgencyId},
                        'created_by',{identity.ActorId},
                        'created_at',{now})
                ) AS p
                WHERE e.id = {command.EvidenceId}
                  AND e.case_id = {command.CaseId}
                  AND e.kind = 'consent'
                """,
                ct);

        if (inserted != 1)
            throw new InvalidOperationException(
                "Expected one verified document insertion.");

        AddAudit(
            db,
            identity,
            kind == "plan"
                ? "version_verified_plan"
                : "bind_verified_consent",
            kind,
            recordId,
            requestHash,
            now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }

    private static async Task<PlanHistoryItem[]> ReadPlansAsync(
        EiscDbContext db,
        RepositoryIdentity identity,
        string caseId,
        DateTimeOffset asOf,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!await HasDocumentScopeAsync(
                db, identity, caseId, "plans", now, ct))
            return [];

        var rows = await db.Set<PlanRow>()
            .AsNoTracking()
            .Where(p =>
                p.CaseId == caseId &&
                p.CreatedAt <= asOf)
            .ToListAsync(ct);

        return rows
            .GroupBy(p => p.Id, StringComparer.Ordinal)
            .Select(g => g.MaxBy(p => p.Version)!)
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new PlanHistoryItem(
                p.Id,
                p.Version,
                p.SignedAt,
                p.EffectiveFrom,
                p.EffectiveTo,
                p.DocumentBlobId))
            .ToArray();
    }

    private static async Task<ConsentHistoryItem[]>
        ReadConsentsAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            string caseId,
            DateTimeOffset asOf,
            DateTimeOffset now,
            CancellationToken ct)
    {
        if (!await HasDocumentScopeAsync(
                db, identity, caseId, "consents", now, ct))
            return [];

        var rows = await db.Set<ConsentRow>()
            .AsNoTracking()
            .Where(c =>
                c.CaseId == caseId &&
                c.CreatedAt <= asOf)
            .ToListAsync(ct);

        return await ProjectConsentsAsync(db,identity,rows,"coordinator",ct);
    }

    private static Task<string> ReadConsentAuthorityStatusAsync(EiscDbContext db,
        RepositoryIdentity identity,ConsentRow consent,string role,CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT eisc_consent_authority_status({consent.CaseId},{consent.Id},
                {consent.Version},{identity.ActorId},{role}) AS "Value"
            """).SingleAsync(ct);

    private static async Task<ConsentHistoryItem[]> ProjectConsentsAsync(EiscDbContext db,
        RepositoryIdentity identity,IEnumerable<ConsentRow> rows,string role,CancellationToken ct)
    {
        var result = new List<ConsentHistoryItem>();
        foreach (var c in rows.GroupBy(c => c.Id,StringComparer.Ordinal)
            .Select(g => g.MaxBy(c => c.Version)!).OrderBy(c => c.Id,StringComparer.Ordinal))
        {
            // Even a historical read carries the current authority disposition.
            // This is not permission to transfer or to create a new consent.
            var status = await ReadConsentAuthorityStatusAsync(db,identity,c,role,ct);
            result.Add(new ConsentHistoryItem(c.Id,c.Version,c.ServiceId,c.Purpose,
                c.Recipients,c.Fields,c.Channel,c.SignerId,c.SignedAt,c.RevokedAt,
                c.EvidenceBlobId,status));
        }
        return result.ToArray();
    }
}