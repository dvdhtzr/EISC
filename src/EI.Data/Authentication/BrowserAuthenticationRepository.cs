using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EI.Data.Authentication;

public sealed record BrowserSessionTokens(
    string SessionToken,
    string CsrfToken);

public sealed record BrowserAccount(
    string ActorId,
    string AgencyId,
    string[] Roles);

/// <summary>
/// Trusted hosting service only. No HTTP endpoint or clinical authorization.
/// Single-agency authentication is serialized using a transaction-scoped
/// advisory lock, including attempt admission and MFA replay consumption.
/// </summary>
public sealed class BrowserAuthenticationRepository : IDisposable
{
    private readonly string _connectionString;
    private readonly string _agency;
    private readonly byte[] _key;
    private readonly string _dummyHash;
    private bool _disposed;

    public BrowserAuthenticationRepository(
        string connectionString,
        string agency,
        ReadOnlySpan<byte> key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agency);

        if (key.Length != 32)
            throw new ArgumentException("Invalid authentication key.");

        var settings = new NpgsqlConnectionStringBuilder(connectionString);

        if (settings.Host is not ("db" or "localhost" or "127.0.0.1"))
            throw new ArgumentException("Only local database access is permitted.");

        settings.IncludeErrorDetail = false;
        settings.Enlist = false;
        settings.NoResetOnClose = false;

