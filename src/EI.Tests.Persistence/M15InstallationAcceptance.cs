using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static readonly string[] OpenRoutes =
        ["/health", "/status", "/api/installation"];

    // Asks every route the application maps, so a new route is covered without
    // being listed here.
    private static async Task<Dictionary<string, HttpStatusCode>> AskEveryRouteAsync(
        WebApplication app, HttpClient client, string origin)
    {
        var answers = new Dictionary<string, HttpStatusCode>();

        foreach (var endpoint in app.Services
            .GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = "/" + endpoint.RoutePattern.RawText!.TrimStart('/');
            var method = endpoint.Metadata
                .GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single();
            var path = Regex.Replace(
                pattern.Replace("{localDay}", "2026-10-27"),
                @"\{[^}]+\}", "00000000000000000000000000000015",
                RegexOptions.None, TimeSpan.FromSeconds(1));

            using var request = new HttpRequestMessage(new HttpMethod(method),
                path + "?asOf=2026-10-27T00:00:00Z&businessDate=2026-10-27&transitionId=M15");
            request.Headers.Add("X-EISC-Request", "browser");
            if (method == "POST")
            {
                request.Headers.Add("Origin", origin);
                request.Content = JsonContent.Create(new { });
            }

            using var response = await client.SendAsync(request);
            answers[$"{method} {pattern}"] = response.StatusCode;
        }

        Check(answers.Count > 60, "The route list is incomplete.");
        return answers;
    }

    private static async Task VerifyRoutesClosedAsync(
        WebApplication app, HttpClient client, string origin)
    {
        foreach (var (route, status) in
            await AskEveryRouteAsync(app, client, origin))
        {
            var path = route[(route.IndexOf(' ') + 1)..];

            Check(OpenRoutes.Contains(path)
                ? status == HttpStatusCode.OK
                : path is "/api/auth/password" or "/api/auth/mfa"
                    || path.StartsWith("/api/auth/setup/", StringComparison.Ordinal)
                    ? status != HttpStatusCode.OK
                    : status is HttpStatusCode.Unauthorized
                        or HttpStatusCode.Forbidden,
                $"{route} answered {status} without sign-in.");
        }
    }

    // A demo, test or live database is accepted only by its own kind of
    // installation, and every route requires sign-in and the right role.
    private static async Task VerifyM15InstallationAsync(
        NpgsqlConnection admin, string password)
    {
        var directory = Path.Combine(Path.GetTempPath(),
            "eisc-m15-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var key = RandomNumberGenerator.GetBytes(32);

        async Task Label(string? profile) => await Execute(admin, $"""
            ALTER TABLE database_profile DISABLE TRIGGER USER;
            DELETE FROM database_profile;
            {(profile is null ? "" : $"INSERT INTO database_profile(profile) VALUES('{profile}');")}
            ALTER TABLE database_profile ENABLE TRIGGER USER;
            """);

        try
        {
            // The label is permanent, and synthetic data can never be live.
            foreach (var change in new[]
            {
                "UPDATE database_profile SET profile='live'",
                "DELETE FROM database_profile",
                "TRUNCATE database_profile"
            })
                await Reject<PostgresException>(() => Execute(admin, change));

            await Label(null);
            await Reject<PostgresException>(() => Execute(admin,
                "INSERT INTO database_profile(profile) VALUES('live')"));
            await Label("live");
            await Reject<PostgresException>(() => Execute(admin, """
                INSERT INTO synthetic_fixture
                SELECT (jsonb_populate_record(f, '{"id":"M15"}')).*
                FROM synthetic_fixture f LIMIT 1
                """));
            Check(await True(admin, """
                SELECT has_table_privilege('eisc_runtime','database_profile','SELECT')
                    AND NOT has_table_privilege('eisc_runtime','database_profile','INSERT,UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('eisc_packet_operator','database_profile','SELECT')
                """), "Unexpected database profile privileges.");
            Console.WriteLine("M15_PROFILE_LABEL_PASS");

            using var server = CreateApiCertificate("CN=127.0.0.1", true);
            using var certificate = CreateApiCertificate("CN=EISC M15 test", false);
            var pfxPassword = LocalCredentialCrypto.NewToken();
            var pfx = Path.Combine(directory, "server.pfx");
            var bindings = Path.Combine(directory, "bindings.json");
            var keyPath = Path.Combine(directory, "totp.key");
            await File.WriteAllBytesAsync(pfx,
                server.Export(X509ContentType.Pfx, pfxPassword));
            await File.WriteAllTextAsync(bindings, JsonSerializer.Serialize(
                new[] { new ClientCertificateBinding(Pin(certificate), "M15-ADMIN") }, ApiJson));
            await File.WriteAllBytesAsync(keyPath, key);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var port = FreeLoopbackPort();
            var origin = $"https://127.0.0.1:{port}";

            WebApplication Host(bool demo, string dataMode, string? connection = null) =>
                ApiHost.Build(
                [
                    "--environment=Production",
                    $"--DemoMode={demo}",
                    "--Features:AiEnabled=false",
                    "--Agency:Id=" + Agency,
                    "--ConnectionStrings:RuntimeDb=" +
                        (connection ?? Connection("eisc_m2_probe", password)),
                    "--Api:ServerCertificatePath=" + pfx,
                    "--Api:ServerCertificatePassword=" + pfxPassword,
                    "--Api:ClientBindingsPath=" + bindings,
                    "--Api:BindAddress=127.0.0.1",
                    "--Api:Port=" + port,
                    "--BrowserAuth:Enabled=true",
                    "--BrowserAuth:Origin=" + (demo ? $"http://127.0.0.1:{port}" : origin),
                    "--BrowserAuth:KeyPath=" + keyPath,
                    "--BrowserAuth:DataMode=" + dataMode,
                    "--Blobs:RootPath=" + Path.Combine(directory, "blobs")
                ]);

            async Task<bool> Starts(bool demo, string dataMode, string? connection = null)
            {
                await using var app = Host(demo, dataMode, connection);
                try
                {
                    await app.StartAsync();
                    await app.StopAsync();
                    return true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }

            foreach (var (profile, demo, dataMode, expected) in new (string?, bool, string, bool)[]
            {
                ("demo", true, "synthetic", true),
                ("test", true, "synthetic", true),
                ("live", true, "synthetic", false),
                (null, true, "synthetic", false),
                ("demo", false, "synthetic", false),
                ("test", false, "live", false),
                (null, false, "live", false),
                (null, false, "synthetic", true),
                ("live", false, "live", true),
                ("live", false, "synthetic", false),
                ("live", false, "unclassified", false)
            })
            {
                await Label(profile);
                Check(await Starts(demo, dataMode) == expected,
                    $"Profile {profile ?? "none"}, demo {demo}, {dataMode}: wrong decision.");
            }

            await Label("test");
            Check(!await Starts(false, "synthetic", new NpgsqlConnectionStringBuilder(
                    Connection("eisc_m2_probe", password)) { Database = "eisc_m15_absent" }
                    .ConnectionString), "A missing database was accepted.");
            Console.WriteLine("M15_PROFILE_STARTUP_PASS");

            await using var app = Host(false, "synthetic");
            await app.StartAsync();

            using (var anonymous = CreateApiClient(new Uri(origin), server, null))
            {
                await VerifyRoutesClosedAsync(app, anonymous, origin);

                using var demoSignIn = new HttpRequestMessage(
                    HttpMethod.Post, "/api/auth/password")
                {
                    Content = JsonContent.Create(
                        new { username = "demo", password = "demo" })
                };
                demoSignIn.Headers.Add("X-EISC-Request", "browser");
                demoSignIn.Headers.Add("Origin", origin);
                using var refused = await anonymous.SendAsync(demoSignIn);
                Check(refused.StatusCode == HttpStatusCode.Unauthorized,
                    "demo/demo was accepted outside Demo Mode.");
            }

            // Lists and the roles that may open them. Every other list must be refused.
            var lists = new Dictionary<string, string>
            {
                ["GET /api/workspace/queue"] = "coordinator",
                ["GET /api/workspace/temporary-coverage"] = "coordinator",
                ["GET /api/workspace/emergency/grants"] = "coordinator",
                ["GET /api/workspace/evaluation/cases"] = "evaluator",
                ["GET /api/workspace/supervision/queue"] = "supervisor",
                ["GET /api/workspace/supervision/assignment-checks"] = "supervisor",
                ["GET /api/workspace/billing/reviews"] = "supervisor",
                ["GET /api/workspace/exports/cases"] = "supervisor",
                ["GET /api/workspace/documents/cases"] = "supervisor",
                ["GET /api/workspace/referrals"] = "coordinator supervisor",
                ["GET /api/workspace/policy-values"] = "supervisor admin",
                ["GET /api/workspace/billing-authority"] = "supervisor admin",
                ["GET /api/workspace/billing/lines"] = "biller",
                ["GET /api/workspace/billing/deposits"] = "biller",
                ["GET /api/workspace/claims"] = "biller",
                ["GET /api/workspace/claims/review"] = "supervisor",
                ["GET /api/workspace/inspections"] = "coordinator supervisor",
                ["GET /api/admin/accounts"] = "admin",
                ["GET /api/admin/history"] = "admin",
                ["GET /api/admin/disposals"] = "admin",
                ["GET /api/workspace/exposures"] = "supervisor",
                ["GET /api/workspace/emergency/admin/grants"] = "admin"
            };
            string[] recoveryRoles =
                ["coordinator", "evaluator", "supervisor", "biller"];

            foreach (var role in new[]
                { "admin", "coordinator", "evaluator", "supervisor", "biller", "privacy_lead" })
            {
                var actor = "M15-" + role.ToUpperInvariant();
                var secret = LocalCredentialCrypto.NewTotpSecret();
                var login = LocalCredentialCrypto.NewToken();
                await LocalAccountProvisioner.ProvisionAsync(
                    Connection("postgres", password), Agency, actor,
                    actor.ToLowerInvariant(), role, login, secret, key);

                using var client = CreateApiClient(new Uri(origin), server, null);

                async Task<JsonElement> Post(string path, object body)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, path)
                        { Content = JsonContent.Create(body) };
                    request.Headers.Add("X-EISC-Request", "browser");
                    request.Headers.Add("Origin", origin);
                    using var response = await client.SendAsync(request);
                    Check(response.IsSuccessStatusCode, $"{role} could not sign in.");
                    return await response.Content.ReadFromJsonAsync<JsonElement>();
                }

                var challenge = await Post("/api/auth/password",
                    new { username = actor.ToLowerInvariant(), password = login });
                await Post("/api/auth/mfa", new
                {
                    challengeToken = challenge.GetProperty("challengeToken").GetString(),
                    code = M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30)
                });

                // Signed in, but without the page token that changes need.
                var answers = await AskEveryRouteAsync(app, client, origin);

                foreach (var (route, status) in answers)
                {
                    var path = route[(route.IndexOf(' ') + 1)..];
                    if (OpenRoutes.Contains(path) ||
                        path.StartsWith("/api/auth/", StringComparison.Ordinal) &&
                        path is not ("/api/auth/session" or "/api/auth/logout"))
                        continue;

                    var allowed = route == "GET /api/auth/session" ||
                        route == "GET /api/workspace/recovery" &&
                            recoveryRoles.Contains(role) ||
                        lists.TryGetValue(route, out var owners) && owners.Split(' ').Contains(role);

                    Check(allowed
                        ? status == HttpStatusCode.OK
                        : status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                            || (status == HttpStatusCode.NotFound &&
                                route.StartsWith("GET ", StringComparison.Ordinal) &&
                                path.Contains('{')),
                        $"{role}: {route} answered {status}.");
                }

                Check(lists.Keys.All(answers.ContainsKey),
                    "A listed route no longer exists.");
            }

            await app.StopAsync();
            Console.WriteLine("M15_ROUTE_AUTHORIZATION_PASS");
        }
        finally
        {
            await Label("test");
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, true);
        }
    }
}
