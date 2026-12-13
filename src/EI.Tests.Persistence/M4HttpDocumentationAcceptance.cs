using System.Net;
using System.Text.Json;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM4HttpDocumentationAsync(
        NpgsqlConnection admin,
        string password)
    {
        await WithM4ApiAsync(
            password,
            async (coordinator, biller, anonymous) =>
            {
                using var fixture = JsonDocument.Parse(
                    await File.ReadAllTextAsync(
                        Path.Combine(
                            AppContext.BaseDirectory,
                            "seed",
                            "EI_Synthetic_Cases.json")));

                var e01 = fixture.RootElement
                    .GetProperty("cases")
                    .EnumerateArray()
                    .Single(c =>
                        c.GetProperty("id").GetString() ==
                        "DEMO-001")
                    .GetProperty("events")
                    .EnumerateArray()
                    .Single(e =>
                        e.GetProperty("id").GetString() ==
                        "E01");

                var facts = e01.GetProperty("facts")
                    .EnumerateArray()
                    .Select(f => new ConfirmedFact(
                        f.GetProperty("id").GetString()!,
                        f.GetProperty("text").GetString()!,
                        f.GetProperty("by").GetString()!))
                    .ToArray();

                var start = e01.GetProperty("start")
                    .GetDateTimeOffset();

                var due = new DateTimeOffset(
                    2026, 10, 27, 21, 0, 0,
                    TimeSpan.Zero);

                // The explicit follow-up deadline is the
                // fixture's coordinator commitment. The
                // accepted historical E01 remains intact.
                var body = new EI.Api.AppendEventBody(
                    e01.GetProperty("kind").GetString()!,
                    e01.GetProperty("participant").GetString(),
                    e01.GetProperty("channel").GetString()!,
                    start,
                    e01.GetProperty("end").GetDateTimeOffset(),
                    facts,
                    "BLOB-CONTACT",
                    start,
                    null,
                    new FollowupCommitment("F4", due));

                const string path =
                    "/cases/DEMO-001/events";

                const string key =
                    "M4-E01-HTTP-REQUEST";

                var eventBefore = await Count(
                    admin, "SELECT count(*) FROM event");

                var taskBefore = await Count(
                    admin, "SELECT count(*) FROM task");

                anonymous.DefaultRequestHeaders
                    .TryAddWithoutValidation(
                        "X-Actor-Id", "OSC-001");

                anonymous.DefaultRequestHeaders
                    .TryAddWithoutValidation(
                        "X-Agency-Id", Agency);

                anonymous.DefaultRequestHeaders
                    .TryAddWithoutValidation(
                        "X-Role", "coordinator");

                var spoofed = await ApiPostAsync(
                    anonymous, path, body, key, "new");

                Check(
                    spoofed.Status ==
                        HttpStatusCode.Unauthorized,
                    "Caller-controlled identity headers accepted.");

                var wrongRole = await ApiPostAsync(
                    biller, path, body, key, "new");

                Check(
                    wrongRole.Status ==
                        HttpStatusCode.Forbidden,
                    "Biller gained coordinator event access.");

                var wrongCase = await ApiPostAsync(
                    coordinator,
                    "/cases/M3-CASE/events",
                    body,
                    "M4-WRONG-CASE",
                    "new");

                Check(
                    wrongCase.Status ==
                        HttpStatusCode.Forbidden,
                    "Coordinator gained cross-case access.");

                var missingKey = await ApiPostAsync(
                    coordinator,
                    path, body, null, "new");

                Check(
                    missingKey.Status ==
                        HttpStatusCode.BadRequest,
                    "Missing event idempotency key accepted.");

                var missingVersion = await ApiPostAsync(
                    coordinator, path, body, key, null);

                Check(
                    (int)missingVersion.Status == 428,
                    "Missing event expected version accepted.");

                var invalidVersion = await ApiPostAsync(
                    coordinator,
                    path,
                    body,
                    "M4-INVALID-VERSION",
                    "not-current");

                Check(
                    invalidVersion.Status ==
                        HttpStatusCode.Conflict,
                    "Incorrect event expected version accepted.");

                Check(
                    await Count(
                        admin, "SELECT count(*) FROM event")
                        == eventBefore &&
                    await Count(
                        admin, "SELECT count(*) FROM task")
                        == taskBefore,
                    "Rejected event request left partial effects.");

                var responses = await Task.WhenAll(
                    Enumerable.Range(0, 4)
                        .Select(_ => ApiPostAsync(
                            coordinator,
                            path,
                            body,
                            key,
                            "new")));

                Check(
                    responses.All(r =>
                        r.Status == HttpStatusCode.OK),
                    "Event API failed: " +
                    string.Join(
                        " | ",
                        responses.Select(r =>
                            $"{(int)r.Status}:{r.Body}")));

                Check(
                    responses.Select(r => r.Body)
                        .Distinct(StringComparer.Ordinal)
                        .Count() == 1,
                    "Event HTTP replay body changed.");

                using var result = JsonDocument.Parse(
                    responses[0].Body);

                var eventId = result.RootElement
                    .GetProperty("event")
                    .GetProperty("id")
                    .GetString()!;

                var taskId = result.RootElement
                    .GetProperty("derivedTaskId")
                    .GetString()!;

                Check(eventId != "E01",
                    "HTTP test reused the historical seed event.");

                Check(await Scalar(
                    admin,
                    """
                    SELECT count(*) = 1
                    FROM task
                    WHERE id = @task
                      AND case_id = 'DEMO-001'
                      AND owner_id = 'OSC-001'
                      AND kind = 'coordinator_followup'
                      AND status = 'open'
                      AND due_at = @due
                      AND deadline_basis = @basis
                    """,
                    ("task", taskId),
                    ("due", due),
                    ("basis",
                        "event_commitment:" + eventId + ":F4"))
                    is true,
                    "E01 HTTP follow-up task is incorrect.");

                var conflict = await ApiPostAsync(
                    coordinator,
                    path,
                    body with
                    {
                        Followup = new FollowupCommitment(
                            "F4", due.AddDays(1))
                    },
                    key,
                    "new");

                Check(
                    conflict.Status ==
                        HttpStatusCode.Conflict,
                    "Conflicting E01 replay was accepted.");

                Check(
                    await Count(
                        admin, "SELECT count(*) FROM event")
                        == eventBefore + 1 &&
                    await Count(
                        admin, "SELECT count(*) FROM task")
                        == taskBefore + 1,
                    "E01 replay duplicated persisted effects.");

                using var historical =
                    await coordinator.GetAsync(
                        "/cases/DEMO-001?asOf=" +
                        Uri.EscapeDataString(
                            "2026-10-26T13:15:00Z"));

                Check(
                    historical.StatusCode ==
                        HttpStatusCode.OK,
                    "Authorized historical HTTP read failed.");

                using var history = JsonDocument.Parse(
                    await historical.Content
                        .ReadAsStringAsync());

                var historicalIds = history.RootElement
                    .GetProperty("events")
                    .EnumerateArray()
                    .Select(e =>
                        e.GetProperty("id").GetString())
                    .ToArray();

                Check(
                    historicalIds.Contains("E01") &&
                    !historicalIds.Contains(eventId),
                    "HTTP historical read lost bitemporal isolation.");

                using var forbidden =
                    await coordinator.GetAsync(
                        "/cases/M3-CASE?asOf=" +
                        Uri.EscapeDataString(
                            "2026-10-26T13:15:00Z"));

                Check(
                    forbidden.StatusCode ==
                        HttpStatusCode.Forbidden,
                    "Unauthorized historical read accepted.");

                Check(await Scalar(
                    admin,
                    """
                    SELECT count(*) = 1
                    FROM audit_event
                    WHERE action = 'derive_followup_task'
                      AND target_id = @task
                      AND actor_id = 'OSC-001'
                    """,
                    ("task", taskId)) is true,
                    "E01 HTTP audit evidence missing.");

                Check(await True(
                    admin,
                    "SELECT eisc_verify_audit_chain()"),
                    "HTTP operations damaged audit chain.");

                await VerifyHttpTaskLifecycleAsync(
                    admin,
                    coordinator,
                    biller,
                    anonymous,
                    taskId,
                    result.RootElement.GetProperty("event")
                        .GetProperty("systemKnownAt")
                        .GetDateTimeOffset());

                await VerifyM4DocumentsAsync(
                    admin,
                    coordinator,
                    biller,
                    anonymous);

                await VerifyOperationalStagesAsync(
                    admin,
                    coordinator,
                    biller,
                    anonymous);

                Console.WriteLine(
                    "M4_E01_HTTP_MAF_PASS");

                Console.WriteLine(
                    "M4_HTTP_TLS_AUTHORIZATION_PASS");

                return true;
            },
            (supervisor, administrator,
             coordinator, biller, anonymous) =>
                VerifyAdministrativeBoundariesAsync(
                    admin,
                    supervisor,
                    administrator,
                    coordinator,
                    biller,
                    anonymous));
    }
}