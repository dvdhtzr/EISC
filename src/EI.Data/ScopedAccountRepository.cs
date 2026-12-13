using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

/// <summary>
/// Resolves current account roles after transport authentication.
/// Never returns credential material.
/// </summary>
public sealed class ScopedAccountRepository
{
    private readonly DbContextOptions<EiscDbContext> _options;

    public string AgencyId { get; }

    public ScopedAccountRepository(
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

        AgencyId = agencyId;

        _options = new DbContextOptionsBuilder<EiscDbContext>()
            .UseNpgsql(settings.ConnectionString)
            .Options;
    }

    public async Task<string[]> ReadActiveRolesAsync(
        string actorId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);

        await using var db =
            new EiscDbContext(_options, AgencyId);

        await using var transaction =
            await db.Database.BeginTransactionAsync(
                cancellationToken);

        var permitted =
            await db.Database.SqlQueryRaw<bool>(
                """
                SELECT (
                    NOT r.rolsuper
                    AND NOT r.rolbypassrls
                    AND NOT r.rolcreaterole
                    AND NOT r.rolcreatedb
                    AND NOT r.rolreplication
                    AND pg_has_role(
                        current_user, 'eisc_runtime', 'MEMBER')
                    AND NOT has_schema_privilege(
                        current_user, 'public', 'CREATE')
                    AND NOT EXISTS (
                        SELECT 1
                        FROM pg_class c
                        JOIN pg_namespace n
                          ON n.oid = c.relnamespace
                        WHERE n.nspname = 'public'
                          AND c.relname IN (
                            'agency','user_account','assignment',
                            'case','audit_event')
                          AND pg_has_role(
                            current_user,c.relowner,'MEMBER')
                    )
                ) AS "Value"
                FROM pg_roles r
                WHERE r.rolname = current_user
                """).SingleAsync(cancellationToken);

        if (!permitted)
            throw new UnauthorizedAccessException(
                "Database principal is not a runtime principal.");

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('eisc.agency_id', {AgencyId}, true)",
            cancellationToken);

        var roles = await db.UserAccounts
            .AsNoTracking()
            .Where(x =>
                x.Id == actorId &&
                x.DisabledAt == null &&
                x.Argon2Hash != null &&
                x.TotpSecret != null)
            .Select(x => x.Roles)
            .SingleOrDefaultAsync(cancellationToken);

        if (roles is null || roles.Length == 0)
            throw new UnauthorizedAccessException(
                "Account is unavailable.");

        await transaction.CommitAsync(cancellationToken);

        return roles.ToArray();
    }
}