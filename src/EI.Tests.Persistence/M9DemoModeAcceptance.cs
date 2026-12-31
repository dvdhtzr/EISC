using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using EI.Api;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    // Demo Mode must read the persisted seed, explain an unprepared
    // database, save through ordinary recovery, sign out for real, and
    // accept requests only from its own page.
    private static async Task VerifyM9DemoModeAsync(
        NpgsqlConnection admin, string password)
    {
        await ResetSyntheticAccountStateAsync(admin);

        var directory = Path.Combine(
            Path.GetTempPath(),
            "eisc-demo-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            var key = Path.Combine(directory, "browser.key");
            await File.WriteAllBytesAsync(
                key, RandomNumberGenerator.GetBytes(32));

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(key,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var port = FreeLoopbackPort();
            var origin = $"http://127.0.0.1:{port}";

            string[] Arguments(string agency) =>
            [
                "--DemoMode=true",
                "--Features:AiEnabled=false",
                "--Agency:Id=" + agency,
                "--ConnectionStrings:RuntimeDb=" +
                    Connection("eisc_m2_probe", password),
                "--Api:BindAddress=127.0.0.1",
                "--Api:Port=" + port,
                "--BrowserAuth:Enabled=true",
                "--BrowserAuth:Origin=" + origin,
                "--BrowserAuth:KeyPath=" + key,
                "--BrowserAuth:DataMode=synthetic",
                "--Blobs:RootPath=" + Path.Combine(directory, "blobs")
            ];

            await Reject<InvalidOperationException>(async () =>
            {
                await using var wrong =
                    ApiHost.Build(Arguments("EISC-LOCAL"));
            });

            await using var app = ApiHost.Build(Arguments(Agency));
            await app.StartAsync();

            using var client = new HttpClient(
                new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(origin)
            };

            // Sends exactly what the demo page sends unless overridden.
            async Task<(HttpStatusCode Status, JsonElement Body)> Send(
                HttpMethod method, string path,
                object? body = null, string? csrf = null,
                (string Key, string Version)? write = null,
                string? host = null, string? requestOrigin = null)
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Add("X-EISC-Request", "browser");

                if (host is not null)
                    request.Headers.Host = host;

                if (method == HttpMethod.Post)
                {
                    request.Headers.Add("Origin", requestOrigin ?? origin);
                    request.Content = JsonContent.Create(body ?? new { });
                }

                if (csrf is not null)
                    request.Headers.Add("X-EISC-CSRF", csrf);

                if (write is { } identity)
                {
                    request.Headers.Add("Idempotency-Key", identity.Key);
                    request.Headers.TryAddWithoutValidation(
                        "If-Match", $"\"{identity.Version}\"");
                }

                using var response = await client.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();

                return (response.StatusCode, text.Length == 0
                    ? default
                    : JsonSerializer.Deserialize<JsonElement>(text));
            }

            const string queuePath = "/api/workspace/queue";
            const string recoveryPath = "/api/workspace/recovery";
            const string sessionPath = "/api/auth/session";

            foreach (var path in new[] { queuePath, recoveryPath })
            {
                var inactive = await Send(HttpMethod.Get, path);

                Check(inactive.Status == HttpStatusCode.Conflict &&
                    inactive.Body.GetProperty("code").GetString()
                        == "demo_account_inactive",
                    "Inactive demo account was not explained.");
            }

            string? sliceCsrf = null;

            async Task<(HttpStatusCode Status, JsonElement Body)> SliceSend(
                HttpMethod method, string path, object? body,
                (string Key, string Version)? write)
            {
                sliceCsrf ??= (await Send(HttpMethod.Get, sessionPath))
                    .Body.GetProperty("csrfToken").GetString();

                return await Send(method, path, body,
                    method == HttpMethod.Post ? sliceCsrf : null, write);
            }

            await VerifyM12MissingHealthEvidenceAsync(admin,
                (method, path, body, write) => SliceSend(method, path, body, write));

            // The second pass records the eligibility review of the line
            // calculated in the first, and proves both steps can repeat.
            var preparation = string.Join('\n',
                (await File.ReadAllLinesAsync(Path.Combine(
                    AppContext.BaseDirectory,
                    "seed", "prepare-demo-workspace.sql")))
                .Where(line => !line.StartsWith('\\')));

            for (var run = 0; run < 2; run++)
            {
                await Execute(admin, preparation);
                await DemoBillingPreparation.RunAsync(
                    Connection("eisc_m2_probe", password));
            }

            // A demo prepared by an earlier version gets the export assignments
            // too, and one that was ended stays ended.
            await Execute(admin, """
                DELETE FROM assignment WHERE scope='audit_export' AND case_id='DEMO-001';
                UPDATE assignment SET "end"=clock_timestamp() WHERE scope='audit_export' AND case_id='DEMO-002';
                """);
            await Execute(admin, preparation);
            Check(await True(admin, """
                SELECT count(*)=2 AND bool_and(("end" IS NULL)=(case_id='DEMO-001'))
                FROM assignment WHERE scope='audit_export'
                """), "The demo update did not add the missing export assignment.");
            await Execute(admin, "UPDATE assignment SET \"end\"=NULL WHERE scope='audit_export'");

            var queue = await Send(HttpMethod.Get, queuePath);

            Check(queue.Status == HttpStatusCode.OK,
                "Seeded demo queue was not returned.");

            var cases = queue.Body.GetProperty("cases");

            Check(cases.GetArrayLength() == 1 &&
                cases[0].GetProperty("caseId").GetString() == CaseId,
                "Demo queue did not return DEMO-001.");

            var tasks = queue.Body.GetProperty("tasks")
                .EnumerateArray()
                .Select(t => t.GetProperty("taskId").GetString())
                .ToHashSet();

            Check(tasks.IsSupersetOf(
                ["TASK-HEALTH", "TASK-SI-FIRST", "TASK-SPCH-FIRST"]),
                "Demo queue tasks differ from the persisted seed.");

            Check(await Count(admin, """
                SELECT count(*) FROM audit_event
                WHERE action = 'work_queue_read' AND actor_id = 'OSC-001'
                """) >= 1,
                "Demo queue read was not audited.");

            // A page on another site, including one using DNS rebinding,
            // reaches the loopback listener with its own Host or Origin.
            var rebound = await Send(HttpMethod.Get, sessionPath,
                host: $"attacker.example:{port}");

            Check(rebound.Status == HttpStatusCode.Forbidden,
                "Demo Mode accepted a foreign Host.");

            var session = await Send(HttpMethod.Get, sessionPath);
            var csrf = session.Body.GetProperty("csrfToken").GetString()!;

            var foreign = await Send(HttpMethod.Post, "/api/auth/logout",
                csrf: csrf, requestOrigin: "https://attacker.example");

            Check(foreign.Status == HttpStatusCode.Forbidden,
                "Demo Mode accepted a foreign Origin.");

            var write = (Key: Guid.NewGuid().ToString("N"), Version: "new");

            var contact = new
            {
                path = $"/api/workspace/cases/{CaseId}/contacts",
                payload = new
                {
                    kind = "written_update",
                    channel = "written_update",
                    start = (string?)null,
                    end = (string?)null,
                    businessEffectiveAt =
                        DateTimeOffset.UtcNow.AddMinutes(-5),
                    facts = new[]
                    {
                        new
                        {
                            id = "F1",
                            text = "Synthetic demo contact.",
                            attributedTo = "osc"
                        }
                    },
                    followup = (object?)null
                }
            };

            var events = await Count(admin,
                "SELECT count(*) FROM event WHERE case_id = 'DEMO-001'");

            var forged = await Send(HttpMethod.Post,
                recoveryPath + "/prepare", contact, "demo-csrf", write);

            Check(forged.Status == HttpStatusCode.Forbidden,
                "Demo Mode accepted a change without its page token.");

            foreach (var (step, body) in new[]
                { ("/prepare", (object?)contact), ("/execute", null) })
            {
                var saved = await Send(HttpMethod.Post,
                    recoveryPath + step, body, csrf, write);

                Check(saved.Status == HttpStatusCode.OK,
                    $"Demo contact {step} failed: {saved.Status}.");
            }

            Check(await Count(admin,
                "SELECT count(*) FROM event WHERE case_id = 'DEMO-001'")
                == events + 1,
                "Demo contact was not persisted exactly once.");

            var acknowledged = await Send(HttpMethod.Post,
                recoveryPath + "/acknowledge", null, csrf, write);

            Check(acknowledged.Status == HttpStatusCode.NoContent,
                "Saved demo contact could not be acknowledged.");

            async Task Save(string path, string version, object payload)
            {
                var identity =
                    (Key: Guid.NewGuid().ToString("N"), Version: version);

                foreach (var (step, body, expected) in new[]
                {
                    ("/prepare", (object?)new { path, payload },
                        HttpStatusCode.OK),
                    ("/execute", null, HttpStatusCode.OK),
                    ("/acknowledge", null, HttpStatusCode.NoContent)
                })
                {
                    var saved = await Send(HttpMethod.Post,
                        recoveryPath + step, body, csrf, identity);

                    Check(saved.Status == expected,
                        $"Demo {path} {step} failed: {saved.Status}.");
                }
            }

            await VerifyM12CoordinatorSliceAsync(admin,
                (method, path, body, write) => SliceSend(method, path, body, write));

            var billing = await Send(
                HttpMethod.Get, "/api/workspace/billing/lines");

            Check(billing.Status == HttpStatusCode.OK &&
                billing.Body.GetProperty("lines").GetArrayLength() == 3,
                "Demo billing queue did not return its lines.");

            var linePath = "/api/workspace/billing/lines/" +
                DemoBillingPreparation.LineId;

            var line = await Send(HttpMethod.Get, linePath);

            Check(line.Status == HttpStatusCode.OK &&
                line.Body.GetProperty("line").GetProperty("amount")
                    .GetDecimal() == 38.18m,
                "Demo billing line differs from the T04 fixture.");

            await Save(linePath + "/validate", "1",
                new { evidenceId = "DEMO-ELIGIBILITY" });

            var validated = await Send(HttpMethod.Get, linePath);

            Check(validated.Body.GetProperty("line").GetProperty("state")
                    .GetString() == "Validated",
                "Demo billing line did not pass eligibility review.");

            await VerifyM14BillingAsync(admin, password,
                (method, path, body, write) => SliceSend(method, path, body, write));

            await VerifyM19BillingRateAsync(admin, password,
                (method, path, body, write) => SliceSend(method, path, body, write));

            await VerifyM18BrowserExportAsync(admin,
                (method, path, body, write) => SliceSend(method, path, body, write));

            var supervision = await Send(
                HttpMethod.Get, "/api/workspace/supervision/queue");

            Check(supervision.Status == HttpStatusCode.OK &&
                supervision.Body.GetProperty("cases").EnumerateArray()
                    .Select(c => c.GetProperty("caseId").GetString())
                    .ToHashSet().SetEquals([CaseId, SupervisedCase]),
                "Demo supervision queue did not return its two cases.");

            await VerifyM13SupervisionAsync(admin, password,
                (method, path, body, write) => SliceSend(method, path, body, write));

            await VerifyCaseClosingBrowserAsync(admin, Save,
                async (method, path, body, version) =>
                    await Send(method, path, body,
                        method == HttpMethod.Post ? csrf : null,
                        version is null ? null
                            : (Guid.NewGuid().ToString("N"), version)));

            var signedOut = await Send(
                HttpMethod.Post, "/api/auth/logout", csrf: csrf);

            Check(signedOut.Status == HttpStatusCode.NoContent,
                "Demo sign-out failed.");

            foreach (var path in new[]
                { sessionPath, queuePath, recoveryPath })
                Check((await Send(HttpMethod.Get, path)).Status
                    == HttpStatusCode.Unauthorized,
                    "Demo Mode remained readable after sign-out.");

            await VerifyRoutesClosedAsync(app, client, origin);

            var installation = await Send(
                HttpMethod.Get, "/api/installation");

            Check(installation.Body.GetProperty("demoMode").GetBoolean(),
                "The sign-in page cannot tell that this is Demo Mode.");

            await Send(HttpMethod.Post, "/api/auth/password",
                new { username = "demo", password = "demo" });

            session = await Send(HttpMethod.Get, sessionPath);

            Check(session.Status == HttpStatusCode.OK &&
                session.Body.GetProperty("csrfToken").GetString() != csrf,
                "Demo sign-in did not start a new session.");

            await app.StopAsync();
        }
        finally
        {
            // A failed preparation script leaves its transaction open.
            await Execute(admin, "ROLLBACK");
            await ResetSyntheticAccountStateAsync(admin);
            await Execute(admin, """
                SELECT set_config('eisc.agency_id', 'AGY-A', false);
                UPDATE user_account SET roles = ARRAY['coordinator']
                WHERE agency_id = 'AGY-A' AND id = 'OSC-001';
                """);
            Directory.Delete(directory, true);
        }

        Console.WriteLine("M9_DEMO_MODE_PASS");
    }
}
