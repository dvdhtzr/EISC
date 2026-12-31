using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record EmergencyGrant(
    string Id,
    string AgencyId,
    string CaseId,
    string RecipientId,
    string IssuedBy,
    string Justification,
    string Scope,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    int DurationMinutes,
    string? Disposition,
    DateTimeOffset? DispositionAt,
    string? DispositionBy)
{
    public string State => Disposition ?? "active";
}

public sealed record EmergencyDeadline(
    string Id,string? ServiceId,string Kind,
    DateTimeOffset DueAt,string Status);

public sealed record EmergencySummary(
    string GrantId,string CaseId,DateOnly ReferralDate,
    string Status,DateTimeOffset ExpiresAt,
    DateTimeOffset KnownAt,EmergencyDeadline[] Deadlines);

public sealed partial class ScopedEventRepository
{
    private const string EmergencyPurpose =
        "emergency_coordination";

    private static readonly JsonSerializerOptions EmergencyJson =
        new()
        {
            PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower
        };

    private static EmergencyGrant ParseEmergencyGrant(string json) =>
        JsonSerializer.Deserialize<EmergencyGrant>(json,EmergencyJson)
        ?? throw new InvalidOperationException(
            "Invalid emergency grant.");

    private static void RequireEmergencyId(string value)
    {
        if (!Guid.TryParseExact(value,"N",out var id)
            || value != id.ToString("N"))
            throw new ArgumentException("Invalid grant identifier.");
    }

    private static void RequireEmergencyReference(string value)
    {
        if (!Regex.IsMatch(
            value,@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,79}\z", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new ArgumentException("Invalid emergency reference.");
    }

    private async Task<DateTimeOffset> InitializeEmergencyAsync(
        EiscDbContext db,CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync(
            "SET LOCAL lock_timeout = '10s'",ct);

        await InitializeAsync(db,ct);

        var permitted = await db.Database.SqlQueryRaw<bool>(
            """
            SELECT (
                NOT has_schema_privilege(current_user,'public','CREATE')
                AND NOT has_table_privilege(
                    current_user,'user_account','UPDATE')
                AND NOT has_table_privilege(
                    current_user,'assignment','UPDATE')
                AND NOT has_table_privilege(
                    current_user,'emergency_access_grant','DELETE')
                AND NOT has_table_privilege(
                    current_user,'emergency_access_grant','TRUNCATE')
                AND NOT has_column_privilege(
                    current_user,'emergency_access_grant',
                    'expires_at','UPDATE')
                AND NOT has_column_privilege(
                    current_user,'emergency_access_grant',
                    'recipient_id','UPDATE')
            ) AS "Value"
            """).SingleAsync(ct);

        if (!permitted)
            throw new UnauthorizedAccessException(
                "Invalid emergency-access runtime principal.");

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:browser-auth:" + _agencyId},0))",
            ct);

        return await EmergencyNowAsync(db,ct);
    }

    private static Task<DateTimeOffset> EmergencyNowAsync(
        EiscDbContext db,CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT clock_timestamp() AS "Value" """)
            .SingleAsync(ct);

    private static Task<bool> EmergencyRoleAsync(
        EiscDbContext db,string actor,string role,
        CancellationToken ct) =>
        db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id==actor &&
                u.DisabledAt==null &&
                u.Argon2Hash!=null &&
                u.TotpSecret!=null &&
                u.Roles.Contains(role),ct);

    private static Task<int> ExpireEmergencyAsync(
        EiscDbContext db,DateTimeOffset now,
        CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE emergency_access_grant
            SET disposition='expired',
                disposition_at={now},
                disposition_by=issued_by
            WHERE disposition IS NULL AND expires_at<={now}
            """,ct);

    public async Task SweepEmergencyGrantsAsync(
        CancellationToken ct=default)
    {
        await using var db = new EiscDbContext(_options,_agencyId);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeEmergencyAsync(db,ct);

        await ExpireEmergencyAsync(db,now,ct);
        await tx.CommitAsync(ct);
    }