        _connectionString = settings.ConnectionString;
        _agency = agency;
        _dummyHash = LocalCredentialCrypto.HashPassword(
            LocalCredentialCrypto.NewToken());
        _key = key.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CryptographicOperations.ZeroMemory(_key);
    }

    /// <summary>
    /// Trusted administrator host operation. Credential material is generated
    /// and protected in-process and is never returned to the caller.
    /// </summary>
    public async Task<bool> ProvisionAccountAsync(
        string administratorActorId,
        string actorId,
        string username,
        string role,
        string password,
        byte[] totpSecret,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (totpSecret.Length != 20)
            throw new ArgumentException("Invalid TOTP seed.", nameof(totpSecret));
        if (password.Length < 15)
            throw new ArgumentException("Password must contain at least 15 characters.", nameof(password));

        var hash = LocalCredentialCrypto.HashPassword(password);
        var envelope = LocalCredentialCrypto.ProtectTotp(
            _key, totpSecret, _agency, actorId);

        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var scope = new NpgsqlCommand(
            "SELECT set_config('eisc.agency_id',@agency,true)", db);
        scope.Parameters.AddWithValue("agency", _agency);
        await scope.ExecuteNonQueryAsync(ct);

        await using var command = new NpgsqlCommand("""
            SELECT eisc_admin_create_account(
                @agency,@administrator,@actor,@username,@role,@hash,@secret)
            """, db);
        command.Parameters.AddWithValue("agency", _agency);
        command.Parameters.AddWithValue("administrator", administratorActorId);
        command.Parameters.AddWithValue("actor", actorId);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.AddWithValue("secret", envelope);
        return (await command.ExecuteScalarAsync(ct)) is true;
    }

    public async Task<bool> ReenrollAccountAsync(
        string administratorActorId, string actorId, string username,
        string password, byte[] totpSecret, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (totpSecret.Length != 20) throw new ArgumentException("Invalid TOTP seed.", nameof(totpSecret));
        if (password.Length < 15 || password.Length > 1024) throw new ArgumentException("Invalid password.", nameof(password));
        var hash = LocalCredentialCrypto.HashPassword(password);
        var envelope = LocalCredentialCrypto.ProtectTotp(_key, totpSecret, _agency, actorId);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var scope = new NpgsqlCommand("SELECT set_config('eisc.agency_id',@agency,true)", db);
        scope.Parameters.AddWithValue("agency", _agency); await scope.ExecuteNonQueryAsync(ct);
        await using var command = new NpgsqlCommand("SELECT eisc_admin_reenroll_account(@agency,@administrator,@actor,@username,@hash,@secret)", db);
        command.Parameters.AddWithValue("agency", _agency); command.Parameters.AddWithValue("administrator", administratorActorId);
        command.Parameters.AddWithValue("actor", actorId); command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("hash", hash); command.Parameters.AddWithValue("secret", envelope);
        return (await command.ExecuteScalarAsync(ct)) is true;
    }

    private sealed record Account(
        string Id,
        string Hash,
        string Secret,
        string[] Roles)
    {
        public string Stamp =>
            Digest(JsonSerializer.Serialize(new[] { Hash, Secret }));
    }

    private static string Digest(string text) =>
        Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool EqualHash(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(left),
            Encoding.ASCII.GetBytes(right));

    private sealed class Tx(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        private NpgsqlCommand Command(
            string sql,
            (string Name, object Value)[] parameters)
        {
            var cmd = new NpgsqlCommand(sql, connection, transaction);

            foreach (var (name,value) in parameters)
                cmd.Parameters.AddWithValue(name,value);

            return cmd;
        }

        public async Task<object?> Scalar(
            string sql,
            params (string Name,object Value)[] parameters)
        {
            await using var cmd = Command(sql,parameters);
            var result = await cmd.ExecuteScalarAsync(ct);

            return result is DBNull ? null : result;
        }

        public async Task<int> Execute(
            string sql,
            params (string Name,object Value)[] parameters)
        {
            await using var cmd = Command(sql,parameters);
            return await cmd.ExecuteNonQueryAsync(ct);
        }

        public async Task<T?> Read<T>(
            string sql,
            Func<NpgsqlDataReader,T> map,
            params (string Name,object Value)[] parameters)
            where T : class
        {
            await using var cmd = Command(sql,parameters);
            await using var reader = await cmd.ExecuteReaderAsync(ct);

            if (!await reader.ReadAsync(ct))
                return null;

            var result = map(reader);

            if (await reader.ReadAsync(ct))
                throw new InvalidOperationException(
                    "Ambiguous authentication state.");

            return result;
        }
    }

    private async Task<T> Transaction<T>(
        Func<Tx,Task<T>> action,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed,this);

        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);

        await using var transaction =
            await db.BeginTransactionAsync(ct);

        var tx = new Tx(db,transaction,ct);

        if (await tx.Scalar("""
            SELECT NOT r.rolsuper
                AND NOT r.rolbypassrls
                AND NOT r.rolcreaterole
                AND NOT r.rolcreatedb
                AND NOT r.rolreplication
                AND pg_has_role(
                    current_user,'eisc_runtime','MEMBER')
                AND NOT has_schema_privilege(
                    current_user,'public','CREATE')
                AND NOT has_table_privilege(
                    current_user,'user_account','UPDATE')
                AND NOT has_table_privilege(
                    current_user,'assignment','UPDATE')
                AND NOT EXISTS (
                    SELECT 1
                    FROM pg_class c
                    JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE n.nspname='public'
                      AND c.relname IN (
                        'user_account','assignment','audit_event',
                        'browser_auth_throttle','browser_totp_replay',
                        'browser_auth_challenge','browser_session')
                      AND pg_has_role(
                        current_user,c.relowner,'MEMBER'))
            FROM pg_roles r WHERE rolname=current_user
            """) is not true)
        {
            throw new UnauthorizedAccessException(
                "Invalid runtime principal.");
        }

        await tx.Scalar(
            "SELECT set_config('eisc.agency_id',@agency,true)",
            ("agency",_agency));

        await tx.Execute("SET LOCAL lock_timeout = '10s'");

        await tx.Scalar("""
            SELECT pg_advisory_xact_lock(
                hashtextextended(@name,0))
            """,
            ("name","eisc:browser-auth:"+_agency));

        var result = await action(tx);

        await transaction.CommitAsync(ct);

        return result;
    }

    // Fixed windows are intentionally conservative.
    // Unknown usernames use the same bounded agency bucket.
    private async Task<bool> Admit(
        Tx tx,
        string bucket,
        int limit,
        int seconds)
    {
        var result = await tx.Scalar("""
            INSERT INTO browser_auth_throttle(
                agency_id,bucket,window_start,attempts)
            VALUES (@agency,@bucket,clock_timestamp(),1)
            ON CONFLICT (agency_id,bucket) DO UPDATE SET
                attempts=CASE
                    WHEN browser_auth_throttle.window_start
                        + make_interval(secs=>@seconds)
                        <= clock_timestamp()
                    THEN 1
                    ELSE least(
                        browser_auth_throttle.attempts+1,
                        @limit+1)
                    END,
                window_start=CASE
                    WHEN browser_auth_throttle.window_start
                        + make_interval(secs=>@seconds)
                        <= clock_timestamp()
                    THEN clock_timestamp()
                    ELSE browser_auth_throttle.window_start
                    END
            RETURNING attempts <= @limit
            """,
            ("agency",_agency),
            ("bucket",bucket),
            ("seconds",seconds),
            ("limit",limit));

        return result is true;
    }

    private Task<Account?> ReadAccount(
        Tx tx,
        string value,
        bool byId) =>
        tx.Read("""
            SELECT id,argon2_hash,totp_secret,roles
            FROM user_account
            WHERE agency_id=@agency
              AND disabled_at IS NULL
              AND argon2_hash IS NOT NULL
              AND totp_secret IS NOT NULL
              AND cardinality(roles)>0
              AND (
                (@by_id AND id=@value)
                OR (NOT @by_id AND username=@value))
            """,
            r=>new Account(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetFieldValue<string[]>(3)),
            ("agency",_agency),
            ("by_id",byId),
            ("value",value));

    private Task<int> Audit(
        Tx tx,
        string actor,
        string action) =>
        tx.Execute("""
            INSERT INTO audit_event(
                agency_id,id,actor_id,purpose,action,
                target_kind,target_id,"at",
                request_hash,created_by,created_at)
            VALUES (
                @agency,@id,@actor,'authentication',@action,
                'user_account',@actor,clock_timestamp(),
                @hash,@actor,clock_timestamp())
            """,
            ("agency",_agency),
            ("id",Guid.NewGuid().ToString("N")),
            ("actor",actor),
            ("action",action),
            ("hash",Digest(
                action+":"+Guid.NewGuid().ToString("N"))));

    public Task<string?> BeginAsync(
        string? username,
        string? password,
        CancellationToken ct=default) =>
        Transaction<string?>(async tx =>
    {
        if (!await Admit(tx,"password:agency",60,60))
            return null;

        var valid =
            username is { Length: >0 and <=128 }
            && password is { Length: >0 and <=1024 };

        var account = valid
            ? await ReadAccount(tx,username!,false)
            : null;

        if (account is not null &&
            !await Admit(
                tx,"password:"+Digest(account.Id),8,300))
        {
            return null;
        }

        // Seed placeholders remain unusable as browser credentials.
        var enrolled =
            account is not null
            && account.Hash.StartsWith(
                "$argon2id$v=19$m=65536,t=3,p=1$",
                StringComparison.Ordinal)
            && account.Secret.StartsWith(
                "totp-v1:",
                StringComparison.Ordinal);

        var verified = LocalCredentialCrypto.VerifyPassword(
            valid ? password! : "invalid",
            enrolled ? account!.Hash : _dummyHash);

        if (!valid || !enrolled || !verified || account is null)
        {
            if (account is not null)
                await Audit(
                    tx,account.Id,"browser_password_rejected");

            return null;
        }

        var token = LocalCredentialCrypto.NewToken();

        await tx.Execute("""
            INSERT INTO browser_auth_challenge(
                agency_id,token_hash,actor_id,
                credential_stamp,created_at,expires_at)
            VALUES (
                @agency,@hash,@actor,@stamp,
                clock_timestamp(),
                clock_timestamp()+interval '3 minutes')
            """,
            ("agency",_agency),
            ("hash",LocalCredentialCrypto.HashToken(
                token,"challenge")!),
            ("actor",account.Id),
            ("stamp",account.Stamp));

        return token;
    },ct);

    private sealed record Challenge(
        string ActorId,
        string Stamp);

    public Task<BrowserSessionTokens?> CompleteAsync(
        string? challengeToken,
        string? code,
        CancellationToken ct=default) =>
        Transaction<BrowserSessionTokens?>(async tx =>
    {
        if (!await Admit(tx,"mfa:agency",60,60))
            return null;

        var hash = LocalCredentialCrypto.HashToken(
            challengeToken,"challenge");

        if (hash is null)
            return null;

        // Consume even when the supplied OTP is wrong.
        var challenge = await tx.Read("""
            UPDATE browser_auth_challenge
            SET consumed_at=clock_timestamp()
            WHERE agency_id=@agency
              AND token_hash=@hash
              AND consumed_at IS NULL
              AND expires_at>clock_timestamp()
            RETURNING actor_id,credential_stamp
            """,
            r=>new Challenge(
                r.GetString(0),r.GetString(1)),
            ("agency",_agency),
            ("hash",hash));

        if (challenge is null)
            return null;

        var account = await ReadAccount(
            tx,challenge.ActorId,true);

        if (account is null ||
            !EqualHash(account.Stamp,challenge.Stamp))
        {
            return null;
        }

        if (!await Admit(
            tx,"mfa:"+Digest(account.Id),8,300))
        {
            return null;
        }

        byte[]? secret = null;
        long? matched = null;

        try
        {
            secret = LocalCredentialCrypto.UnprotectTotp(
                _key,account.Secret,_agency,account.Id);

            var seconds = await tx.Scalar(
                "SELECT floor(extract(epoch FROM clock_timestamp()))::bigint");

            if (seconds is not long unixSeconds)
                throw new InvalidOperationException(
                    "Unexpected database time.");

            var now = DateTimeOffset.FromUnixTimeSeconds(
                unixSeconds);

            matched = LocalCredentialCrypto.MatchTotp(
                secret,code,now);
        }
        catch (CryptographicException) { }
        catch (FormatException) { }
        finally
        {
            if (secret is not null)
                CryptographicOperations.ZeroMemory(secret);
        }

        if (matched is null ||
            await tx.Scalar("""
                INSERT INTO browser_totp_replay(
                    agency_id,actor_id,last_step)
                VALUES (@agency,@actor,@step)
                ON CONFLICT (agency_id,actor_id)
                DO UPDATE SET last_step=excluded.last_step
                WHERE browser_totp_replay.last_step
                    <excluded.last_step
                RETURNING last_step
                """,
                ("agency",_agency),
                ("actor",account.Id),
                ("step",matched.Value)) is null)
        {
            await Audit(
                tx,account.Id,"browser_mfa_rejected");

            return null;
        }

        var session = LocalCredentialCrypto.NewToken();
        var csrf = LocalCredentialCrypto.NewToken();

        await tx.Execute("""
            INSERT INTO browser_session(
                agency_id,token_hash,csrf_hash,actor_id,
                credential_stamp,created_at,last_seen_at,
                absolute_expires_at)
            SELECT
                @agency,@hash,@csrf,@actor,@stamp,
                t,t,t+interval '8 hours'
            FROM (SELECT clock_timestamp() AS t) s
            """,
            ("agency",_agency),
            ("hash",LocalCredentialCrypto.HashToken(
                session,"session")!),
            ("csrf",LocalCredentialCrypto.HashToken(
                csrf,"csrf")!),
            ("actor",account.Id),
            ("stamp",account.Stamp));

        await Audit(
            tx,account.Id,"browser_session_established");

        return new BrowserSessionTokens(session,csrf);
    },ct);

    private sealed record Session(
        string ActorId,
        string Stamp,
        string CsrfHash);

    private async Task<Account?> ReadSession(
        Tx tx,
        string hash,
        string? csrfToken,
        bool mutation)
    {
        var session = await tx.Read("""
            SELECT actor_id,credential_stamp,csrf_hash
            FROM browser_session
            WHERE agency_id=@agency
              AND token_hash=@hash
              AND revoked_at IS NULL
              AND absolute_expires_at>clock_timestamp()
              AND last_seen_at+interval '30 minutes'
                  >clock_timestamp()
            """,
            r=>new Session(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2)),
            ("agency",_agency),
            ("hash",hash));

        if (session is null)
            return null;

        if (mutation)
        {
            var csrf = LocalCredentialCrypto.HashToken(
                csrfToken,"csrf");

            if (csrf is null ||
                !EqualHash(csrf,session.CsrfHash))
            {
                return null;
            }
        }

        var account = await ReadAccount(
            tx,session.ActorId,true);

        return account is not null
            && EqualHash(account.Stamp,session.Stamp)
            ? account
            : null;
    }

    // Only trusted HTTP composition may select whether an
    // operation is a mutation. This is not case authorization.
    public Task<BrowserAccount?> ValidateAsync(
        string? token,
        string? csrfToken,
        bool mutation,
        CancellationToken ct=default) =>
        Transaction<BrowserAccount?>(async tx =>
    {
        var hash = LocalCredentialCrypto.HashToken(
            token,"session");

        if (hash is null)
            return null;

        var account = await ReadSession(
            tx,hash,csrfToken,mutation);

        if (account is null)
            return null;

        var count = await tx.Execute("""
            UPDATE browser_session
            SET last_seen_at=statement_timestamp()
            WHERE agency_id=@agency
              AND token_hash=@hash
              AND revoked_at IS NULL
              AND absolute_expires_at>statement_timestamp()
              AND last_seen_at+interval '30 minutes'
                  >statement_timestamp()
            """,
            ("agency",_agency),
            ("hash",hash));

        return count == 1
            ? new BrowserAccount(
                account.Id,_agency,account.Roles)
            : null;
    },ct);

    public Task<bool> LogoutAsync(
        string? token,
        string? csrfToken,
        CancellationToken ct=default) =>
        Transaction(async tx =>
    {
        var hash = LocalCredentialCrypto.HashToken(
            token,"session");

        if (hash is null)
            return false;

        var account = await ReadSession(
            tx,hash,csrfToken,true);

        if (account is null)
            return false;

        var count = await tx.Execute("""
            UPDATE browser_session
            SET revoked_at=clock_timestamp()
            WHERE agency_id=@agency
              AND token_hash=@hash
              AND revoked_at IS NULL
            """,
            ("agency",_agency),
            ("hash",hash));

        if (count != 1)
            return false;

        await Audit(
            tx,account.Id,"browser_session_revoked");

        return true;
    },ct);
}
