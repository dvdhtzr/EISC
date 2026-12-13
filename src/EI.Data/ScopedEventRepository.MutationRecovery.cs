using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

// Internal server-side envelope. Never serialize this complete
// record directly as a browser recovery status response.
public sealed record PendingBrowserMutation(
    string RequestKey,string Path,string ExpectedVersion,
    string Payload,string State,int Attempts,
    int? StatusCode,DateTimeOffset CreatedAt);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions RecoveryJson =
        new(JsonSerializerDefaults.Web);

    private static (bool Billing,string TargetId) RecoveryTarget(
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (path.Length>1024 ||
            path.Contains('?') || path.Contains('#') ||
            path.Contains('\\') || path.Any(char.IsControl))
            throw new ArgumentException("Invalid recovery path.");

        var segments = path.Split('/');

        string Id(string value)
        {
            var id = Uri.UnescapeDataString(value);
            if (string.IsNullOrWhiteSpace(id) || id.Length>200 ||
                id is "." or ".." ||
                id.Contains('/') || id.Contains('\\') ||
                id.Contains('%') || id.Any(char.IsControl))
                throw new ArgumentException("Invalid target reference.");
            return id;
        }

        if (segments.Length<6 ||
            segments[0]!="" || segments[1]!="api" ||
            segments[2]!="workspace")
            throw new ArgumentException("Unsupported recovery path.");

        if (segments[3]=="cases")
        {
            if (segments.Length==6 && segments[5]=="contacts")
                return (false,Id(segments[4]));

            if (segments.Length==8 && segments[5]=="tasks" &&
                segments[7] is "completion-evidence" or "close")
            {
                _ = Id(segments[6]);
                return (false,Id(segments[4]));
            }
        }

        if (segments.Length==7 && segments[3]=="billing" &&
            segments[4]=="lines" &&
            segments[6] is "refresh" or "validate" or "hold" or
                "release" or "correct")
            return (true,Id(segments[5]));

        throw new ArgumentException("Unsupported recovery operation.");
    }

    private async Task<T> RecoveryTransaction<T>(
        RepositoryIdentity identity,
        Func<EiscDbContext,DateTimeOffset,Task<T>> operation,
        CancellationToken ct)
    {
        await using var db = Open(identity,"mutation_recovery");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db,ct);

        var active = await db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id==identity.ActorId &&
                u.DisabledAt==null && u.Argon2Hash!=null &&
                u.TotpSecret!=null &&
                (u.Roles.Contains("coordinator") ||
                 u.Roles.Contains("biller")),ct);

        if (!active)
            throw new UnauthorizedAccessException("Recovery access denied.");

        var result = await operation(db,now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task RequireRecoveryScope(
        EiscDbContext db,RepositoryIdentity identity,
        string path,DateTimeOffset now,CancellationToken ct)
    {
        var target = RecoveryTarget(path);

        if (!target.Billing)
        {
            await AuthorizeAsync(db,identity,target.TargetId,now,ct);
            return;
        }

        var allowed = await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM revenue_line l
                JOIN service s ON s.agency_id=l.agency_id
                    AND s.id=l.service_id AND s.case_id=l.case_id
                JOIN assignment a ON a.agency_id=l.agency_id
                    AND a.case_id=l.case_id
                JOIN user_account u ON u.agency_id=a.agency_id
                    AND u.id=a.agency_user_id
                WHERE l.agency_id={identity.AgencyId}
                    AND l.id={target.TargetId}
                    AND s.discipline='service_coordination'
                    AND a.agency_user_id={identity.ActorId}
                    AND a.role='biller' AND a.scope='billing'
                    AND a."start"<={now}
                    AND (a."end" IS NULL OR a."end">{now})
                    AND u.disabled_at IS NULL
                    AND u.argon2_hash IS NOT NULL
                    AND u.totp_secret IS NOT NULL
                    AND 'biller'=ANY(u.roles)
            ) AS "Value"
            """).SingleAsync(ct);

        if (!allowed)
            throw new UnauthorizedAccessException("Recovery access denied.");
    }

    private static async Task<PendingBrowserMutation?> CurrentRecovery(
        EiscDbContext db,RepositoryIdentity identity,CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'requestKey',request_key,
                'path',path,
                'expectedVersion',expected_version,
                'payload',payload,
                'state',state,
                'attempts',attempt_count,
                'statusCode',status_code,
                'createdAt',created_at
            )::text AS "Value"
            FROM browser_mutation_pending
            WHERE agency_id={identity.AgencyId}
                AND actor_id={identity.ActorId}
            """).SingleOrDefaultAsync(ct);

        return json is null ? null :
            JsonSerializer.Deserialize<PendingBrowserMutation>(
                json,RecoveryJson)
            ?? throw new InvalidOperationException("Recovery record invalid.");
    }

    private static void RecoveryAudit(
        EiscDbContext db,RepositoryIdentity identity,string action,
        PendingBrowserMutation entry,DateTimeOffset now)
    {
        var purpose = RecoveryTarget(entry.Path).Billing
            ? "billing" : "coordination";

        AddAudit(db,identity with { Purpose=purpose },action,
            "browser_mutation",entry.RequestKey,
            Hash(new {
                entry.RequestKey,entry.Path,entry.ExpectedVersion,
                entry.Payload,entry.State,entry.Attempts,entry.StatusCode
            }),now);
    }

    public Task<PendingBrowserMutation?> ReadRecoveryAsync(
        RepositoryIdentity identity,CancellationToken ct = default) =>
        RecoveryTransaction<PendingBrowserMutation?>(
            identity,async (db,now) =>
            {
                var current = await CurrentRecovery(db,identity,ct);
                if (current is not null)
                {
                    await RequireRecoveryScope(db,identity,current.Path,now,ct);
                    RecoveryAudit(db,identity,"browser_recovery_read",current,now);
                }
                return current;
            },ct);

    public Task<PendingBrowserMutation> PrepareRecoveryAsync(
        RepositoryIdentity identity,string key,string path,string version,
        string payload,CancellationToken ct = default)
    {
        var target = RecoveryTarget(path);

        if (string.IsNullOrWhiteSpace(key) || key.Length>200 ||
            key.Any(char.IsControl) || key.Contains(',') ||
            string.IsNullOrWhiteSpace(version) || version.Length>200)
            throw new ArgumentException("Invalid recovery identity.");

        var needsNew = !target.Billing &&
            !path.EndsWith("/close",StringComparison.Ordinal);

        if (needsNew ? version!="new" :
            !int.TryParse(version,NumberStyles.None,
                CultureInfo.InvariantCulture,out var revision) || revision<1)
            throw new ArgumentException("Invalid expected version.");

        if (payload is null || Encoding.UTF8.GetByteCount(payload)>1048576)
            throw new ArgumentException("Invalid recovery payload.");

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind!=JsonValueKind.Object)
                throw new ArgumentException("Object payload required.");
        }
        catch (JsonException)
        {
            throw new ArgumentException("Invalid recovery payload.");
        }

        return RecoveryTransaction(identity,async (db,now) =>
        {
            await RequireRecoveryScope(db,identity,path,now,ct);

            var existing = await CurrentRecovery(db,identity,ct);

            if (existing is not null)
            {
                if (existing.RequestKey!=key || existing.Path!=path ||
                    existing.ExpectedVersion!=version ||
                    existing.Payload!=payload)
                    throw new InvalidOperationException(
                        "Another recovery request remains outstanding.");

                return existing;
            }

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO browser_mutation_pending(
                    agency_id,actor_id,request_key,path,expected_version,
                    payload,created_by,created_at)
                VALUES(
                    {identity.AgencyId},{identity.ActorId},{key},{path},
                    {version},{payload},{identity.ActorId},{now})
                """,ct);

            var prepared = new PendingBrowserMutation(
                key,path,version,payload,"prepared",0,null,now);

            RecoveryAudit(db,identity,"browser_recovery_prepared",prepared,now);
            return prepared;
        },ct);
    }

    public Task<PendingBrowserMutation> BeginRecoveryAsync(
        RepositoryIdentity identity,string key,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct)
                ?? throw new InvalidOperationException("Recovery request unavailable.");

            if (current.RequestKey!=key ||
                current.State is not ("prepared" or "attempted"))
                throw new InvalidOperationException("Recovery request not executable.");

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            var next = current with {
                State="attempted",Attempts=checked(current.Attempts+1)
            };

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE browser_mutation_pending
                SET state='attempted',attempt_count={next.Attempts}
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            RecoveryAudit(db,identity,"browser_recovery_attempted",next,now);
            return next;
        },ct);

    public Task<bool> FinishRecoveryAsync(
        RepositoryIdentity identity,string key,int attempt,int status,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct);

            if (current is null || current.RequestKey!=key ||
                current.State!="attempted" ||
                attempt<1 || attempt>current.Attempts)
                return false;

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            var state = status==200 ? "confirmed" :
                attempt==1 && current.Attempts==1 &&
                status is 400 or 403 or 409 or 415 or 428 or 429
                    ? "rejected" : null;

            // After an uncertain attempt, a later rejection
            // cannot prove that the original attempt failed.
            if (state is null) return false;

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE browser_mutation_pending
                SET state={state},status_code={status}
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            RecoveryAudit(db,identity,"browser_recovery_settled",
                current with { State=state,StatusCode=status },now);

            return true;
        },ct);

    public Task<bool> AcknowledgeRecoveryAsync(
        RepositoryIdentity identity,string key,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct);

            if (current is null) return true;

            if (current.RequestKey!=key ||
                current.State is not ("confirmed" or "rejected"))
                throw new InvalidOperationException(
                    "Unresolved recovery request cannot be cleared.");

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            RecoveryAudit(db,identity,"browser_recovery_acknowledged",current,now);

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM browser_mutation_pending
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            return true;
        },ct);
}