    private async Task<T> EmergencyTransactionAsync<T>(
        RepositoryIdentity identity,string purpose,string role,
        Func<EiscDbContext,DateTimeOffset,Task<T>> operation,
        CancellationToken ct)
    {
        await using var db = Open(identity,purpose);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeEmergencyAsync(db,ct);

        if (!await EmergencyRoleAsync(
            db,identity.ActorId,role,ct))
            throw new UnauthorizedAccessException(
                "Emergency access denied.");

        await ExpireEmergencyAsync(db,now,ct);

        var result = await operation(db,now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }

    private static async Task<EmergencyGrant?> FindEmergencyAsync(
        EiscDbContext db,string id,CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT to_jsonb(g)::text AS "Value"
            FROM emergency_access_grant g WHERE id={id}
            """).SingleOrDefaultAsync(ct);

        return json is null ? null : ParseEmergencyGrant(json);
    }

    public Task<EmergencyGrant> CreateEmergencyGrantAsync(
        RepositoryIdentity identity,string id,string caseId,
        string recipientId,string justification,int durationMinutes,
        CancellationToken ct=default)
    {
        RequireEmergencyId(id);
        RequireEmergencyReference(caseId);
        RequireEmergencyReference(recipientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(justification);

        justification=justification.Trim();

        if (justification.Length is <12 or >500
            || justification.Any(char.IsControl)
            || durationMinutes is <1 or >60
            || recipientId==identity.ActorId)
            throw new ArgumentException(
                "Invalid emergency grant request.");

        return EmergencyTransactionAsync(
            identity,"administration","admin",
            async (db,now) =>
            {
                var previous=await FindEmergencyAsync(db,id,ct);

                if (previous is not null)
                {
                    if (previous.IssuedBy!=identity.ActorId
                        || previous.CaseId!=caseId
                        || previous.RecipientId!=recipientId
                        || previous.Justification!=justification
                        || previous.DurationMinutes!=durationMinutes)
                        throw new InvalidOperationException(
                            "Conflicting emergency grant identifier.");

                    return previous;
                }

                if (!await EmergencyRoleAsync(
                        db,recipientId,"coordinator",ct)
                    || !await db.Cases.AsNoTracking().AnyAsync(
                        c => c.Id==caseId && c.Status=="open",ct))
                    throw new UnauthorizedAccessException(
                        "Emergency grant target denied.");

                var expiry=now.AddMinutes(durationMinutes);

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO emergency_access_grant(
                        agency_id,id,case_id,recipient_id,issued_by,
                        justification,created_at,expires_at,duration_minutes)
                    VALUES (
                        {_agencyId},{id},{caseId},{recipientId},
                        {identity.ActorId},{justification},
                        {now},{expiry},{durationMinutes})
                    """,ct);

                return await FindEmergencyAsync(db,id,ct)
                    ?? throw new InvalidOperationException(
                        "Emergency grant was not retained.");
            },ct);
    }

    public Task<EmergencyGrant[]> ListEmergencyGrantsAsync(
        RepositoryIdentity identity,bool administration,
        CancellationToken ct=default) =>
        EmergencyTransactionAsync(
            identity,
            administration ? "administration" : EmergencyPurpose,
            administration ? "admin" : "coordinator",
            async (db,now) =>
            {
                var json = await db.Database.SqlQuery<string>(
                    $"""
                    SELECT to_jsonb(g)::text AS "Value"
                    FROM emergency_access_grant g
                    WHERE ({administration}
                        OR (recipient_id={identity.ActorId}
                            AND disposition IS NULL
                            AND expires_at>clock_timestamp()))
                    ORDER BY created_at DESC,id
                    LIMIT 200
                    """).ToArrayAsync(ct);

                return json.Select(ParseEmergencyGrant).ToArray();
            },ct);

    public Task<EmergencyGrant?> RevokeEmergencyGrantAsync(
        RepositoryIdentity identity,string id,
        CancellationToken ct=default)
    {
        RequireEmergencyId(id);

        return EmergencyTransactionAsync<EmergencyGrant?>(
            identity,"administration","admin",
            async (db,now) =>
            {
                var grant=await FindEmergencyAsync(db,id,ct);

                if (grant is null || grant.Disposition is not null)
                    return grant;

                now=await EmergencyNowAsync(db,ct);

                await ExpireEmergencyAsync(db,now,ct);

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE emergency_access_grant
                    SET disposition='revoked',
                        disposition_at={now},
                        disposition_by={identity.ActorId}
                    WHERE id={id} AND disposition IS NULL
                        AND expires_at>{now}
                    """,ct);

                return await FindEmergencyAsync(db,id,ct);
            },ct);
    }

    public Task<EmergencySummary?> ReadEmergencySummaryAsync(
        RepositoryIdentity identity,string id,
        CancellationToken ct=default)
    {
        RequireEmergencyId(id);

        return EmergencyTransactionAsync<EmergencySummary?>(
            identity,EmergencyPurpose,"coordinator",
            async (db,now) =>
            {
                var grant=await FindEmergencyAsync(db,id,ct);

                if (grant is null
                    || grant.RecipientId!=identity.ActorId
                    || grant.Disposition is not null
                    || grant.ExpiresAt<=now
                    || !await EmergencyRoleAsync(
                        db,grant.IssuedBy,"admin",ct))
                    return null;

                var current=await db.Cases.AsNoTracking()
                    .Where(c => c.Id==grant.CaseId
                        && c.Status=="open")
                    .Select(c => new {
                        c.Id,c.ReferralDate,c.Status
                    }).SingleOrDefaultAsync(ct);

                if (current is null)
                    return null;

                // Deliberately not the ordinary case-history
                // projection. No documents, notes, participants,
                // clinical evidence or financial records.
                var deadlines=await db.Tasks.AsNoTracking()
                    .Where(t => t.CaseId==grant.CaseId
                        && t.Status!="closed"
                        && (t.Kind=="confirm_first_visit"
                            || t.Kind=="coordinator_followup"))
                    .OrderBy(t => t.DueAt)
                    .ThenBy(t => t.Id)
                    .Select(t => new EmergencyDeadline(
                        t.Id,t.ServiceId,t.Kind,t.DueAt,t.Status))
                    .ToArrayAsync(ct);

                now=await EmergencyNowAsync(db,ct);

                if (grant.ExpiresAt<=now)
                {
                    await ExpireEmergencyAsync(db,now,ct);
                    return null;
                }

                AddAudit(
                    db,identity,"emergency_access_used",
                    "emergency_grant",grant.Id,
                    Hash(new {
                        grant.Id,grant.CaseId,grant.Scope,
                        knownAt=now,
                        taskIds=deadlines.Select(t => t.Id)
                    }),now);

                return new EmergencySummary(
                    grant.Id,current.Id,current.ReferralDate,
                    current.Status,grant.ExpiresAt,now,deadlines);
            },ct);
    }
}
