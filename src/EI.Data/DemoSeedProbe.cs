using Npgsql;

namespace EI.Data;

/// <summary>
/// Explains why a Demo Mode read was denied. Never grants access and
/// is constructed only when Demo Mode is enabled.
/// </summary>
public sealed class DemoSeedProbe(string connectionString)
{
    public const string SeedMissing = "demo_seed_missing";
    public const string AccountInactive = "demo_account_inactive";

    /// <returns>A problem code, or null when the seed is ready.</returns>
    public async Task<string?> FindProblemAsync(
        string agencyId,
        string actorId,
        CancellationToken ct = default)
    {
        try
        {
            await using var db = new NpgsqlConnection(connectionString);
            await db.OpenAsync(ct);
            await using var tx = await db.BeginTransactionAsync(ct);

            // Row-level security applies to this read as well.
            await using var scope = new NpgsqlCommand(
                "SELECT set_config('eisc.agency_id',@agency,true)", db, tx);
            scope.Parameters.AddWithValue("agency", agencyId);
            await scope.ExecuteNonQueryAsync(ct);

            await using var command = new NpgsqlCommand("""
                SELECT disabled_at IS NULL
                   AND argon2_hash IS NOT NULL
                   AND totp_secret IS NOT NULL
                FROM user_account
                WHERE agency_id=@agency AND id=@actor
                """, db, tx);
            command.Parameters.AddWithValue("agency", agencyId);
            command.Parameters.AddWithValue("actor", actorId);

            return await command.ExecuteScalarAsync(ct) switch
            {
                true => null,
                false => AccountInactive,
                _ => SeedMissing
            };
        }
        catch (PostgresException failure) when (
            failure.SqlState is
                PostgresErrorCodes.InvalidCatalogName or
                PostgresErrorCodes.UndefinedTable)
        {
            // The database, or its schema, was never created.
            return SeedMissing;
        }
    }
}
