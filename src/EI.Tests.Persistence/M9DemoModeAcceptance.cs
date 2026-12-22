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
                "--BrowserAuth:DataMode=synthetic"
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

            await Execute(admin, """
                UPDATE user_account
                SET disabled_at = NULL,
                    argon2_hash = 'DISPOSABLE-TEST-ONLY',
                    totp_secret = 'DISPOSABLE-TEST-ONLY'
                WHERE agency_id = 'AGY-A' AND id = 'OSC-001';
                """);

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
                csrf: csrf, requestOrigin: "http://attacker.example");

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

            var signedOut = await Send(
                HttpMethod.Post, "/api/auth/logout", csrf: csrf);

            Check(signedOut.Status == HttpStatusCode.NoContent,
                "Demo sign-out failed.");

            foreach (var path in new[]
                { sessionPath, queuePath, recoveryPath })
                Check((await Send(HttpMethod.Get, path)).Status
                    == HttpStatusCode.Unauthorized,
                    "Demo Mode remained readable after sign-out.");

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
            await ResetSyntheticAccountStateAsync(admin);
            Directory.Delete(directory, true);
        }

        Console.WriteLine("M9_DEMO_MODE_PASS");
    }
}
