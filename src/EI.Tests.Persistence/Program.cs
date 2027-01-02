using EI.Blobs;
using EI.Data;
using EI.Domain;
using Npgsql;
using System.Text.Json;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string Agency = "AGY-A";
    private const string CaseId = "DEMO-001";

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException(
            $"Missing test configuration: {name}");

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task Reject<T>(Func<Task> action)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected rejection: {typeof(T).Name}");
    }

    private static string Connection(
        string username, string password) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = int.TryParse(Environment.GetEnvironmentVariable("PGPORT"), out var port) ? port : 5432,
            Database = Environment.GetEnvironmentVariable(
                "EISC_ACCEPTANCE_DATABASE") ?? "eisc_m2",
            Username = Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1" && username == "eisc_m2_probe"
                ? "eisc_app" : username,
            Password = Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1" && username == "eisc_m2_probe"
                ? RequiredEnvironment("EISC_RUNTIME_DB_PASSWORD") : password,
            Pooling = false,
            SslMode = SslMode.Disable,
            Timeout = 10,
            CommandTimeout = 120
        }.ConnectionString;

    private static async Task<object?> Scalar(
        NpgsqlConnection db,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db);

        foreach (var parameter in parameters)
            command.Parameters.AddWithValue(
                parameter.Name, parameter.Value);

        return await command.ExecuteScalarAsync();
    }

    private static async Task Execute(
        NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Count(
        NpgsqlConnection db, string sql) =>
        Convert.ToInt64(await Scalar(db, sql));

    private static async Task<bool> True(
        NpgsqlConnection db, string sql) =>
        await Scalar(db, sql) is true;

    private static async Task ResetSyntheticAccountStateAsync(
        NpgsqlConnection admin)
    {
        await Execute(admin, """
            SELECT set_config('eisc.agency_id', 'AGY-A', true);
            UPDATE user_account
            SET disabled_at = '2026-09-01T12:00:00Z',
                argon2_hash = NULL,
                totp_secret = NULL
            WHERE agency_id = 'AGY-A' AND id = 'OSC-001';
            """);
    }

    private static void EmitM6DPolicyProvenance()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "seed", "M6D_Synthetic_NYC_PolicyPack.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var scenarios = new Dictionary<string, string[]>
        {
            ["T01"] = ["intake.referral.day45"], ["T02"] = ["intake.referral.day45"],
            ["T03"] = ["evaluation.eligibility.evidence"], ["T04"] = ["billing.service.eligibility", "billing.revenue.calculation"],
            ["T05"] = ["billing.service.eligibility"], ["T06"] = ["billing.revenue.calculation"],
            ["T07"] = ["transition.readiness"], ["T08"] = [], ["T09"] = [],
            ["T10"] = ["service.authorization.change"]
        };
        foreach (var scenario in scenarios)
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                scenario = scenario.Key,
                jurisdiction = root.GetProperty("jurisdiction").GetString(),
                policyVersion = root.GetProperty("version").GetString(),
                sourceBundleId = root.GetProperty("source_bundle_id").GetString(),
                ruleIds = scenario.Value,
                syntheticOnly = root.GetProperty("synthetic_only").GetBoolean()
            }));
    }

    private static async Task Main(string[] args)
    {
        if (!args.Contains("--prepare-interactive"))
            EmitM6DPolicyProvenance();

        var password = RequiredEnvironment(
            "EISC_M2_DB_PASSWORD");

        await using var admin = new NpgsqlConnection(
            Connection("postgres", password));

        await admin.OpenAsync();

        await Execute(admin,
            "SELECT set_config('eisc.agency_id','AGY-A',false)");

        // These suites rewrite accounts and data. Never run them elsewhere.
        Check(await True(admin,
            "SELECT EXISTS (SELECT 1 FROM database_profile WHERE profile='test')"),
            "Acceptance requires a disposable test database.");

        if (args.SequenceEqual(new[] { "--prepare-interactive" }))
        {
            await PrepareM16InteractiveAsync(password);
            return;
        }

        await ResetSyntheticAccountStateAsync(admin);

        await VerifySeedAsync(admin);

        if (args.SequenceEqual(new[] { "--m6d-native-matrix" }))
        {
            if (Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1")
                Console.WriteLine("M6D_NATIVE_BLOB_GATE_PASS");
            else
                await VerifyBlobsAsync(admin);
            await VerifyRepositoryAsync(admin, password);
            await VerifyT02Async(admin);
            await VerifyM7ExportWriterAsync(admin, password);
            await VerifyM9DemoModeAsync(admin, password);
            await VerifyM10AccountAdministrationAsync(admin, password);
            await VerifyM19PolicyValuesAsync(admin, password);
            await VerifyM19DocumentsAsync(admin, password);
            await VerifyM19EvidenceAsync(admin, password);
            await VerifyM19DecisionMakersAsync(admin, password);
            await VerifyM20ReferralsAsync(admin, password);
            await VerifyM20NameCorrectionsAsync(admin, password);
            await VerifyM20FamilyRecordAsync(admin, password);
            await VerifyM20AssignmentCheckAsync(admin, password);
            await VerifyM21PlanAsync(admin, password);
            await VerifyM21ConsentAsync(admin, password);
            await VerifyM21EarlyOfferAsync(admin, password);
            await VerifyM21CallFactsAsync(admin, password);
            await VerifyM22PacketAsync(admin, password);
            await VerifyM22FindingsAsync(admin, password);
            await VerifyM22VisitsAsync(admin, password);
            await VerifyM22SubmissionAsync(admin, password);
            await VerifyM23ChangesAsync(admin, password);
            await VerifyM23OfficialChangeAsync(admin, password);
            await VerifyM23FollowUpAsync(admin, password);
            await VerifyM23SupplementalAsync(admin, password);
            await VerifyM23ServiceVisitsAsync(admin, password);
            await VerifyM24TransitionNoticeAsync(admin, password);
            await VerifyM24TransitionStepsAsync(admin, password);
            await VerifyM24TransitionTransferAsync(admin, password);
            await VerifyM24ClosingFactsAsync(admin, password);
            await VerifyM25BillingAuthorityAsync(admin, password);
            await VerifyM25ReleaseChecksAsync(admin, password);
            await VerifyM25PayerOutcomesAsync(admin, password);
            await VerifyM25DepositsAsync(admin, password);
            await VerifyM25SiblingTimeAsync(admin, password);
            await VerifyM26ClaimRatesAsync(admin, password);
            await VerifyM26DeliveredVisitsAsync(admin, password);
            await VerifyM26EvaluationClaimsAsync(admin, password);
            await VerifyM26VisitClaimsAsync(admin, password);
            await VerifyM26ClaimStepsAsync(admin, password);
            await VerifyM26ClaimPaymentsAsync(admin, password);
            await VerifyM27InspectionRequestsAsync(admin, password);
            await VerifyM27RetentionHoldsAsync(admin, password);
            await VerifyM27AmendmentDisposalAsync(admin, password);
            await VerifyM27DisposalCarryOutAsync(admin, password);
            await VerifyM27ExposureRecordAsync(admin, password);
            await VerifyM15InstallationAsync(admin, password);
            Console.WriteLine("M6D_DETERMINISTIC_POLICY_MATRIX_PASS");
            return;
        }

        if (args.SequenceEqual(new[] { "--audit-export-only" }))
        {
            await VerifyM7ExportWriterAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--demo-mode-only" }))
        {
            await VerifyM9DemoModeAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--account-administration-only" }))
        {
            await VerifyM10AccountAdministrationAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--policy-values-only" }))
        {
            await VerifyM19PolicyValuesAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--documents-only" }))
        {
            await VerifyM19DocumentsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--evidence-only" }))
        {
            await VerifyM19EvidenceAsync(admin, password);
            await VerifyM19DecisionMakersAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--names-only" }))
        {
            await VerifyM20NameCorrectionsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--family-only" }))
        {
            await VerifyM20FamilyRecordAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--offers-only" }))
        {
            await VerifyM21EarlyOfferAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--facts-only" }))
        {
            await VerifyM21CallFactsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--packet-entry-only" }))
        {
            await VerifyM22PacketAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--service-visits-only" }))
        {
            await VerifyM23ServiceVisitsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--transition-notice-only" }))
        {
            await VerifyM24TransitionNoticeAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--transition-steps-only" }))
        {
            await VerifyM24TransitionStepsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--transition-transfer-only" }))
        {
            await VerifyM24TransitionTransferAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--closing-facts-only" }))
        {
            await VerifyM24ClosingFactsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--billing-authority-only" }))
        {
            await VerifyM25BillingAuthorityAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--release-checks-only" }))
        {
            await VerifyM25ReleaseChecksAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--payer-outcomes-only" }))
        {
            await VerifyM25PayerOutcomesAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--deposits-only" }))
        {
            await VerifyM25DepositsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--evaluation-claims-only" }))
        {
            await VerifyM26EvaluationClaimsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--visit-claims-only" }))
        {
            await VerifyM26VisitClaimsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--exposure-record-only" }))
        {
            await VerifyM27ExposureRecordAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--disposal-carry-out-only" }))
        {
            await VerifyM27DisposalCarryOutAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--amendment-disposal-only" }))
        {
            await VerifyM27AmendmentDisposalAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--retention-holds-only" }))
        {
            await VerifyM27RetentionHoldsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--inspection-requests-only" }))
        {
            await VerifyM27InspectionRequestsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--claim-payments-only" }))
        {
            await VerifyM26ClaimPaymentsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--claim-steps-only" }))
        {
            await VerifyM26ClaimStepsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--delivered-visits-only" }))
        {
            await VerifyM26DeliveredVisitsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--claim-rates-only" }))
        {
            await VerifyM26ClaimRatesAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--sibling-time-only" }))
        {
            await VerifyM25SiblingTimeAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--supplemental-only" }))
        {
            await VerifyM23SupplementalAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--follow-up-only" }))
        {
            await VerifyM23FollowUpAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--official-only" }))
        {
            await VerifyM23OfficialChangeAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--changes-only" }))
        {
            await VerifyM23ChangesAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--submission-only" }))
        {
            await VerifyM22SubmissionAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--visits-only" }))
        {
            await VerifyM22VisitsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--findings-only" }))
        {
            await VerifyM22FindingsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--consent-only" }))
        {
            await VerifyM21ConsentAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--plan-only" }))
        {
            await VerifyM21PlanAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--assignment-only" }))
        {
            await VerifyM20AssignmentCheckAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--referrals-only" }))
        {
            await VerifyM20ReferralsAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--installation-only" }))
        {
            await VerifyM15InstallationAsync(admin, password);
            return;
        }

        if (args.SequenceEqual(new[] { "--referral-exception-browser-only" }))
        {
            Check(Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE")=="/exchange" &&
                Environment.GetEnvironmentVariable("EISC_M5_WEB_ROOT")=="/ui",
                "Protected exception browser qualification required.");
            await VerifyM5BrowserHttpAsync(admin,password,intakeBrowserOnly:true,exceptionBrowserOnly:true);
            return;
        }

        if (args.SequenceEqual(new[] { "--intake-browser-only" }))
        {
            Check(Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE")=="/exchange" &&
                Environment.GetEnvironmentVariable("EISC_M5_WEB_ROOT")=="/ui",
                "Protected intake browser qualification required.");
            await VerifyM5BrowserHttpAsync(admin,password,intakeBrowserOnly:true);
            return;
        }

        if (args.SequenceEqual(new[] { "--temporary-coverage-browser-only" }))
        {
            Check(Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE")=="/exchange" &&
                Environment.GetEnvironmentVariable("EISC_M5_WEB_ROOT")=="/ui",
                "Protected temporary coverage browser qualification required.");
            await VerifyM5ReferralClockAsync(admin,password,includeException:true,includeExceptionReview:true);
            await VerifyM5CoordinatorCoverageProposalAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--coordinator-coverage-proposal-only" }))
        {
            await VerifyM5ReferralClockAsync(admin,password,includeException:true,includeExceptionReview:true);
            await VerifyM5CoordinatorCoverageProposalAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--referral-exception-review-only" }))
        {
            await VerifyM5ReferralClockAsync(admin,password,includeException:true,includeExceptionReview:true);
            return;
        }

        if (args.SequenceEqual(new[] { "--referral-exception-only" }))
        {
            await VerifyM5ReferralClockAsync(admin,password,includeException:true);
            return;
        }

        if (args.SequenceEqual(new[] { "--referral-clock-only" }))
        {
            await VerifyM5ReferralClockAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--authority-transfer-only" }))
        {
            // Run the same prerequisites as ordinary M4 qualification in
            // its own disposable database; do not reuse the referral fixture.
            await VerifyBlobsAsync(admin);
            await VerifyRepositoryAsync(admin,password);
            await VerifyT02Async(admin);
            await VerifyRevenueAsync(admin,password);
            await VerifySiblingAllocationAsync(admin,password);
            await VerifyM4DocumentationAsync(admin,password);
            Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"Transfer regression audit chain invalid.");
            Console.WriteLine("M5_R34B3A_TRANSFER_REGRESSION_PASS");
            return;
        }

        if (args.SequenceEqual(new[] { "--papone-signing-only" }))
        {
            await VerifyM5PaponeSigningAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--papone-only" }))
        {
            await VerifyM5PaponeAsync(admin,password);
            return;
        }

        // Narrow local qualification mode. The ordinary
        // persistence entry point still executes every gate.
        if (args.SequenceEqual(new[] { "--staffing-final-only" }))
        {
            await VerifyM5StaffingFinalAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--packet-only" }))
        {
            await VerifyM5PacketDocumentsAsync(admin,password);

            Console.WriteLine(
                "M5_PACKET_TARGETED_EXECUTION_PASS");

            return;
        }

        if (args.SequenceEqual(new[] { "--ifsp-review-only" }))
        {
            await VerifyM5IfspReviewsAsync(admin,password);
            await VerifyM5TransitionClosureAsync(admin,password);
            return;
        }

        if (args.SequenceEqual(new[] { "--packet-browser-only" }))
        {
            Check(
                Environment.GetEnvironmentVariable(
                    "EISC_M5_BROWSER_EXCHANGE")=="/exchange"
                && Environment.GetEnvironmentVariable(
                    "EISC_M5_WEB_ROOT")=="/ui",
                "Protected browser qualification configuration required.");

            await VerifyM5BrowserHttpAsync(
                admin,password,packetBrowserOnly:true);

            Console.WriteLine(
                "M5_PACKET_BROWSER_TARGETED_PASS");

            return;
        }

        if (args.SequenceEqual(new[] { "--r38-revenue-only" }))
        {
            await VerifyM5R38RevenueOperationsAsync();
            return;
        }

        if (args.Length!=0)
            throw new ArgumentException(
                "Unknown persistence acceptance argument.");

        if (Environment.GetEnvironmentVariable("EISC_M5_AUTH_ONLY") == "1")
        {
            await VerifyM5BrowserAuthenticationAsync(admin,password);
            await VerifyM5BrowserHttpAsync(admin,password);

            if (Environment.GetEnvironmentVariable(
                    "EISC_M5_BROWSER_EXCHANGE") is null)
                await VerifyM5StaffingFinalAsync(admin,password);

            return;
        }
        if (Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1")
            Console.WriteLine("M6D_NATIVE_BLOB_GATE_PASS");
        else
            await VerifyBlobsAsync(admin);
        await VerifyRepositoryAsync(admin, password);
        await VerifyT02Async(admin);
        await VerifyRevenueAsync(admin, password);
        await VerifySiblingAllocationAsync(admin, password);
        await VerifyM4DocumentationAsync(admin, password);
        await VerifyM5BrowserAuthenticationAsync(admin,password);
        await VerifyM5BrowserHttpAsync(admin,password);
        await VerifyM5EmergencyLifecycleAsync(admin,password);
        await VerifyM5IfspReviewsAsync(admin,password);
        await VerifyM5TransitionClosureAsync(admin,password);

        if (Environment.GetEnvironmentVariable(
                "EISC_M5_BROWSER_EXCHANGE") is null)
        {
            await VerifyM5PacketDocumentsAsync(admin,password);
        }

        if (Environment.GetEnvironmentVariable(
                "EISC_M5_BROWSER_EXCHANGE") is null)
            await VerifyM5StaffingFinalAsync(admin,password);

        await VerifyM10AccountAdministrationAsync(admin, password);
        await VerifyM19PolicyValuesAsync(admin, password);
        await VerifyM19DocumentsAsync(admin, password);
        await VerifyM19EvidenceAsync(admin, password);
        await VerifyM19DecisionMakersAsync(admin, password);
        await VerifyM20ReferralsAsync(admin, password);
        await VerifyM20NameCorrectionsAsync(admin, password);
        await VerifyM20FamilyRecordAsync(admin, password);
        await VerifyM20AssignmentCheckAsync(admin, password);
        await VerifyM21PlanAsync(admin, password);
        await VerifyM21ConsentAsync(admin, password);
        await VerifyM21EarlyOfferAsync(admin, password);
        await VerifyM21CallFactsAsync(admin, password);
        await VerifyM22PacketAsync(admin, password);
        await VerifyM22FindingsAsync(admin, password);
        await VerifyM22VisitsAsync(admin, password);
        await VerifyM22SubmissionAsync(admin, password);
        await VerifyM23ChangesAsync(admin, password);
        await VerifyM23OfficialChangeAsync(admin, password);
        await VerifyM23FollowUpAsync(admin, password);
        await VerifyM23SupplementalAsync(admin, password);
        await VerifyM23ServiceVisitsAsync(admin, password);
        await VerifyM24TransitionNoticeAsync(admin, password);
        await VerifyM24TransitionStepsAsync(admin, password);
        await VerifyM24TransitionTransferAsync(admin, password);
        await VerifyM24ClosingFactsAsync(admin, password);
        await VerifyM25BillingAuthorityAsync(admin, password);
        await VerifyM25ReleaseChecksAsync(admin, password);
        await VerifyM25PayerOutcomesAsync(admin, password);
        await VerifyM25DepositsAsync(admin, password);
        await VerifyM25SiblingTimeAsync(admin, password);
        await VerifyM26ClaimRatesAsync(admin, password);
        await VerifyM26DeliveredVisitsAsync(admin, password);
        await VerifyM26EvaluationClaimsAsync(admin, password);
        await VerifyM26VisitClaimsAsync(admin, password);
        await VerifyM26ClaimStepsAsync(admin, password);
        await VerifyM26ClaimPaymentsAsync(admin, password);
        await VerifyM27InspectionRequestsAsync(admin, password);
        await VerifyM27RetentionHoldsAsync(admin, password);
        await VerifyM27AmendmentDisposalAsync(admin, password);
        await VerifyM27DisposalCarryOutAsync(admin, password);
        await VerifyM27ExposureRecordAsync(admin, password);
        await VerifyM15InstallationAsync(admin, password);

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Final audit chain invalid.");

        Console.WriteLine("M2_LIVE_ADAPTERS_PASS");
    }

    private static async Task VerifySeedAsync(
        NpgsqlConnection admin)
    {
        var fixture = await File.ReadAllTextAsync(
            Path.Combine(
                AppContext.BaseDirectory,
                "seed", "EI_Synthetic_Cases.json"));

        Check(await Scalar(admin,
            """
            SELECT payload = CAST(@fixture AS jsonb)
            FROM synthetic_fixture
            WHERE id = 'DEMO-001'
            """, ("fixture", fixture)) is true,
            "Persisted fixture differs from source fixture.");

        Check(await True(admin,
            """
            SELECT count(*) = 5
            FROM event
            WHERE id IN ('E01','E02','E03','E04','E05')
              AND st_known_at =
                  end_ts + interval '1 minute'
            """),
            "Historical seed times were not preserved.");

        Check(await True(admin,
            """
            SELECT count(*) = 1
            FROM effective_as_of(
                'DEMO-001', '2026-10-26T13:15:00Z')
            WHERE id = 'E01'
            """),
            "Historical E01 cannot be retrieved.");

        Check(await True(admin,
            """
            SELECT count(*) = 5
            FROM synthetic_fixture
            WHERE id IN ('T02','T05','T08','T09','T11')
            """),
            "Independent synthetic scenarios are missing.");

        Check(await True(admin,
            """
            SELECT
                payload->'expected_results'->'T01'
                    ->>'day_45' = '2026-10-15'
                AND payload->'expected_results'->'T04'
                    ->>'amount_usd' = '38.18'
                AND payload->'expected_results'->'T06'
                    ->>'flagged_usd' = '19.09'
                AND payload->'m1_scenarios' ? 'T03'
                AND payload->'m1_scenarios' ? 'T07'
                AND payload->'m1_scenarios' ? 'T10'
            FROM synthetic_fixture
            WHERE id = 'DEMO-001'
            """),
            "Required scenario facts are missing.");

        Check(await True(admin,
            """
            SELECT NOT EXISTS (
                SELECT 1 FROM user_account
                WHERE disabled_at IS NULL
            )
            """),
            "Seed unexpectedly enabled a user account.");

        Console.WriteLine("M2_SEED_FACTS_PASS");
    }

    private static async Task VerifyBlobsAsync(
        NpgsqlConnection admin)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await store.ProvisionBucketsAsync();

        foreach (var item in new[]
        {
            (Name: "plan", Id: "BLOB-PLAN"),
            (Name: "consent", Id: "BLOB-CONSENT"),
            (Name: "optout", Id: "BLOB-OPTOUT"),
            (Name: "contact", Id: "BLOB-CONTACT")
        })
        {
            var bytes = await File.ReadAllBytesAsync(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "seed", item.Name + ".txt"));

            var address = await store.PutAsync(
                "originals", bytes, "text/plain");

            Check(await Scalar(admin,
                """
                SELECT hash = @hash
                   AND length_bytes = @length
                   AND bucket = @bucket
                FROM blob
                WHERE id = @id
                """,
                ("hash", address.Sha256),
                ("length", address.LengthBytes),
                ("bucket", address.Bucket),
                ("id", item.Id)) is true,
                "Seed blob address does not match persisted bytes.");

            var restored = await store.FetchVerifiedAsync(
                address);

            Check(bytes.SequenceEqual(restored),
                "Seed blob round trip changed content.");
        }

        byte[] sample = [0, 1, 2, 3, 254, 255];

        var testAddress = await store.PutAsync(
            "originals",
            sample,
            "application/octet-stream");

        var duplicate = await store.PutAsync(
            "originals",
            sample,
            "application/octet-stream");

        Check(testAddress == duplicate,
            "Identical bytes received different addresses.");

        bool integrityRejected = false;

        try
        {
            await store.FetchVerifiedAsync(
                testAddress with
                {
                    LengthBytes = testAddress.LengthBytes + 1
                });
        }
        catch (Exception)
        {
            integrityRejected = true;
        }

        Check(integrityRejected,
            "Incorrect object length was accepted.");

        using var http = new HttpClient(
            new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false
            })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        var link = await store.CreateReadLinkAsync(
            testAddress, 60);

        var downloaded = await http.GetByteArrayAsync(link);

        Check(sample.SequenceEqual(downloaded),
            "Signed read link returned different bytes.");

        var shortLink = await store.CreateReadLinkAsync(
            testAddress, 1);

        await Task.Delay(TimeSpan.FromSeconds(3));

        using var expired = await http.GetAsync(shortLink);

        Check(!expired.IsSuccessStatusCode,
            "Expired signed link was accepted.");

        await Reject<UnauthorizedAccessException>(
            () => store.CreateReadLinkAsync(
                testAddress with { Bucket = "backups" }));

        Console.WriteLine("M2_NATIVE_BLOB_ROUNDTRIP_PASS");
    }

    private static AppendEventRequest Request(
        string text, string? previous = null) =>
        new(
            CaseId,
            "service_coordination",
            "PRN-001",
            "live_phone",
            new DateTimeOffset(
                2026, 10, 26, 15, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(
                2026, 10, 26, 15, 5, 0, TimeSpan.Zero),
            [new ConfirmedFact("F1", text, "coordinator")],
            null,
            new DateTimeOffset(
                2026, 10, 26, 15, 0, 0, TimeSpan.Zero),
            previous);

    private static async Task VerifyRepositoryAsync(
        NpgsqlConnection admin, string password)
    {
        // Credentials below are intentionally unusable as real
        // credentials. Only this disposable repository test
        // simulates an already authenticated identity.
        await Execute(admin,
            """
            UPDATE user_account
            SET disabled_at = NULL,
                argon2_hash = 'DISPOSABLE-TEST-ONLY',
                totp_secret = 'DISPOSABLE-TEST-ONLY'
            WHERE id = 'OSC-001';
            """);

        var native = Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1";
        var repository = new ScopedEventRepository(
            Connection(
                native ? "eisc_app" : "eisc_m2_probe",
                native
                    ? RequiredEnvironment("EISC_RUNTIME_DB_PASSWORD")
                    : password), Agency);

        var identity = new RepositoryIdentity(
            Agency, "OSC-001", "coordination");

        var historic = await repository.ReadAsOfAsync(
            identity,
            CaseId,
            new DateTimeOffset(
                2026, 10, 26, 13, 15, 0, TimeSpan.Zero));

        Check(historic.Any(x => x.Id == "E01"),
            "Repository historical read lost seed evidence.");

        await Reject<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                identity with { AgencyId = "BOGUS" },
                CaseId, DateTimeOffset.UtcNow));

        await Reject<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                identity with { Purpose = "unapproved" },
                CaseId, DateTimeOffset.UtcNow));

        await Reject<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                identity with { ActorId = "UNKNOWN" },
                CaseId, DateTimeOffset.UtcNow));

        await Reject<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                identity,
                "UNASSIGNED-CASE",
                DateTimeOffset.UtcNow));

        var before = await Count(admin,
            "SELECT count(*) FROM event");

        var request = Request("Original synthetic fact");

        var original = await repository.AppendAsync(
            identity, request, "M2-REQUEST-1", "new");

        Check(!original.Replayed,
            "First append incorrectly marked as replay.");

        Check(
            original.Event.SystemKnownAt >
                original.Event.BusinessEffectiveAt,
            "Runtime known time was backdated.");

        Check(
            original.Event.Stamp.CreatedAt ==
                original.Event.SystemKnownAt,
            "Authoritative creation time is inconsistent.");

        var replay = await repository.AppendAsync(
            identity, request, "M2-REQUEST-1", "new");

        Check(
            replay.Replayed &&
            replay.Event.Id == original.Event.Id,
            "Identical retransmission did not replay.");

        await Reject<InvalidOperationException>(
            () => repository.AppendAsync(
                identity,
                Request("Conflicting request"),
                "M2-REQUEST-1",
                "new"));

        var correctionRequest = Request(
            "Corrected synthetic fact",
            original.Event.Id);

        var correction = await repository.AppendAsync(
            identity,
            correctionRequest,
            "M2-REQUEST-2",
            original.Event.Id);

        Check(
            correction.Event.SystemKnownAt >
                original.Event.SystemKnownAt &&
            correction.Event.PreviousEventId ==
                original.Event.Id,
            "Correction lineage or timestamps invalid.");

        var past = await repository.ReadAsOfAsync(
            identity,
            CaseId,
            original.Event.SystemKnownAt);

        var current = await repository.ReadAsOfAsync(
            identity,
            CaseId,
            correction.Event.SystemKnownAt);

        Check(
            past.Any(x => x.Id == original.Event.Id) &&
            past.All(x => x.Id != correction.Event.Id),
            "Original release-time view changed.");

        Check(
            current.Any(x => x.Id == correction.Event.Id) &&
            current.All(x => x.Id != original.Event.Id),
            "Current correction view is invalid.");

        var originalReplay = await repository.AppendAsync(
            identity, request, "M2-REQUEST-1", "new");

        Check(
            originalReplay.Replayed &&
            originalReplay.Event.Id == original.Event.Id,
            "Correction changed the original stored receipt.");

        await Reject<InvalidOperationException>(
            () => repository.AppendAsync(
                identity,
                correctionRequest,
                "M2-STALE-PREDECESSOR",
                original.Event.Id));

        Check(await Count(admin,
            "SELECT count(*) FROM event") == before + 2,
            "Rejected or replayed operation changed event count.");

        Check(await Count(admin,
            "SELECT count(*) FROM event_request") == 2,
            "Idempotency receipt count is incorrect.");

        Check(await True(admin,
            """
            SELECT count(*) = 2
            FROM audit_event
            WHERE action IN ('append','correct')
            """),
            "Required event-write audit records are missing.");

        Check(await True(admin,
            """
            SELECT count(*) = 2
            FROM audit_event
            WHERE action = 'idempotent_replay'
            """),
            "Idempotency replay audit records are missing.");

        // Privileged database connections must not be accepted
        // by the application repository.
        var privileged = new ScopedEventRepository(
            Connection("postgres", password), Agency);

        await Reject<UnauthorizedAccessException>(
            () => privileged.ReadAsOfAsync(
                identity, CaseId, DateTimeOffset.UtcNow));

        // Direct database permissions must reject modification
        // of an existing event even with a correct tenant setting.
        await using var runtime = new NpgsqlConnection(
            Connection(
                Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1"
                    ? "eisc_app"
                    : "eisc_m2_probe",
                Environment.GetEnvironmentVariable("EISC_NATIVE_BLOBS") == "1"
                    ? RequiredEnvironment("EISC_RUNTIME_DB_PASSWORD")
                    : password));

        await runtime.OpenAsync();

        await Execute(runtime,
            "SELECT set_config('eisc.agency_id','AGY-A',false)");

        try
        {
            await Execute(runtime,
                "UPDATE event SET channel='tampered' WHERE id='E01'");

            throw new InvalidOperationException(
                "Runtime event update unexpectedly succeeded.");
        }
        catch (PostgresException error)
            when (error.SqlState == "42501")
        {
            // Expected permission denial.
        }

        await Execute(runtime,
            "SELECT set_config('eisc.agency_id','BOGUS',false)");

        Check(await Count(runtime,
            "SELECT count(*) FROM event") == 0,
            "Direct runtime query leaked across agency.");

        await Execute(runtime,
            "SELECT set_config('eisc.agency_id','',false)");

        Check(await Count(runtime,
            "SELECT count(*) FROM event_request") == 0,
            "Missing tenant context exposed receipts.");

        await Execute(admin,
            """
            UPDATE user_account
            SET disabled_at = clock_timestamp(),
                argon2_hash = NULL,
                totp_secret = NULL
            WHERE id = 'OSC-001';
            """);

        await Reject<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                identity, CaseId, DateTimeOffset.UtcNow));

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Repository activity damaged audit chain.");

        Console.WriteLine("M2_SCOPED_REPOSITORY_PASS");
    }

    private static async Task VerifyT02Async(
        NpgsqlConnection admin)
    {
        Check(await True(admin,
            """
            SELECT
                EXISTS (
                    SELECT 1 FROM service
                    WHERE id = 'SVC-SPCH-001'
                      AND status = 'accepted_no_first_visit'
                      AND first_visit_on IS NULL
                      AND first_visit_evidence_event_id IS NULL
                )
                AND EXISTS (
                    SELECT 1 FROM event
                    WHERE id = 'SPCH-PROPOSED'
                      AND kind = 'proposed_appointment'
                )
                AND EXISTS (
                    SELECT 1 FROM task
                    WHERE id = 'TASK-SPCH-FIRST'
                      AND service_id = 'SVC-SPCH-001'
                      AND status = 'open'
                      AND closing_evidence_event_id IS NULL
                )
                AND EXISTS (
                    SELECT 1 FROM service
                    WHERE id = 'SVC-SI-001'
                      AND status = 'in_progress'
                      AND first_visit_on = '2026-10-15'
                      AND first_visit_evidence_event_id = 'SI-FIRST'
                )
                AND EXISTS (
                    SELECT 1 FROM task
                    WHERE id = 'TASK-SI-FIRST'
                      AND service_id = 'SVC-SI-001'
                      AND status = 'closed'
                      AND closing_evidence_event_id = 'SI-FIRST'
                )
            """),
            "T02: independent service states were not preserved.");

        Console.WriteLine("T02_PERSISTED_ACCEPTANCE_PASS");
    }
}
