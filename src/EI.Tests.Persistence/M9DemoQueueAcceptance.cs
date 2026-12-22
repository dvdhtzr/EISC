using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using EI.Api;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // The Demo Mode queue must come from the persisted seed, and an
    // unprepared database must be explained rather than hidden.
    private static async Task VerifyM9DemoQueueAsync(
        NpgsqlConnection admin, string password)
    {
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

            string[] Arguments(string agency) =>
            [
                "--DemoMode=true",
                "--Features:AiEnabled=false",
                "--Agency:Id=" + agency,
                "--ConnectionStrings:RuntimeDb=" +
                    Connection("eisc_m2_probe", password),
                "--Api:BindAddress=127.0.0.1",
                "--Api:Port=0",
                "--BrowserAuth:Enabled=true",
                "--BrowserAuth:Origin=http://127.0.0.1",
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
                BaseAddress = new Uri(app.Urls.Single())
            };

            async Task<(HttpStatusCode Status, JsonDocument Body)> Read()
            {
                using var response =
                    await client.GetAsync("/api/workspace/queue");

                return (response.StatusCode, JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync()));
            }

            var (inactiveStatus, inactive) = await Read();
            using (inactive)
                Check(inactiveStatus == HttpStatusCode.Conflict &&
                    inactive.RootElement.GetProperty("code").GetString()
                        == "demo_account_inactive",
                    "Inactive demo account was not explained.");

            await Execute(admin, """
                UPDATE user_account
                SET disabled_at = NULL,
                    argon2_hash = 'DISPOSABLE-TEST-ONLY',
                    totp_secret = 'DISPOSABLE-TEST-ONLY'
                WHERE agency_id = 'AGY-A' AND id = 'OSC-001';
                """);

            var (status, queue) = await Read();
            using (queue)
            {
                Check(status == HttpStatusCode.OK,
                    "Seeded demo queue was not returned.");

                var cases = queue.RootElement.GetProperty("cases");

                Check(cases.GetArrayLength() == 1 &&
                    cases[0].GetProperty("caseId").GetString() == CaseId,
                    "Demo queue did not return DEMO-001.");

                var tasks = queue.RootElement.GetProperty("tasks")
                    .EnumerateArray()
                    .Select(t => t.GetProperty("taskId").GetString())
                    .Order(StringComparer.Ordinal);

                Check(tasks.SequenceEqual(
                    ["TASK-HEALTH", "TASK-SI-FIRST", "TASK-SPCH-FIRST"]),
                    "Demo queue tasks differ from the persisted seed.");
            }

            Check(await Count(admin, """
                SELECT count(*) FROM audit_event
                WHERE action = 'work_queue_read' AND actor_id = 'OSC-001'
                """) >= 1,
                "Demo queue read was not audited.");

            await app.StopAsync();
        }
        finally
        {
            await ResetSyntheticAccountStateAsync(admin);
            Directory.Delete(directory, true);
        }

        Console.WriteLine("M9_DEMO_QUEUE_PASS");
    }
}
