using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task QualifySpecializedClosureAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous,
        string taskId,
        string evidenceId,
        string registrationId)
    {
        var cutoff = await RevenueNow(admin);

        var initial = await ReadTaskThroughApiAsync(
            coordinator, taskId, cutoff);

        Check(
            initial.GetProperty("status").GetString() ==
                "open",
            "Specialized task not initially open.");

        var path =
            $"/cases/DEMO-001/tasks/{taskId}/close";

        var body = new TaskCloseBody(evidenceId);
        var key = "M4-SPECIALIZED-" + taskId;

        var before = await Count(
            admin,
            "SELECT count(*) FROM task_close_receipt");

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
                    $"/cases/M3-CASE/tasks/{taskId}/close",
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
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path,
                    new TaskCloseBody("E01"), key, "1"),
                Expected: 409
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"{taskId}: expected {probe.Expected}, " +
                $"received {(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(
            await Count(
                admin,
                "SELECT count(*) FROM task_close_receipt")
                == before,
            "Rejected specialized closure created receipt.");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => ApiPostAsync(
                    coordinator, path, body, key, "1")));

        Check(
            responses.All(r =>
                r.Status == HttpStatusCode.OK),
            "Specialized closure failed: " +
            string.Join(
                " | ",
                responses.Select(r =>
                    $"{(int)r.Status}:{r.Body}")));

        Check(
            responses.Select(r => r.Body)
                .Distinct(StringComparer.Ordinal)
                .Count() == 1,
            "Specialized closure replay body changed.");

        using var result = JsonDocument.Parse(
            responses[0].Body);

        var closedAt = result.RootElement
            .GetProperty("closedAt")
            .GetDateTimeOffset();

        var historical = await ReadTaskThroughApiAsync(
            coordinator, taskId, cutoff);

        var current = await ReadTaskThroughApiAsync(
            coordinator, taskId, closedAt);

        Check(
            initial.GetRawText() ==
                historical.GetRawText() &&
            current.GetProperty("status").GetString() ==
                "closed" &&
            current.GetProperty("version").GetInt32() == 2,
            "Specialized closure changed historical state.");

        Check(await Scalar(admin, """
            SELECT count(*) = 1
            FROM task_close_receipt
            WHERE task_id = @task
              AND event_id = @event
              AND stage_evidence_id = @registration
            """,
            ("task", taskId),
            ("event", evidenceId),
            ("registration", registrationId)) is true,
            "Exact specialized receipt binding missing.");

        Check(
            await Count(
                admin,
                "SELECT count(*) FROM task_close_receipt")
                == before + 1,
            "Specialized closure duplicated receipt.");

        var conflicting = await ApiPostAsync(
            coordinator, path,
            new TaskCloseBody("E01"), key, "1");

        var duplicate = await ApiPostAsync(
            coordinator, path,
            body, key + "-OTHER", "1");

        Check(
            conflicting.Status == HttpStatusCode.Conflict &&
            duplicate.Status == HttpStatusCode.Conflict,
            "Conflicting specialized replay accepted.");
    }

    private static async Task VerifySpecializedTasksAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin, store, "M4-SPEECH-FIRST-BLOB",
            new
            {
                synthetic = true,
                caseId = CaseId,
                serviceId = "SVC-SPCH-001",
                completedVisit = "2026-11-05"
            });

        // Independent fictional evidence acquisition.
        // An ordinary coordinator cannot register it.
        await Execute(admin, """
            INSERT INTO event (
                agency_id,id,case_id,kind,author_id,
                channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-SPEECH-FIRST',
                'DEMO-001','first_visit','M3-REVIEWER',
                'written',
                '2026-11-05T14:00:00Z',
                '2026-11-05T14:30:00Z',
                '[{
                    "id":"SVC-SPCH-001",
                    "text":"Synthetic actual first visit.",
                    "attributedTo":"synthetic reviewer"
                }]'::jsonb,
                'M4-SPEECH-FIRST-BLOB',
                '2026-11-05T14:00:00Z',
                clock_timestamp(),
                'M3-REVIEWER',clock_timestamp()),
            (
                'AGY-A','M4-HEALTH-RECEIVED',
                'DEMO-001',
                'signed_health_evidence_received',
                'M3-REVIEWER','written',NULL,NULL,
                '[{
                    "id":"health-document",
                    "text":"Synthetic signed health evidence.",
                    "attributedTo":"synthetic reviewer"
                }]'::jsonb,
                'M4-SIGNED-HEALTH-BLOB',
                '2026-11-05T14:00:00Z',
                clock_timestamp(),
                'M3-REVIEWER',clock_timestamp());
            """);

        var speechPath =
            "/cases/DEMO-001/tasks/TASK-SPCH-FIRST/close";

        var healthPath =
            "/cases/DEMO-001/tasks/TASK-HEALTH/close";

        var unverifiedVisit = await ApiPostAsync(
            coordinator, speechPath,
            new TaskCloseBody("M4-SPEECH-FIRST"),
            "M4-UNVERIFIED-VISIT", "1");

        var unboundHealth = await ApiPostAsync(
            coordinator, healthPath,
            new TaskCloseBody("M4-HEALTH-RECEIVED"),
            "M4-UNBOUND-HEALTH", "1");

        Check(
            unverifiedVisit.Status ==
                HttpStatusCode.Conflict &&
            unboundHealth.Status ==
                HttpStatusCode.Conflict,
            "Unregistered or unbound evidence accepted.");

        var serviceBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text FROM service s
            """);

        var authorizationBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(a) ORDER BY a.id,a.version
            )::text FROM "authorization" a
            """);

        var paymentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        await Execute(admin, """
            INSERT INTO case_stage_evidence (
                agency_id,id,case_id,kind,blob_id,
                event_id,service_id,reviewer_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-VERIFIED-SPEECH-VISIT',
                'DEMO-001','verified_first_visit',
                'M4-SPEECH-FIRST-BLOB',
                'M4-SPEECH-FIRST','SVC-SPCH-001',
                'M3-REVIEWER','M3-REVIEWER',
                clock_timestamp()),
            (
                'AGY-A','M4-BOUND-HEALTH',
                'DEMO-001','signed_health_evidence',
                'M4-SIGNED-HEALTH-BLOB',
                'M4-HEALTH-RECEIVED',NULL,
                'M3-REVIEWER','M3-REVIEWER',
                clock_timestamp());
            """);

        var wrongEvidence = await ApiPostAsync(
            coordinator,
            speechPath,
            new TaskCloseBody("M4-HEALTH-RECEIVED"),
            "M4-WRONG-EVIDENCE-KIND", "1");

        Check(
            wrongEvidence.Status == HttpStatusCode.Conflict,
            "Wrong evidence category accepted.");

        await QualifySpecializedClosureAsync(
            admin,
            coordinator,
            biller,
            anonymous,
            "TASK-SPCH-FIRST",
            "M4-SPEECH-FIRST",
            "M4-VERIFIED-SPEECH-VISIT");

        await QualifySpecializedClosureAsync(
            admin,
            coordinator,
            biller,
            anonymous,
            "TASK-HEALTH",
            "M4-HEALTH-RECEIVED",
            "M4-BOUND-HEALTH");

        var staffing = await ReadOperationalDecisionAsync(
            coordinator, "staffing");

        var services = staffing.GetProperty("services")
            .EnumerateArray()
            .ToDictionary(
                s => s.GetProperty("serviceId").GetString()!);

        var speech = services["SVC-SPCH-001"];
        var instruction = services["SVC-SI-001"];

        Check(
            speech.GetProperty("firstVisitConfirmed")
                .GetBoolean() &&
            speech.GetProperty("firstVisitOn")
                .GetString() == "2026-11-05" &&
            speech.GetProperty("effectiveStatus")
                .GetString() == "in_progress" &&
            !speech.GetProperty("needsFirstVisitReview")
                .GetBoolean() &&
            instruction.GetProperty("firstVisitOn")
                .GetString() == "2026-10-15",
            "Service-specific first-visit projection failed.");

        // Later correction invalidates the current
        // confirmation without rewriting closure history.
        var correction = new AppendEventBody(
            "first_visit_disputed",
            null,
            "written",
            null,
            null,
            [
                new ConfirmedFact(
                    "SVC-SPCH-001",
                    "Synthetic first visit disputed.",
                    "osc")
            ],
            "M4-SPEECH-FIRST-BLOB",
            new DateTimeOffset(
                2026, 11, 5, 14, 0, 0, TimeSpan.Zero),
            "M4-SPEECH-FIRST",
            null);

        var corrected = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/events",
            correction,
            "M4-FIRST-VISIT-CORRECTION",
            "M4-SPEECH-FIRST");

        Check(
            corrected.Status == HttpStatusCode.OK,
            "First-visit correction failed: " +
            corrected.Body);

        var revised = await ReadOperationalDecisionAsync(
            coordinator, "staffing");

        var disputedSpeech = revised
            .GetProperty("services")
            .EnumerateArray()
            .Single(s =>
                s.GetProperty("serviceId").GetString() ==
                    "SVC-SPCH-001");

        Check(
            !disputedSpeech
                .GetProperty("firstVisitConfirmed")
                .GetBoolean() &&
            disputedSpeech
                .GetProperty("confirmationRequiresReview")
                .GetBoolean(),
            "Superseded first visit not surfaced for review.");

        Check(
            Equals(serviceBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text FROM service s
                """)) &&
            Equals(authorizationBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(a) ORDER BY a.id,a.version
                )::text FROM "authorization" a
                """)) &&
            Equals(paymentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)),
            "Specialized closure changed protected history.");

        Check(await True(admin, """
            SELECT count(*) = 2
            FROM audit_event
            WHERE action = 'close_specialized_task'
            """),
            "Specialized closure audit effects duplicated.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'case_stage_evidence','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','service','UPDATE')
            """),
            "Runtime can fabricate verification or rewrite services.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Specialized task audit chain invalid.");

        Console.WriteLine(
            "M4_SPECIALIZED_TASK_CLOSURE_PASS");

        Console.WriteLine(
            "M4_FIRST_VISIT_CORRECTION_REVIEW_PASS");

        await VerifyStaffingActionsAsync(
            admin, coordinator, biller, anonymous);
    }
}