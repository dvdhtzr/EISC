using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Npgsql;

namespace EI.Data.Authentication;

/// <summary>
/// Offline operator provisioning. Never exposed through
/// browser routes or the normal runtime database principal.
/// </summary>
public static class LocalAccountProvisioner
{
    private static readonly string[] AllowedRoles =
    [
        "admin",
        "coordinator",
        "evaluator",
        "supervisor",
        "biller",
        "privacy_lead"
    ];

    private static void RequireIdentifier(
        string value,
        string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        if (!Regex.IsMatch(
            value, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,79}\z", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            throw new ArgumentException(
                "Invalid account identifier.",name);
        }
    }

    public static async Task ProvisionAsync(
        string connectionString,
        string agency,
        string actorId,
        string username,
        string? newAccountRole,
        string password,
        byte[] secret,
        byte[] key,
        CancellationToken ct=default)
    {
        RequireIdentifier(agency,nameof(agency));
        RequireIdentifier(actorId,nameof(actorId));
        RequireIdentifier(username,nameof(username));

        ArgumentNullException.ThrowIfNull(password);

        if (password.Length < 15)
            throw new ArgumentException(
                "Password must contain at least 15 characters.");

        if (newAccountRole is not null &&
            !AllowedRoles.Contains(
                newAccountRole,StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "Unsupported account role.");
        }

        var settings =
            new NpgsqlConnectionStringBuilder(connectionString);

        if (settings.Host is not (
            "db" or "localhost" or "127.0.0.1"))
        {
            throw new ArgumentException(
                "Only the local EISC database is permitted.");
        }

        settings.IncludeErrorDetail=false;
        settings.Enlist=false;
        settings.NoResetOnClose=false;
        settings.Pooling=false;

        await using var db =
            new NpgsqlConnection(settings.ConnectionString);

        await db.OpenAsync(ct);

        await using var tx =
            await db.BeginTransactionAsync(ct);

        async Task<object?> Scalar(
            string sql,
            params (string Name,object Value)[] parameters)
        {
            await using var command =
                new NpgsqlCommand(sql,db,tx);

            foreach (var (name,value) in parameters)
                command.Parameters.AddWithValue(name,value);

            return await command.ExecuteScalarAsync(ct);
        }

        async Task<int> Execute(
            string sql,
            params (string Name,object Value)[] parameters)
        {
            await using var command =
                new NpgsqlCommand(sql,db,tx);

            foreach (var (name,value) in parameters)
                command.Parameters.AddWithValue(name,value);

            return await command.ExecuteNonQueryAsync(ct);
        }

        // Deliberately unavailable to the ordinary runtime login.
        // This command requires a trusted offline database operator.
        if (await Scalar("""
            SELECT rolsuper
            FROM pg_roles
            WHERE rolname=current_user
            """) is not true)
        {
            throw new UnauthorizedAccessException(
                "Offline database operator privileges required.");
        }

        await Scalar(
            "SELECT set_config('eisc.agency_id',@agency,true)",
            ("agency",agency));

        await Scalar("""
            SELECT pg_advisory_xact_lock(
                hashtextextended(@name,0))
            """,
            ("name","eisc:browser-auth:"+agency));

        if (await Scalar("""
            SELECT EXISTS(
                SELECT 1 FROM agency
                WHERE id=@agency AND agency_id=@agency)
            """,
            ("agency",agency)) is not true)
        {
            throw new InvalidOperationException(
                "Configured agency does not exist.");
        }

        var hash =
            LocalCredentialCrypto.HashPassword(password);

        var envelope =
            LocalCredentialCrypto.ProtectTotp(
                key,secret,agency,actorId);

        if (newAccountRole is not null)
        {
            // New account creation is explicit.
            // No upsert may accidentally replace another identity.
            if (await Scalar("""
                SELECT EXISTS(
                    SELECT 1 FROM user_account
                    WHERE agency_id=@agency
                      AND (id=@actor OR username=@username))
                """,
                ("agency",agency),
                ("actor",actorId),
                ("username",username)) is true)
            {
                throw new InvalidOperationException(
                    "Account identifier or username already exists.");
            }

            var personId = "AUTH-PERSON-"+actorId;

            await Execute("""
                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    display_name,created_by,created_at)
                VALUES (
                    @agency,@person,'staff',false,
                    @username,current_user,clock_timestamp())
                """,
                ("agency",agency),
                ("person",personId),
                ("username",username));

            await Execute("""
                INSERT INTO user_account(
                    agency_id,id,person_id,username,
                    argon2_hash,totp_secret,roles,
                    created_by,created_at)
                VALUES (
                    @agency,@actor,@person,@username,
                    @hash,@secret,ARRAY[@role],
                    current_user,clock_timestamp())
                """,
                ("agency",agency),
                ("actor",actorId),
                ("person",personId),
                ("username",username),
                ("hash",hash),
                ("secret",envelope),
                ("role",newAccountRole));
        }
        else
        {
            // Explicit enrollment or recovery of an existing
            // account preserves its person, roles and assignments.
            var changed = await Execute("""
                UPDATE user_account
                SET argon2_hash=@hash,
                    totp_secret=@secret,
                    disabled_at=NULL
                WHERE agency_id=@agency
                  AND id=@actor
                  AND username=@username
                """,
                ("agency",agency),
                ("actor",actorId),
                ("username",username),
                ("hash",hash),
                ("secret",envelope));

            if (changed != 1)
                throw new InvalidOperationException(
                    "Exact existing account not found.");
        }

        // The audit schema requires an account actor FK.
        // For this offline operation, actor_id identifies the
        // affected account; created_by identifies the DB operator.
        // No claim of prior interactive account authentication.
        await Execute("""
            INSERT INTO audit_event(
                agency_id,id,actor_id,purpose,action,
                target_kind,target_id,"at",
                request_hash,created_by,created_at)
            VALUES (
                @agency,@id,@actor,'operator_provisioning',
                @action,'user_account',@actor,
                clock_timestamp(),@receipt,
                current_user,clock_timestamp())
            """,
            ("agency",agency),
            ("id",Guid.NewGuid().ToString("N")),
            ("actor",actorId),
            ("action",newAccountRole is null
                ? "browser_credentials_reenrolled"
                : "browser_account_provisioned"),
            ("receipt",Convert.ToHexStringLower(
                RandomNumberGenerator.GetBytes(32))));

        await tx.CommitAsync(ct);
    }
}
