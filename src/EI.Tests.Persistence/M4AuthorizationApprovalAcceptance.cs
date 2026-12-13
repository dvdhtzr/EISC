using System.Globalization;
using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyAuthorizationApprovalAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        const string path =
            "/cases/DEMO-001/authorizations/approve";

        const string key = "M4-AUTHORIZATION-APPROVAL";

        var body = new AuthorizationApprovalBody(
            "M4-APPROVED-AUTHORIZATION");

        var original = await Scalar(admin, """
            SELECT to_jsonb(a)::text
            FROM "authorization" a
            WHERE id = 'AUTH-SPCH-001'
              AND version = 1
            """);

        var services = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text FROM service s
            """);

        var payments = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        var financial = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(r) ORDER BY r.line_id,r.revision
            )::text FROM revenue_revision r
            """);

        var legacyBilling = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(b) ORDER BY b.id
            )::text FROM billing_line b
            """);

        var unapproved = await ApiPostAsync(
            coordinator, path, body, key, "1");

        Check(
            unapproved.Status == HttpStatusCode.Conflict,
            "Parent request alone permitted replacement.");

        var beforeApproval = await RevenueNow(admin);

        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin, store, "M4-EIOD-APPROVAL-BLOB",
            new
            {
                synthetic = true,
                approval = "M4-APPROVED-AUTHORIZATION",
                request = "M4-VERIFIED-CHANGE",
                service = "SVC-SPCH-001",
                originalVersion = 1,
                replacementUnits = 20,
                effectiveOn = "2026-11-01"
            });

        await Execute(admin, """
            INSERT INTO authorization_change_approval (
                agency_id,id,case_id,service_id,
                change_evidence_id,authorization_id,
                original_version,effective_on,end_date,
                replacement_units,approved_at,approver_id,
                approval_blob_id,reviewer_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-APPROVED-AUTHORIZATION',
                'DEMO-001','SVC-SPCH-001',
                'M4-VERIFIED-CHANGE','AUTH-SPCH-001',
                1,'2026-11-01','2027-01-31',
                20,'2026-10-28T13:00:00Z',
                'SYNTHETIC-EIOD',
                'M4-EIOD-APPROVAL-BLOB','M3-REVIEWER',
                'M3-REVIEWER',clock_timestamp());
            """);

        // Disposable synthetic fixture only. Temporarily
        // exercise the closed state before the valid approval
        // is committed. Restore the fixture for later tests.
        await Execute(admin, """
            UPDATE "case"
            SET status = 'closed'
            WHERE id = 'DEMO-001'
            """);

        try
        {
            var closedCase = await ApiPostAsync(
                coordinator, path, body,
                "M4-CLOSED-AUTHORIZATION-PROBE", "1");

            Check(
                closedCase.Status == HttpStatusCode.Conflict,
                "Closed case permitted a new approval.");

            await using var closedRuntime =
                new NpgsqlConnection(
                    Connection(
                        "eisc_m2_probe",
                        RequiredEnvironment(
                            "EISC_M2_DB_PASSWORD")));

            await closedRuntime.OpenAsync();

            await Execute(closedRuntime, """
                SELECT set_config(
                    'eisc.agency_id','AGY-A',false)
                """);

            async Task RejectClosedInsert(
                string sql,
                string message)
            {
                try
                {
                    await Execute(closedRuntime, sql);

                    throw new InvalidOperationException(
                        "Closed-case database guard bypassed.");
                }
                catch (PostgresException ex)
                    when (ex.SqlState == "23514" &&
                          ex.MessageText == message)
                {
                    // Require the specific independent guard.
                }
            }

            await RejectClosedInsert(
                """
                INSERT INTO authorization_change_receipt (
                    agency_id,id,approval_id,actor_id,
                    request_hash,result_json,
                    created_by,created_at)
                VALUES (
                    'AGY-A',repeat('a',64),
                    'M4-APPROVED-AUTHORIZATION',
                    'OSC-001',repeat('b',64),
                    '{}'::jsonb,'OSC-001',
                    clock_timestamp())
                """,
                "Closed case approval receipt rejected");

            await RejectClosedInsert(
                """
                INSERT INTO "authorization" (
                    agency_id,id,service_id,version,
                    start_date,end_date,balance_units,
                    created_by,created_at)
                VALUES (
                    'AGY-A','AUTH-SPCH-001',
                    'SVC-SPCH-001',2,
                    '2026-11-01','2027-01-31',20,
                    'OSC-001',clock_timestamp())
                """,
                "Closed case authorization insert rejected");

            Check(await True(admin, """
                SELECT count(*) = 0
                FROM authorization_change_receipt
                """),
                "Closed case created an approval receipt.");

            Check(await True(admin, """
                SELECT count(*) = 1
                FROM "authorization"
                WHERE id = 'AUTH-SPCH-001'
                """),
                "Closed case changed authorization history.");
        }
        finally
        {
            await Execute(admin, """
                UPDATE "case"
                SET status = 'open'
                WHERE id = 'DEMO-001'
                """);
        }

        Console.WriteLine(
            "M4_CLOSED_CASE_APPROVAL_GUARD_PASS");

        var probes = new[]
        {
            (
                Result: await ApiPostAsync(
                    anonymous, path, body, key, "1"),
                Expected: 401
            ),
            (
                Result: await ApiPostAsync(
                    biller, path, body, key, "1"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    "/cases/M3-CASE/authorizations/approve",
                    body, key, "1"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, null, "1"),
                Expected: 400
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, null),
                Expected: 428
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, "2"),
                Expected: 409
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"Expected {probe.Expected}; received " +
                $"{(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM "authorization"
            WHERE id = 'AUTH-SPCH-001'
            """),
            "Rejected approval changed authorization history.");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => ApiPostAsync(
                    coordinator, path, body, key, "1")));

        Check(
            responses.All(r => r.Status == HttpStatusCode.OK),
            "Approval workflow failed: " +
            string.Join(" | ", responses.Select(
                r => $"{(int)r.Status}:{r.Body}")));

        Check(
            responses.Select(r => r.Body)
                .Distinct(StringComparer.Ordinal).Count() == 1,
            "Approval replay changed response.");

        using var result = JsonDocument.Parse(
            responses[0].Body);

        Check(
            result.RootElement
                .GetProperty("originalVersion").GetInt32() == 1 &&
            result.RootElement
                .GetProperty("replacementVersion").GetInt32() == 2 &&
            result.RootElement
                .GetProperty("replacementUnits").GetInt32() == 20,
            "Replacement authorization incorrect.");

        var duplicate = await ApiPostAsync(
            coordinator, path, body, key + "-OTHER", "1");

        Check(
            duplicate.Status == HttpStatusCode.Conflict,
            "Different key duplicated replacement.");

        var conflict = await ApiPostAsync(
            coordinator, path, body, key, "2");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Conflicting approval replay accepted.");

        var afterApproval = await RevenueNow(admin);

        string HistoryPath(
            string businessDate,
            DateTimeOffset cutoff,
            string caseId = "DEMO-001",
            string serviceId = "SVC-SPCH-001") =>
            $"/cases/{caseId}/services/{serviceId}/authorization" +
            $"?businessDate={businessDate}&asOf=" +
            Uri.EscapeDataString(
                cutoff.ToString(
                    "O", CultureInfo.InvariantCulture));

        async Task AssertVersion(
            string date,
            DateTimeOffset cutoff,
            int version,
            int units)
        {
            using var response = await coordinator.GetAsync(
                HistoryPath(date, cutoff));

            var responseBody =
                await response.Content.ReadAsStringAsync();

            Check(
                response.StatusCode == HttpStatusCode.OK,
                "Authorization history failed: " + responseBody);

            using var parsed = JsonDocument.Parse(responseBody);

            Check(
                parsed.RootElement.GetProperty("version")
                    .GetInt32() == version &&
                parsed.RootElement.GetProperty("units")
                    .GetInt32() == units &&
                parsed.RootElement.GetProperty(
                    "replacementEffective").GetBoolean() ==
                    (version == 2),
                "Incorrect authorization date/version selection.");
        }

        // Business-effective and system-known cutoffs
        // must remain independent.
        await AssertVersion(
            "2026-11-05", beforeApproval, 1, 40);

        await AssertVersion(
            "2026-10-31", afterApproval, 1, 40);

        await AssertVersion(
            "2026-11-01", afterApproval, 2, 20);

        await AssertVersion(
            "2026-11-05", afterApproval, 2, 20);

        using var noCert = await anonymous.GetAsync(
            HistoryPath("2026-11-05", afterApproval));

        using var wrongRole = await biller.GetAsync(
            HistoryPath("2026-11-05", afterApproval));

        using var wrongCase = await coordinator.GetAsync(
            HistoryPath(
                "2026-11-05", afterApproval,
                "M3-CASE"));

        Check(
            noCert.StatusCode == HttpStatusCode.Unauthorized &&
            wrongRole.StatusCode == HttpStatusCode.Forbidden &&
            wrongCase.StatusCode == HttpStatusCode.Forbidden,
            "Unauthorized authorization history disclosed.");

        // Independently challenge the new database guard.
        await using var runtime = new NpgsqlConnection(
            Connection(
                "eisc_m2_probe",
                RequiredEnvironment("EISC_M2_DB_PASSWORD")));

        await runtime.OpenAsync();

        await Execute(runtime, """
            SELECT set_config('eisc.agency_id','AGY-A',false)
            """);

        try
        {
            await Execute(runtime, """
                INSERT INTO "authorization" (
                    agency_id,id,service_id,version,
                    start_date,end_date,balance_units,
                    created_by,created_at)
                VALUES (
                    'AGY-A','AUTH-SPCH-001',
                    'SVC-SPCH-001',3,
                    '2026-11-01','2027-01-31',1,
                    'OSC-001',clock_timestamp())
                """);

            throw new InvalidOperationException(
                "Database accepted unapproved authorization.");
        }
        catch (PostgresException ex)
            when (ex.SqlState == "23514")
        {
            // Independent database rejection required.
        }

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'authorization_change_approval','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','authorization','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','authorization','DELETE')
            """),
            "Runtime can fabricate or rewrite approvals.");

        Check(
            Equals(original, await Scalar(admin, """
                SELECT to_jsonb(a)::text
                FROM "authorization" a
                WHERE id = 'AUTH-SPCH-001'
                  AND version = 1
                """)) &&
            Equals(services, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text FROM service s
                """)) &&
            Equals(payments, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)) &&
            Equals(financial, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(r) ORDER BY r.line_id,r.revision
                )::text FROM revenue_revision r
                """)) &&
            Equals(legacyBilling, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(b) ORDER BY b.id
                )::text FROM billing_line b
                """)),
            "Approval modified original or financial history.");

        Check(await True(admin, """
            SELECT count(*) = 2
            FROM "authorization"
            WHERE id = 'AUTH-SPCH-001'
            """),
            "Authorization version count incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM authorization_change_receipt
            """),
            "Authorization receipt count incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 1 FROM audit_event
            WHERE action = 'register_authorization_approval'
            """),
            "Authorization approval audit duplicated.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Authorization approval damaged audit chain.");

        Console.WriteLine("M4_AUTHORIZATION_APPROVAL_PASS");
        Console.WriteLine("M4_AUTHORIZATION_BITEMPORAL_PASS");
        Console.WriteLine("M4_AUTHORIZATION_INSERT_GUARD_PASS");
        Console.WriteLine("M4_T10_APPROVED_CHANGE_PASS");

        await VerifyCompletionActionsAsync(
            admin, coordinator, biller, anonymous);
    }
}