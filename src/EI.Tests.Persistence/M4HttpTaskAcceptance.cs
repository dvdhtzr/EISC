using System.Globalization;
using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task<JsonElement> ReadTaskThroughApiAsync(
        HttpClient client,
        string taskId,
        DateTimeOffset asOf)
    {
        using var response = await client.GetAsync(
            "/cases/DEMO-001?asOf=" +
            Uri.EscapeDataString(
                asOf.ToString(
                    "O",
                    CultureInfo.InvariantCulture)));

        Check(response.StatusCode == HttpStatusCode.OK,
            "Task history HTTP request failed.");

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        return document.RootElement
            .GetProperty("tasks")
            .EnumerateArray()
            .Single(t =>
                t.GetProperty("id").GetString() == taskId)
            .Clone();
    }

    private static async Task VerifyHttpTaskLifecycleAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous,
        string taskId,
        DateTimeOffset originalKnownAt)
    {
        var initial = await ReadTaskThroughApiAsync(
            coordinator, taskId, originalKnownAt);

        Check(
            initial.GetProperty("status").GetString() ==
                "open" &&
            initial.GetProperty("version").GetInt32() == 1 &&
            initial.GetProperty("closingEvidenceEventId")
                .ValueKind == JsonValueKind.Null,
            "Derived task was not visible as open.");

        var start = new DateTimeOffset(
            2026, 10, 27, 14, 0, 0,
            TimeSpan.Zero);

        var completion = new AppendEventBody(
            "coordinator_followup_completed",
            "PRN-001",
            "live_phone",
            start,
            start.AddMinutes(2),
            [
                new ConfirmedFact(
                    taskId,
                    "Coordinator confirms the callback was completed.",
                    "osc")
            ],
            null,
            start,
            null,
            null);

        var recorded = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/events",
            completion,
            "M4-TASK-COMPLETION-EVIDENCE",
            "new");

        Check(recorded.Status == HttpStatusCode.OK,
            "Could not record completion evidence: " +
            recorded.Body);

        using var evidenceResponse =
            JsonDocument.Parse(recorded.Body);

        var evidenceId = evidenceResponse.RootElement
            .GetProperty("event")
            .GetProperty("id")
            .GetString()!;

        var body = new TaskCloseBody(evidenceId);

        var path =
            $"/cases/DEMO-001/tasks/{taskId}/close";

        const string key = "M4-CLOSE-E01-FOLLOWUP";

        var receiptsBefore = await Count(
            admin, "SELECT count(*) FROM task_close_receipt");

        var auditBefore = await Count(
            admin,
            "SELECT count(*) FROM audit_event " +
            "WHERE action = 'close_followup_task'");

        var noCertificate = await ApiPostAsync(
            anonymous, path, body, key, "1");

        Check(
            noCertificate.Status ==
                HttpStatusCode.Unauthorized,
            "Anonymous task closure accepted.");

        var wrongRole = await ApiPostAsync(
            biller, path, body, key, "1");

        Check(
            wrongRole.Status ==
                HttpStatusCode.Forbidden,
            "Biller could close coordinator task.");

        var wrongCase = await ApiPostAsync(
            coordinator,
            $"/cases/M3-CASE/tasks/{taskId}/close",
            body,
            key,
            "1");

        Check(
            wrongCase.Status ==
                HttpStatusCode.Forbidden,
            "Cross-case task closure accepted.");

        var missingKey = await ApiPostAsync(
            coordinator, path, body, null, "1");

        Check(
            missingKey.Status ==
                HttpStatusCode.BadRequest,
            "Missing task idempotency key accepted.");

        var missingVersion = await ApiPostAsync(
            coordinator, path, body, key, null);

        Check(
            (int)missingVersion.Status == 428,
            "Missing task version accepted.");

        var wrongVersion = await ApiPostAsync(
            coordinator, path, body, key, "2");

        Check(
            wrongVersion.Status ==
                HttpStatusCode.Conflict,
            "Incorrect task version accepted.");

        var unrelatedEvidence = await ApiPostAsync(
            coordinator,
            path,
            new TaskCloseBody("E01"),
            key,
            "1");

        Check(
            unrelatedEvidence.Status ==
                HttpStatusCode.Conflict,
            "Unrelated event closed a follow-up task.");

        var speechClosure = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/tasks/TASK-SPCH-FIRST/close",
            body,
            "M4-FORBIDDEN-FIRST-VISIT-CLOSURE",
            "1");

        Check(
            speechClosure.Status ==
                HttpStatusCode.Conflict,
            "Generic attestation closed first-visit task.");

        var healthClosure = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/tasks/TASK-HEALTH/close",
            body,
            "M4-FORBIDDEN-HEALTH-CLOSURE",
            "1");

        Check(
            healthClosure.Status ==
                HttpStatusCode.Conflict,
            "Generic attestation closed signed-health task.");

        Check(await Count(
                admin, "SELECT count(*) FROM task_close_receipt")
              == receiptsBefore,
            "Rejected task request created a receipt.");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => ApiPostAsync(
                    coordinator,
                    path,
                    body,
                    key,
                    "1")));

        Check(
            responses.All(r =>
                r.Status == HttpStatusCode.OK),
            "Concurrent task closure failed: " +
            string.Join(
                " | ",
                responses.Select(r =>
                    $"{(int)r.Status}:{r.Body}")));

        Check(
            responses.Select(r => r.Body)
                .Distinct(StringComparer.Ordinal)
                .Count() == 1,
            "Task closure replay changed its response.");

        using var result =
            JsonDocument.Parse(responses[0].Body);

        var closedAt = result.RootElement
            .GetProperty("closedAt")
            .GetDateTimeOffset();

        Check(
            result.RootElement.GetProperty("status")
                .GetString() == "closed" &&
            result.RootElement.GetProperty("version")
                .GetInt32() == 2,
            "Task closure response incorrect.");

        var conflicting = await ApiPostAsync(
            coordinator,
            path,
            new TaskCloseBody("E01"),
            key,
            "1");

        Check(
            conflicting.Status ==
                HttpStatusCode.Conflict,
            "Conflicting task closure replay accepted.");

        var duplicateKey = await ApiPostAsync(
            coordinator,
            path,
            body,
            "M4-SECOND-CLOSURE-KEY",
            "1");

        Check(
            duplicateKey.Status ==
                HttpStatusCode.Conflict,
            "Already closed task closed again.");

        Check(await Count(
                admin, "SELECT count(*) FROM task_close_receipt")
              == receiptsBefore + 1,
            "Expected one immutable task closure receipt.");

        Check(await Count(
                admin,
                "SELECT count(*) FROM audit_event " +
                "WHERE action = 'close_followup_task'")
              == auditBefore + 1,
            "Task closure generated duplicate effects.");

        Check(await Scalar(
            admin,
            """
            SELECT count(*) = 1
            FROM task
            WHERE id = @task
              AND status = 'closed'
              AND closing_evidence_event_id = @evidence
            """,
            ("task", taskId),
            ("evidence", evidenceId)) is true,
            "Actual persisted task is not closed.");

        var historical = await ReadTaskThroughApiAsync(
            coordinator, taskId, originalKnownAt);

        Check(
            historical.GetRawText() == initial.GetRawText(),
            "Task closure changed historical projection.");

        var current = await ReadTaskThroughApiAsync(
            coordinator, taskId, closedAt);

        Check(
            current.GetProperty("status").GetString() ==
                "closed" &&
            current.GetProperty("version").GetInt32() == 2 &&
            current.GetProperty("closingEvidenceEventId")
                .GetString() == evidenceId,
            "Current task projection is incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 2
            FROM task
            WHERE id IN (
                'TASK-SPCH-FIRST',
                'TASK-HEALTH')
              AND status = 'open'
              AND closing_evidence_event_id IS NULL
            """),
            "Task-specific evidence safeguards were bypassed.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Task lifecycle damaged audit history.");

        Console.WriteLine(
            "M4_HTTP_TASK_LIFECYCLE_PASS");
    }
}