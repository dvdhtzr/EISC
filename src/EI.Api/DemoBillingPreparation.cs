using System.Text.RegularExpressions;
using EI.Agents;
using EI.Data;
using Npgsql;

namespace EI.Api;

/// <summary>
/// Creates the demo billing line through the ordinary calculation, so its
/// amount and trace are real results rather than seeded values. Requires
/// prepare-demo-workspace.sql. Running it again replays the same request.
/// </summary>
public static class DemoBillingPreparation
{
    public const string LineId = "DEMO-LINE-001";

    public static async Task RunAsync(string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(
            connectionString).Database ?? "";

        if (!Regex.IsMatch(database,
                @"\A(eisc_demo(_[a-z0-9_]+)?|eisc_accept_[0-9a-f]+)\z"))
            throw new InvalidOperationException(
                "Demo billing requires a disposable demo database.");

        await new ScopedRevenueRepository(
            connectionString, DemoIdentity.AgencyId).ExecuteAsync(
                new RepositoryIdentity(
                    DemoIdentity.AgencyId,
                    DemoIdentity.ActorId,
                    "billing"),
                new RevenueCommand(
                    "DEMO-001", "SVC-DEMO-SC", LineId, "create", 0,
                    "DEMO-BILLING-CREATE",
                    new DateOnly(2026, 10, 27),
                    "SYNTHETIC-SC-BILLING", 1,
                    "SYNTHETIC-RATE-V1", 1));
    }
}
