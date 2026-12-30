using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string PolicyPath = "/api/workspace/policy-values";

    // A policy value is proposed and approved by different people over HTTPS,
    // and has no effect before that.
    private static async Task VerifyM19PolicyValuesAsync(NpgsqlConnection admin, string password)
    {
        const string manager = "M19-ADMIN", proposer = "M19-SUPERVISOR-A", twin = "M19-SUPERVISOR-A2",
            approver = "M19-SUPERVISOR-B", coordinator = "M19-COORDINATOR";
        var key = RandomNumberGenerator.GetBytes(32);
        var directory = Path.Combine(Path.GetTempPath(), "eisc-m19-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var people = new Dictionary<string, (string Password, byte[] Secret)>();
            foreach (var (id, role) in new[] { (manager, "admin"), (proposer, "supervisor"), (twin, "supervisor"),
                (approver, "supervisor"), (coordinator, "coordinator") })
            {
                people[id] = (LocalCredentialCrypto.NewToken(), LocalCredentialCrypto.NewTotpSecret());
                await LocalAccountProvisioner.ProvisionAsync(Connection("postgres", password), Agency, id,
                    id.ToLowerInvariant(), role, people[id].Password, people[id].Secret, key);
            }
            // The same person holds two accounts.
            await Execute(admin, $"""
                UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{proposer}') WHERE id='{twin}'
                """);

            using var server = CreateApiCertificate("CN=127.0.0.1", true);
            using var certificate = CreateApiCertificate("CN=EISC M19 test", false);
            var pfxPassword = LocalCredentialCrypto.NewToken();
            string At(string name) => Path.Combine(directory, name);
            await File.WriteAllBytesAsync(At("server.pfx"), server.Export(X509ContentType.Pfx, pfxPassword));
            await File.WriteAllTextAsync(At("bindings.json"), JsonSerializer.Serialize(
                new[] { new ClientCertificateBinding(Pin(certificate), manager) }, ApiJson));
            await File.WriteAllBytesAsync(At("totp.key"), key);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(At("totp.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var port = FreeLoopbackPort();
            var origin = $"https://127.0.0.1:{port}";
            await using var app = ApiHost.Build(
            [
                "--environment=Production", "--Features:AiEnabled=false", "--Agency:Id=" + Agency,
                "--ConnectionStrings:RuntimeDb=" + Connection("eisc_m2_probe", password),
                "--Api:ServerCertificatePath=" + At("server.pfx"), "--Api:ServerCertificatePassword=" + pfxPassword,
                "--Api:ClientBindingsPath=" + At("bindings.json"), "--Api:BindAddress=127.0.0.1", "--Api:Port=" + port,
                "--BrowserAuth:Enabled=true", "--BrowserAuth:Origin=" + origin,
                "--BrowserAuth:KeyPath=" + At("totp.key"), "--BrowserAuth:DataMode=synthetic"
            ]);
            await app.StartAsync();

            var clients = new Dictionary<string, (HttpClient Client, string? Csrf)>
                { [""] = (CreateApiClient(new Uri(origin), server, null), null) };

            async Task<(HttpStatusCode Status, JsonElement Body)> Send(string actor, string path, object? body = null,
                bool protect = true)
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
                request.Headers.Add("X-EISC-Request", "browser");
                if (body is not null)
                {
                    request.Headers.Add("Origin", origin);
                    request.Content = JsonContent.Create(body, options: ApiJson);
                }
                if (body is not null && protect && clients[actor].Csrf is { } csrf) request.Headers.Add("X-EISC-CSRF", csrf);
                using var response = await clients[actor].Client.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
            }

            foreach (var (id, (secretPassword, secret)) in people)
            {
                clients[id] = (CreateApiClient(new Uri(origin), server, null), null);
                var challenge = await Send(id, "/api/auth/password",
                    new { username = id.ToLowerInvariant(), password = secretPassword });
                var session = await Send(id, "/api/auth/mfa", new
                {
                    challengeToken = challenge.Body.GetProperty("challengeToken").GetString(),
                    code = M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30)
                });
                clients[id] = (clients[id].Client, session.Body.GetProperty("csrfToken").GetString());
            }

            async Task<JsonElement> Expect(HttpStatusCode expected, string actor, string path, object? body, string message)
            {
                var result = await Send(actor, path, body);
                Check(result.Status == expected, $"{message}: {result.Status} {result.Body}");
                return result.Body;
            }
            async Task Conflict(string code, string actor, string path, object body)
            {
                var result = await Expect(HttpStatusCode.Conflict, actor, path, body, "Expected " + code);
                Check(result.GetProperty("code").GetString() == code, $"Expected {code}: {result}");
            }
            static string NewId() => Guid.NewGuid().ToString("N");
            const string proposals = PolicyPath + "/proposals";
            static string Decision(string id) => $"{proposals}/{id}/decision";
            object Deadline(string id, string rule, int days, string from = "2027-01-01", string? to = null,
                string activity = "initial_contact", string basis = "invented") => new
            {
                id, ruleId = rule, activity, source = "Synthetic procedure", section = "Section 1",
                effectiveFrom = from, effectiveTo = to, basis,
                value = new { calendar_days = days, anchor_is_day_one = true }
            };
            object Approve(string reason = "Checked against the synthetic source") => new { decision = "approved", reason };
            Task<long> Rules() => Count(admin, "SELECT count(*) FROM policy_rule");
            var rules = await Rules();

            // Only administrators and supervisors, with a protected request.
            Check((await Send("", PolicyPath)).Status == HttpStatusCode.Unauthorized, "Policy values are public.");
            await Expect(HttpStatusCode.Forbidden, coordinator, PolicyPath, null, "A coordinator read policy values");
            await Expect(HttpStatusCode.Forbidden, coordinator, proposals, Deadline(NewId(), "M19-CONTACT", 2), "A coordinator proposed");
            Check((await Send(proposer, proposals, Deadline(NewId(), "M19-CONTACT", 2), protect: false)).Status
                == HttpStatusCode.Forbidden, "An unprotected proposal was accepted.");
            foreach (var invalid in new[]
            {
                Deadline(NewId(), "M19-CONTACT", 0), Deadline("not-an-id", "M19-CONTACT", 2),
                Deadline(NewId(), "bad id", 2), Deadline(NewId(), "M19-CONTACT", 2, activity: "unknown"),
                Deadline(NewId(), "M19-CONTACT", 2, "2027-02-01", "2027-01-01"),
                Deadline(NewId(), "M19-CONTACT", 2, basis: "guessed")
            })
                await Expect(HttpStatusCode.BadRequest, proposer, proposals, invalid, "An invalid proposal was accepted");

            // A repeated save is stored once and a changed one is refused.
            var first = NewId();
            var view = await Expect(HttpStatusCode.OK, proposer, proposals, Deadline(first, "M19-CONTACT", 2), "Not proposed");
            Check(view.GetProperty("proposals").GetArrayLength() == 1 &&
                !view.GetProperty("proposals")[0].GetProperty("canDecide").GetBoolean(), $"Unexpected proposal: {view}");
            await Expect(HttpStatusCode.OK, proposer, proposals, Deadline(first, "M19-CONTACT", 2), "A repeated save failed");
            await Conflict("policy_request_reused", proposer, proposals, Deadline(first, "M19-CONTACT", 3));
            Check(await Count(admin, "SELECT count(*) FROM policy_proposal WHERE id='" + first + "'") == 1 && await Rules() == rules,
                "A proposal took effect or was stored twice.");

            // The proposer, their second account and an administrator cannot approve.
            foreach (var actor in new[] { proposer, twin, manager, coordinator })
                await Expect(HttpStatusCode.Forbidden, actor, Decision(first), Approve(), actor + " approved");
            await Expect(HttpStatusCode.BadRequest, approver, Decision(first), Approve("short"), "No reason was needed");
            await Expect(HttpStatusCode.BadRequest, approver, Decision(first), new { decision = "maybe", reason = "Synthetic reason" }, "An unknown decision");
            Check(await Rules() == rules, "A refused approval took effect.");

            view = await Expect(HttpStatusCode.OK, approver, Decision(first), Approve(), "Not approved");
            var rule = view.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("id").GetString() == "M19-CONTACT");
            Check(rule.GetProperty("version").GetInt32() == 1 && rule.GetProperty("status").GetString() == "upcoming" &&
                rule.GetProperty("jurisdiction").GetString() == "NYC" && rule.GetProperty("basis").GetString() == "invented" &&
                rule.GetProperty("proposedBy").GetString() == proposer && rule.GetProperty("createdBy").GetString() == approver,
                $"Unexpected approved value: {rule}");
            await Expect(HttpStatusCode.OK, approver, Decision(first), Approve(), "A repeated approval failed");
            await Conflict("policy_proposal_decided", approver, Decision(first), new { decision = "declined", reason = "Changed my mind" });
            Check(await Rules() == rules + 1, "An approval was stored twice.");

            // Two rules may not cover the same activity and date.
            await Conflict("policy_period_overlaps", proposer, proposals, Deadline(NewId(), "M19-OTHER", 3));
            await Expect(HttpStatusCode.OK, proposer, proposals,
                Deadline(NewId(), "M19-EARLIER", 3, "2026-01-01", "2026-12-31"), "A separate period was refused");
            await Conflict("policy_rule_id_used", proposer, proposals,
                Deadline(NewId(), "M19-CONTACT", 3, activity: "initial_appointment"));
            string left = NewId(), right = NewId();
            await Expect(HttpStatusCode.OK, proposer, proposals,
                Deadline(left, "M19-LEFT", 3, activity: "initial_appointment"), "Not proposed");
            await Expect(HttpStatusCode.OK, manager, proposals,
                Deadline(right, "M19-RIGHT", 4, activity: "initial_appointment"), "An administrator could not propose");
            await Expect(HttpStatusCode.OK, approver, Decision(left), Approve(), "Not approved");
            await Conflict("policy_period_overlaps", approver, Decision(right), Approve());

            // Two signing systems are separate values. The same system twice is not.
            object Signing(string id, string ruleId, string system) => new
            {
                id, ruleId, activity = "papone_external_signing", source = "Synthetic procedure", section = "Signing",
                effectiveFrom = "2027-01-01", basis = "agency_approved", value = new { approved = true, system }
            };
            string one = NewId(), two = NewId();
            await Expect(HttpStatusCode.OK, proposer, proposals, Signing(one, "M19-SIGN-A", "Synthetic A"), "Not proposed");
            await Expect(HttpStatusCode.OK, approver, Decision(one), Approve(), "Not approved");
            await Expect(HttpStatusCode.OK, proposer, proposals, Signing(two, "M19-SIGN-B", "Synthetic B"), "A second system was refused");
            await Conflict("policy_period_overlaps", proposer, proposals, Signing(NewId(), "M19-SIGN-C", "Synthetic A"));

            // A version based on a value that changed meanwhile must be proposed again.
            string v2 = NewId(), stale = NewId();
            await Expect(HttpStatusCode.OK, proposer, proposals, Deadline(v2, "M19-CONTACT", 3, "2027-03-01"), "Not proposed");
            await Expect(HttpStatusCode.OK, proposer, proposals, Deadline(stale, "M19-CONTACT", 4, "2027-03-01"), "Not proposed");
            await Expect(HttpStatusCode.OK, approver, Decision(v2), Approve(), "Not approved");
            await Conflict("policy_value_changed", approver, Decision(stale), Approve());
            // Only the proposer withdraws, and only another supervisor declines.
            object withdrawn = new { decision = "withdrawn", reason = "Proposed by mistake" };
            await Expect(HttpStatusCode.Forbidden, approver, Decision(stale), withdrawn, "Someone else withdrew");
            await Expect(HttpStatusCode.Forbidden, proposer, Decision(stale), new { decision = "declined", reason = "Not my decision" }, "The proposer declined");
            await Expect(HttpStatusCode.OK, proposer, Decision(stale), withdrawn, "Not withdrawn");
            view = await Expect(HttpStatusCode.OK, approver, Decision(two), new { decision = "declined", reason = "Not used here" }, "Not declined");
            Check(view.GetProperty("decisions").EnumerateArray().Count(d =>
                d.GetProperty("decision").GetString() is "withdrawn" or "declined") == 2, $"Decisions are missing: {view}");
            await Expect(HttpStatusCode.Forbidden, approver, Decision(NewId()), Approve(), "An unknown proposal");

            // The browser's database login has the checked functions and nothing else.
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','policy_proposal','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','policy_proposal_decision','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('eisc_runtime','policy_rule','INSERT,UPDATE,DELETE')
                    AND NOT has_function_privilege('eisc_packet_operator','eisc_policy_decide(text,text,text,text)','EXECUTE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_policy\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE target_kind='policy_proposal')
                        = (SELECT count(*) FROM policy_proposal)+(SELECT count(*) FROM policy_proposal_decision)
                """), "Unexpected policy privileges or audit history.");
            await Reject<PostgresException>(() => Execute(admin, "UPDATE policy_proposal SET section='x'"));
            await Reject<PostgresException>(() => Execute(admin, "DELETE FROM policy_proposal_decision"));
            await Reject<PostgresException>(() => Execute(admin, "TRUNCATE policy_proposal CASCADE"));

            foreach (var (client, _) in clients.Values) client.Dispose();
            Console.WriteLine("M19_POLICY_VALUES_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, true);
        }
    }

    // Runs in the prepared demo workspace after the M14 billing journey. A new
    // rate prices later days, and leaves everything already calculated alone.
    private static async Task VerifyM19BillingRateAsync(NpgsqlConnection admin, string password, SliceSend send)
    {
        const string service = "SVC-DEMO-SC", rate = "service_coordination_rate";
        var connection = Connection("eisc_m2_probe", password);
        var billing = new ScopedRevenueRepository(connection, Agency);
        var policies = new ScopedEventRepository(connection, Agency);
        var biller = new RepositoryIdentity(Agency, "OSC-001", "billing");
        var reviewer = new RepositoryIdentity(Agency, "DEMO-REVIEWER", "audit");
        var ruleId = (string)(await Scalar(admin, $"SELECT id FROM policy_rule WHERE activity='{rate}'"))!;
        const string prices = "SELECT jsonb_agg(to_jsonb(r) ORDER BY line_id,revision)::text FROM revenue_revision r";
        const string clocks = "SELECT jsonb_agg(to_jsonb(t) ORDER BY id)::text FROM task t";

        await Execute(admin, """
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            SELECT agency_id,'M19-CALL-'||n,case_id,kind,author_id,channel,start_ts+n*interval '1 day',end_ts+n*interval '1 day',
                confirmed_facts,source_blob_id,bt_effective_at+n*interval '1 day',clock_timestamp(),created_by,clock_timestamp()
            FROM event CROSS JOIN generate_series(1,2) n WHERE id='DEMO-CALL-1102-A'
            """);
        async Task<string> Evidence(BillingReviewBody body, int revision) =>
            JsonSerializer.SerializeToElement(await billing.DecideBillingReviewAsync(reviewer,
                new(CaseId, Guid.NewGuid().ToString("N"), revision, body))).GetProperty("evidence")[0].GetProperty("id").GetString()!;
        foreach (var n in new[] { 1, 2 })
            await Evidence(new("activity", service, "Synthetic call log", EventId: "M19-CALL-" + n), 0);
        async Task<string[]> Holds(string day) =>
            [.. (await SliceReadAsync(send, BillingRoot + "/lines")).GetProperty("candidates").EnumerateArray()
                .Single(c => c.GetProperty("day").GetString() == day).GetProperty("holds").EnumerateArray().Select(h => h.GetString()!)];
        Task<RevenueResult> Calculate(int day) => billing.CalculateDayAsync(
            biller, CaseId, service, new DateOnly(2026, 11, day), Guid.NewGuid().ToString("N"));
        Task<RevenueResult> Act(string line, string operation, int revision, string? evidence) =>
            billing.ExecuteStableAsync(biller, new(CaseId, service, line, operation, revision,
                Guid.NewGuid().ToString("N"), EvidenceId: evidence));
        BillingReviewBody Eligible(string line) => new("eligibility", service, "Synthetic claim file", LineId: line,
            CredentialsVerified: true, DuplicateClear: true, TimingClear: true);

        async Task Change(string activity, string rule, string from, string value)
        {
            var id = Guid.NewGuid().ToString("N");
            await policies.ProposePolicyValueAsync(new(Agency, "OSC-001", "audit"), new(id, rule, activity,
                "Synthetic rate letter", "Page 1", DateOnly.Parse(from), null, "invented",
                JsonSerializer.Deserialize<JsonElement>(value)));
            await Reject<UnauthorizedAccessException>(() => policies.DecidePolicyValueAsync(
                new(Agency, "OSC-001", "audit"), id, "approved", "My own proposal"));
            Check(await Count(admin, "SELECT count(*) FROM policy_rule r JOIN policy_proposal p ON p.agency_id=r.agency_id " +
                $"AND p.rule_id=r.id AND p.base_version<r.version WHERE p.id='{id}'") == 0, "A proposal already has effect.");
            await policies.DecidePolicyValueAsync(reviewer, id, "approved", "Checked the synthetic letter");
        }

        // This day is calculated before the new rate, and submitted never.
        var older = await Calculate(3);
        Check(older.Line is { Units: 1, Amount: 19.09m, HoldReasons.Length: 0 }, $"The first day is wrong: {older.Line}");
        var before = await Scalar(admin, prices);
        var tasks = await Scalar(admin, clocks);
        await Change(rate, ruleId, "2026-11-04", """{"currency":"USD","amountPerUnit":21.50}""");
        var dayRule = (string)(await Scalar(admin, "SELECT id FROM policy_rule WHERE activity='referral_day_45' LIMIT 1"))!;
        await Change("referral_day_45", dayRule, "2026-01-01", """{"calendar_days":45,"anchor_is_day_one":true}""");
        Check(Equals(before, await Scalar(admin, prices)) && Equals(tasks, await Scalar(admin, clocks)),
            "A new value changed an earlier billing line or deadline.");

        Check((await Holds("2026-11-04")).Length == 0, "The new rate stopped a day it covers.");
        var newer = await Calculate(4);
        Check(newer.Line is { Units: 1, Amount: 21.50m, HoldReasons.Length: 0 }, $"The new rate was not used: {newer.Line}");

        // Both days can still be released, each with the rate of its day.
        foreach (var (line, amount) in new[] { (older.Line.LineId, 19.09m), (newer.Line.LineId, 21.50m) })
        {
            await Act(line, "validate", 1, await Evidence(Eligible(line), 1));
            var released = await Act(line, "release", 2, await Evidence(Eligible(line), 2));
            Check(released.Line.State == "Released" && released.Line.Amount == amount,
                $"{line} was not released at {amount}: {released.Line}");
        }

        // A later correction of that rate stops the release of a line priced before it.
        await Execute(admin, """
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            SELECT agency_id,'M19-CALL-3',case_id,kind,author_id,channel,start_ts+interval '3 days',end_ts+interval '3 days',
                confirmed_facts,source_blob_id,bt_effective_at+interval '3 days',clock_timestamp(),created_by,clock_timestamp()
            FROM event WHERE id='DEMO-CALL-1102-A'
            """);
        await Evidence(new("activity", service, "Synthetic call log", EventId: "M19-CALL-3"), 0);
        var held = await Calculate(5);
        await Change(rate, ruleId, "2026-11-05", """{"currency":"USD","amountPerUnit":22.00}""");
        var refused = await Act(held.Line.LineId, "validate", 1, await Evidence(Eligible(held.Line.LineId), 1));
        Check(refused.Line.State != "Validated" && refused.Line.Amount == 21.50m,
            $"A line at a replaced rate went forward: {refused.Line}");

        // The reviewer export says who proposed and approved the values that a case used.
        var root = Path.Combine(Path.GetTempPath(), "eisc-m19-" + Guid.NewGuid().ToString("N"));
        try
        {
            await new AuditExportService(connection, new WindowsFileBlobStore(root)).WriteAsync(
                new(Agency, "OSC-001", CaseId, "M19-EXPORT", "internal_review", "Synthetic lead"), CancellationToken.None);
            var text = string.Concat(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
            Check(text.Contains("\"policy_proposal\"", StringComparison.Ordinal) &&
                text.Contains("\"policy_proposal_decision\"", StringComparison.Ordinal) &&
                text.Contains("Checked the synthetic letter", StringComparison.Ordinal),
                "The export does not show how the policy values were approved.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Console.WriteLine("M19_POLICY_BILLING_PASS");
    }
}
