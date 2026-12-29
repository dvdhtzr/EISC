using Npgsql;

namespace EI.Data;

/// <summary>
/// Reads which kind of data a database was set up for. The label lives in the
/// database, so it survives a wrong connection string, a rename and a restore.
/// </summary>
public sealed class DatabaseProfileProbe(string connectionString)
{
    public const string Demo = "demo";
    public const string Test = "test";
    public const string Live = "live";
    public const string Unclassified = "unclassified";

    /// <exception cref="InvalidOperationException">
    /// The database answered, but is missing or not up to date.
    /// </exception>
    public async Task<string> ReadAsync(CancellationToken ct = default)
    {
        try
        {
            await using var db = new NpgsqlConnection(connectionString);
            await db.OpenAsync(ct);
            await using var command = new NpgsqlCommand(
                "SELECT profile FROM public.database_profile", db);

            return await command.ExecuteScalarAsync(ct) as string
                ?? Unclassified;
        }
        catch (PostgresException failure) when (
            failure.SqlState is PostgresErrorCodes.InvalidCatalogName)
        {
            throw new InvalidOperationException(
                "The configured database does not exist.", failure);
        }
        catch (PostgresException failure) when (
            failure.SqlState is
                PostgresErrorCodes.UndefinedTable or
                PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(
                "The database is not up to date. Run " +
                "deploy\\windows-native\\Update-EiscDatabase.ps1 for it.",
                failure);
        }
    }
}
