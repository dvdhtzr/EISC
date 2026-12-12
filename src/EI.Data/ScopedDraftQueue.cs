using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace EI.Data;

/// <summary>
/// Disabled-AI admission and terminal queue disposition.
/// No runtime method can enqueue a model job.
///
/// Terminal decisions and audit records are append-only.
/// Each disposition and its audit commit together.
/// </summary>
public sealed class ScopedDraftQueue
{
    private readonly string _connectionString;
    private readonly string _agencyId;

    public ScopedDraftQueue(
        string connectionString,
        string agencyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);

        var settings =
            new NpgsqlConnectionStringBuilder(connectionString);

        if (settings.Host is not (
            "db" or "localhost" or "127.0.0.1"))
            throw new ArgumentException(
                "Only the local EISC database is permitted.");

        settings.IncludeErrorDetail = false;
        settings.Enlist = false;
        settings.NoResetOnClose = false;

        _connectionString = settings.ConnectionString;
        _agencyId = agencyId;
    }

    private static string Hash(params string[] values) =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(values)))
            .ToLowerInvariant();

    private sealed class Session(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        private NpgsqlCommand Command(
            string sql,
            (string Name, object Value)[] parameters)
        {
            var command = new NpgsqlCommand(
                sql, connection, transaction);

            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);

            return command;
        }

        public async Task<object?> ScalarAsync(
            string sql,
            params (string Name, object Value)[] parameters)
        {
            await using var command = Command(sql, parameters);

            var result = await command.ExecuteScalarAsync(
                cancellationToken);

            return result is DBNull ? null : result;
        }

        public async Task ExecuteAsync(
            string sql,
            params (string Name, object Value)[] parameters)
        {
            await using var command = Command(sql, parameters);

            await command.ExecuteNonQueryAsync(
                cancellationToken);
        }
    }

    private async Task<T> TransactionAsync<T>(
        Func<Session, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        await using var connection =
            new NpgsqlConnection(_connectionString);

        await connection.OpenAsync(cancellationToken);

        await using var transaction =
            await connection.BeginTransactionAsync(
                cancellationToken);

        var session = new Session(
            connection, transaction, cancellationToken);

        var permitted = await session.ScalarAsync("""
            SELECT (
                NOT r.rolsuper
                AND NOT r.rolbypassrls
                AND NOT r.rolcreaterole
                AND NOT r.rolcreatedb
                AND NOT r.rolreplication
                AND pg_has_role(
                    current_user,'eisc_runtime','MEMBER')
                AND NOT has_schema_privilege(
                    current_user,'public','CREATE')
                AND NOT EXISTS (
                    SELECT 1
                    FROM pg_class c
                    JOIN pg_namespace n
                      ON n.oid = c.relnamespace
                    WHERE n.nspname = 'public'
                      AND c.relname IN (
                        'draft_job','draft_decision',
                        'audit_event','event','user_account',
                        'assignment')
                      AND pg_has_role(
                        current_user,c.relowner,'MEMBER')
                )
                AND NOT has_table_privilege(
                    current_user,'draft_job','INSERT')
            )
            FROM pg_roles r
            WHERE r.rolname = current_user
            """);

        if (permitted is not true)
            throw new UnauthorizedAccessException(
                "Database principal is not an authorized runtime principal.");

        await session.ExecuteAsync(
            "SELECT set_config('eisc.agency_id',@agency,true)",
            ("agency", _agencyId));

        // Serialize decisions with accepted agency history.
        // No mutable queue claim or lease is needed for this
        // short deterministic, model-free transaction.
        await session.ExecuteAsync(
            """
            SELECT pg_advisory_xact_lock(
                hashtextextended(@lock_name,0))
            """,
            ("lock_name", "eisc:history:" + _agencyId));

        var result = await operation(session);

        await transaction.CommitAsync(cancellationToken);

        return result;
    }

    private async Task RecordAsync(
        Session session,
        string id,
        string? jobId,
        string disposition,
        string requestHash,
        string actorId,
        string purpose,
        string auditAction)
    {
        await session.ExecuteAsync(
            """
            INSERT INTO draft_decision (
                agency_id,id,job_id,disposition,
                reason,request_hash,created_by,created_at)
            VALUES (
                @agency,@id,NULLIF(@job_id,''),
                @disposition,'ai_disabled',
                @hash,@actor,clock_timestamp())
            """,
            ("agency", _agencyId),
            ("id", id),
            ("job_id", jobId ?? ""),
            ("disposition", disposition),
            ("hash", requestHash),
            ("actor", actorId));

        await session.ExecuteAsync(
            """
            INSERT INTO audit_event (
                agency_id,id,actor_id,purpose,action,
                target_kind,target_id,"at",
                request_hash,created_by,created_at)
            VALUES (
                @agency,@audit_id,@actor,@purpose,@action,
                'draft_workflow',@target,clock_timestamp(),
                @hash,@actor,clock_timestamp())
            """,
            ("agency", _agencyId),
            ("audit_id", Guid.NewGuid().ToString("N")),
            ("actor", actorId),
            ("purpose", purpose),
            ("action", auditAction),
            ("target", jobId ?? id),
            ("hash", requestHash));
    }

    public Task<bool> RejectAdmissionAsync(
        RepositoryIdentity identity,
        string caseId,
        string eventId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        if (idempotencyKey.Length > 200)
            throw new ArgumentException(
                "Idempotency key is too long.");

        if (identity.AgencyId != _agencyId ||
            identity.Purpose != "coordination")
            throw new UnauthorizedAccessException(
                "Draft admission access denied.");

        return TransactionAsync(async session =>
        {
            var authorized = await session.ScalarAsync(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM user_account u
                    JOIN assignment a
                      ON a.agency_id = u.agency_id
                     AND a.agency_user_id = u.id
                    WHERE u.id = @actor
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'coordinator' = ANY(u.roles)
                      AND a.case_id = @case_id
                      AND a.role = 'coordinator'
                      AND a.scope = 'events'
                      AND a."start" <= clock_timestamp()
                      AND (
                        a."end" IS NULL OR
                        a."end" > clock_timestamp())
                )
                """,
                ("actor", identity.ActorId),
                ("case_id", caseId));

            if (authorized is not true)
                throw new UnauthorizedAccessException(
                    "Case drafting access denied.");

            var id = Hash(
                "draft-admission-v1",
                _agencyId,
                identity.ActorId,
                idempotencyKey);

            var requestHash = Hash(
                "ai-disabled-v1",
                _agencyId,
                identity.ActorId,
                caseId,
                eventId);

            var retained = await session.ScalarAsync(
                """
                SELECT request_hash
                FROM draft_decision
                WHERE id = @id
                  AND disposition = 'admission_rejected'
                """,
                ("id", id));

            if (retained is string previous)
            {
                if (previous != requestHash)
                    throw new InvalidOperationException(
                        "Conflicting draft admission request.");

                return false;
            }

            var currentEvent = await session.ScalarAsync(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM event e
                    WHERE e.id = @event_id
                      AND e.case_id = @case_id
                      AND NOT EXISTS (
                        SELECT 1
                        FROM event successor
                        WHERE successor.agency_id = e.agency_id
                          AND successor.case_id = e.case_id
                          AND successor.prev_event_id = e.id
                      )
                )
                """,
                ("event_id", eventId),
                ("case_id", caseId));

            if (currentEvent is not true)
                throw new InvalidOperationException(
                    "Source event is unavailable or stale.");

            await RecordAsync(
                session, id, null,
                "admission_rejected",
                requestHash,
                identity.ActorId,
                "coordination",
                "draft_admission_rejected_ai_disabled");

            return true;
        }, cancellationToken);
    }

    public Task<bool> DropNextAsync(
        string workerActorId,
        Func<string, CancellationToken, Task<bool>> evaluateDisabled,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            workerActorId);

        ArgumentNullException.ThrowIfNull(evaluateDisabled);

        return TransactionAsync(async session =>
        {
            // This is a noninteractive system account, not a
            // human login. Its role cannot authorize user tools.
            var worker = await session.ScalarAsync(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM user_account
                    WHERE id = @actor
                      AND disabled_at IS NOT NULL
                      AND argon2_hash IS NULL
                      AND totp_secret IS NULL
                      AND roles = ARRAY['workflow_worker']::text[]
                )
                """,
                ("actor", workerActorId));

            if (worker is not true)
                throw new UnauthorizedAccessException(
                    "Worker system identity is not provisioned.");

            var candidate = await session.ScalarAsync("""
                SELECT j.id
                FROM draft_job j
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM draft_decision d
                    WHERE d.agency_id = j.agency_id
                      AND d.job_id = j.id
                )
                ORDER BY j.created_at,j.id
                LIMIT 1
                """);

            if (candidate is not string jobId)
                return false;

            // This callback executes the actual MAF disabled
            // policy. It never performs model inference.
            if (!await evaluateDisabled(
                    jobId, cancellationToken))
                throw new InvalidOperationException(
                    "Drafting policy did not fail closed.");

            cancellationToken.ThrowIfCancellationRequested();

            var id = Hash(
                "draft-drop-v1", _agencyId, jobId);

            await RecordAsync(
                session,
                id,
                jobId,
                "dropped",
                Hash("ai-disabled-v1", _agencyId, jobId),
                workerActorId,
                "system_workflow",
                "draft_job_dropped_ai_disabled");

            return true;
        }, cancellationToken);
    }
}