using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EI.Agents;
using EI.Data;
using Npgsql;

namespace EI.Api;

/// <summary>
/// Creates the demo billing lines through the ordinary calculation, review and
/// billing steps, so every amount and state is a real result rather than a
/// seeded value. Requires prepare-demo-workspace.sql. Running it again replays
/// the same requests.
/// </summary>
public static class DemoBillingPreparation
{
    public const string LineId = "DEMO-LINE-001";
    public const string DeliveredLineId = "DEMO-LINE-002";
    public const string DifferenceLineId = "DEMO-LINE-003";
    public const string ReviewLineId = "DEMO-LINE-004";

    private const string Biller = "DEMO-BILLER", Reviewer = "DEMO-REVIEWER";

    public static async Task RunAsync(string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(
            connectionString).Database ?? "";

        if (!Regex.IsMatch(database,
                @"\A(eisc_demo(_[a-z0-9_]+)?|eisc_accept_[0-9a-f]+)\z", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException(
                "Demo billing requires a disposable demo database.");

        var repository = new ScopedRevenueRepository(
            connectionString, DemoIdentity.AgencyId);

        await CreateAsync(repository, DemoIdentity.ActorId, "DEMO-001", "SVC-DEMO-SC",
            LineId, "DEMO-BILLING-CREATE", new DateOnly(2026, 10, 27));
        await CreateAsync(repository, Biller, "DEMO-002", "SVC-DEMO-002-SC",
            ReviewLineId, ReviewLineId + "-CREATE", new DateOnly(2026, 11, 10));

        // Submitted and delivered, with a full remittance ready to be posted.
        await SubmitAsync(repository, DeliveredLineId, new DateOnly(2026, 10, 28), 38.18m);

        // Paid short, with a reviewed decision ready to close the difference.
        var revision = await SubmitAsync(
            repository, DifferenceLineId, new DateOnly(2026, 10, 29), 19.09m);
        revision = await StepAsync(repository, DifferenceLineId, revision, "post_payment",
            evidence: EvidenceId(DifferenceLineId, "payment"));
        revision = await StepAsync(repository, DifferenceLineId, revision, "reconcile");
        await DecideAsync(repository, DifferenceLineId, revision, new BillingReviewBody(
            "adjustment", "SVC-DEMO-SC", "Synthetic payer notice 003",
            "Synthetic: the payer paid one unit and the agency accepts it.",
            LineId: DifferenceLineId, Disposition: "difference_accepted"));
    }

    private static Task<RevenueResult> CreateAsync(ScopedRevenueRepository repository, string actor,
        string caseId, string serviceId, string line, string key, DateOnly day) =>
        repository.ExecuteStableAsync(
            new RepositoryIdentity(DemoIdentity.AgencyId, actor, "billing"),
            new RevenueCommand(caseId, serviceId, line, "create", 0, key, day,
                "SYNTHETIC-SC-BILLING", 1, "SYNTHETIC-RATE-V1", 1));

    private static async Task<int> SubmitAsync(ScopedRevenueRepository repository,
        string line, DateOnly day, decimal paid)
    {
        var number = line[^3..];
        await CreateAsync(repository, Biller, "DEMO-001", "SVC-DEMO-SC", line, line + "-CREATE", day);

        await DecideAsync(repository, line, 1, new BillingReviewBody(
            "eligibility", "SVC-DEMO-SC", $"Synthetic claim file {number}", LineId: line,
            DuplicateClear: true, TimingClear: true));
        foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
            await DecideAsync(repository, line, 1, new BillingReviewBody(
                "release_check", "SVC-DEMO-SC", $"Synthetic {check} file {number}", LineId: line,
                Check: check, Result: "passed"));
        var eligibility = EvidenceId(line, "eligibility");
        var revision = await StepAsync(repository, line, 1, "validate", eligibility);
        revision = await StepAsync(repository, line, revision, "release", eligibility);

        await DecideAsync(repository, line, revision, new BillingReviewBody(
            "submission", "SVC-DEMO-SC", $"Synthetic claim file {number}", LineId: line,
            ExternalId: $"DEMO-CLAIM-{number}"));
        revision = await StepAsync(repository, line, revision, "submit", eligibility,
            EvidenceId(line, "submission"));

        revision = await StepAsync(repository, line, revision, "transfer", transfer:
            new("send", $"DEMO-DELIVERY-{number}", "Synthetic payer portal", null));
        revision = await StepAsync(repository, line, revision, "transfer", key: "received", transfer:
            new("received", $"DEMO-DELIVERY-{number}", null, $"DEMO-RECEIPT-{number}"));

        await DecideAsync(repository, line, revision, new BillingReviewBody(
            "payment", "SVC-DEMO-SC", $"Synthetic remittance advice {number}", LineId: line,
            ExternalId: $"DEMO-REMITTANCE-{number}", Amount: paid));
        return revision;
    }

    // Each decision has one fixed identity, so a second run changes nothing.
    private static string RequestId(string line, string kind) =>
        Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"eisc-demo:{line}:{kind}")))[..32].ToLowerInvariant();

    private static string EvidenceId(string line, string kind) => RequestId(line, kind) + "-1";

    private static Task DecideAsync(ScopedRevenueRepository repository,
        string line, int revision, BillingReviewBody body) =>
        repository.DecideBillingReviewAsync(
            new RepositoryIdentity(DemoIdentity.AgencyId, Reviewer, "audit"),
            new BillingReviewCommand("DEMO-001",
                RequestId(line, body.Check is null ? body.Kind! : $"{body.Kind}:{body.Check}"), revision, body));

    private static async Task<int> StepAsync(ScopedRevenueRepository repository,
        string line, int revision, string operation, string? evidence = null,
        string? approval = null, RevenueTransferEntry? transfer = null, string key = "")
    {
        var identity = new RepositoryIdentity(DemoIdentity.AgencyId, Biller, "billing");
        var command = new RevenueCommand("DEMO-001", "SVC-DEMO-SC", line, operation, revision,
            $"{line}-{operation}-{key}", EvidenceId: evidence, ApprovalId: approval);

        var result = operation == "transfer"
            ? await repository.ExecuteAfterSubmissionAsync(identity, command, transfer)
            : await repository.ExecuteStableAsync(identity, command);

        return result.Outcome == "Applied" && result.Line.State != "Held"
            ? result.Line.Revision
            : throw new InvalidOperationException($"Demo billing step {operation} was refused.");
    }
}
