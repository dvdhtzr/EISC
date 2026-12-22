using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Net.Sockets;
using Npgsql;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM10BrowserAcceptanceAsync(NpgsqlConnection admin, string password)
    {
        var bootstrapActor = "M10-BOOTSTRAP-" + Guid.NewGuid().ToString("N");
        var coordinator = "M10-COORDINATOR-" + Guid.NewGuid().ToString("N");
        var evaluator = "M10-EVALUATOR-" + Guid.NewGuid().ToString("N");
        var bootstrapUser = "m10-bootstrap-" + Guid.NewGuid().ToString("N");
        var coordinatorUser = "m10-coordinator-" + Guid.NewGuid().ToString("N");
        var evaluatorUser = "m10-evaluator-" + Guid.NewGuid().ToString("N");
        var bootstrapPassword = LocalCredentialCrypto.NewToken();
        var coordinatorPassword = LocalCredentialCrypto.NewToken();
        var coordinatorReenrolledPassword = LocalCredentialCrypto.NewToken();
        var evaluatorPassword = LocalCredentialCrypto.NewToken();
        var bootstrapSecret = LocalCredentialCrypto.NewTotpSecret();
        var coordinatorSecret = LocalCredentialCrypto.NewTotpSecret();
        var coordinatorReenrolledSecret = LocalCredentialCrypto.NewTotpSecret();
        var evaluatorSecret = LocalCredentialCrypto.NewTotpSecret();
        var key = RandomNumberGenerator.GetBytes(32);
        var directory = Path.Combine(Path.GetTempPath(), "eisc-m10-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            // The first administrator is intentionally created only through the offline path.
            await LocalAccountProvisioner.ProvisionAsync(Connection("postgres", password), Agency, bootstrapActor, bootstrapUser, "admin", bootstrapPassword, bootstrapSecret, key);
            var server = CreateApiCertificate("CN=127.0.0.1", true);
            using var bootstrapCertificate = CreateApiCertificate("CN=EISC M10 bootstrap", false);
            var pfxPassword = LocalCredentialCrypto.NewToken();
            var pfx = Path.Combine(directory, "server.pfx");
            var bindings = Path.Combine(directory, "bindings.json");
            await File.WriteAllBytesAsync(pfx, server.Export(X509ContentType.Pfx, pfxPassword));
            await File.WriteAllTextAsync(bindings, JsonSerializer.Serialize(new[] { new ClientCertificateBinding(Pin(bootstrapCertificate), bootstrapActor) }, ApiJson));
            await File.WriteAllBytesAsync(Path.Combine(directory, "totp.key"), key);
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var origin = "https://127.0.0.1:" + port;
            await using var app = ApiHost.Build(["--environment=Production", "--Features:AiEnabled=false", "--Agency:Id=" + Agency,
                "--ConnectionStrings:RuntimeDb=" + Connection("eisc_m2_probe", password), "--Api:ServerCertificatePath=" + pfx,
                "--Api:ServerCertificatePassword=" + pfxPassword, "--Api:ClientBindingsPath=" + bindings,
                "--Api:BindAddress=127.0.0.1", "--Api:Port=" + port, "--BrowserAuth:Enabled=true",
                "--BrowserAuth:Origin=" + origin, "--BrowserAuth:KeyPath=" + Path.Combine(directory, "totp.key"),
                "--BrowserAuth:DataMode=synthetic"]);
            await app.StartAsync();
            var address = new Uri(app.Urls.Single());
            using var client = new HttpClient(new HttpClientHandler
            {
                UseCookies = false,
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            }) { BaseAddress = address };

            async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? cookie = null, string? csrf = null)
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.TryAddWithoutValidation("X-EISC-Request", "browser");
                request.Headers.TryAddWithoutValidation("Origin", origin);
                if (csrf is not null) request.Headers.TryAddWithoutValidation("X-EISC-CSRF", csrf);
                if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (body is not null) request.Content = JsonContent.Create(body);
                return await client.SendAsync(request);
            }
            async Task<(string Cookie, string Csrf)> Login(string username, string loginPassword, byte[] secret)
            {
                using var start = await Send(HttpMethod.Post, "/api/auth/password", new { username, password = loginPassword });
                Check(start.StatusCode == HttpStatusCode.OK, "M10 password authentication failed.");
                using var challenge = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
                using var finish = await Send(HttpMethod.Post, "/api/auth/mfa", new { challengeToken = challenge.RootElement.GetProperty("challengeToken").GetString(), code = M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) });
                var finishBody = await finish.Content.ReadAsStringAsync();
                Check(finish.StatusCode == HttpStatusCode.OK, "M10 MFA authentication failed. Status=" + (int)finish.StatusCode + " Body=" + finishBody);
                var cookies = finish.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]).ToArray();
                return (string.Join("; ", cookies), cookies.Single(x => x.StartsWith("__Host-eisc-csrf=", StringComparison.Ordinal))["__Host-eisc-csrf=".Length..]);
            }

            var boot = await Login(bootstrapUser, bootstrapPassword, bootstrapSecret);
            await using (var probe = new NpgsqlCommand("SELECT count(*) FROM user_account WHERE agency_id=@agency AND id=@actor AND 'admin'=ANY(roles) AND disabled_at IS NULL", admin))
            {
                probe.Parameters.AddWithValue("agency", Agency);
                probe.Parameters.AddWithValue("actor", bootstrapActor);
                Console.WriteLine("M10_BOOTSTRAP_DB_ACCOUNT=" + Convert.ToInt32(await probe.ExecuteScalarAsync()));
            }
            using (var identityResponse = await Send(HttpMethod.Get, "/api/auth/session", cookie: boot.Cookie))
            {
                Check(identityResponse.StatusCode == HttpStatusCode.OK, "Bootstrap session was not established.");
                using var identity = JsonDocument.Parse(await identityResponse.Content.ReadAsStringAsync());
                var root = identity.RootElement;
                Check(root.GetProperty("actorId").GetString() == bootstrapActor, "Bootstrap session actor mismatch.");
                Check(root.GetProperty("roles").EnumerateArray().Any(x => x.GetString() == "admin"), "Bootstrap session is not an administrator.");
                Console.WriteLine("M10_BOOTSTRAP_IDENTITY_OK");
            }
            using (var response = await Send(HttpMethod.Post, "/api/admin/accounts", new { actorId = coordinator, username = coordinatorUser, role = "coordinator", password = coordinatorPassword, totpSecretBase64 = Convert.ToBase64String(coordinatorSecret) }, boot.Cookie, boot.Csrf)) Check(response.StatusCode == HttpStatusCode.OK, "M10 account creation failed.");
            using (var response = await Send(HttpMethod.Post, "/api/admin/accounts/" + coordinator + "/reenroll", new { actorId = coordinator, username = coordinatorUser, role = "coordinator", password = coordinatorReenrolledPassword, totpSecretBase64 = Convert.ToBase64String(coordinatorReenrolledSecret) }, boot.Cookie, boot.Csrf)) Check(response.StatusCode == HttpStatusCode.OK, "M10 credential re-enrollment failed.");
            await Execute(admin, $"""
                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,role,scope,
                    "start",approver_id,created_by,created_at)
                VALUES(
                    '{Agency}','M10-{coordinator}','{CaseId}','{coordinator}',
                    'coordinator','events',clock_timestamp(),'{bootstrapActor}',
                    '{bootstrapActor}',clock_timestamp())
                """);
            var coord = await Login(coordinatorUser, coordinatorReenrolledPassword, coordinatorReenrolledSecret);
            using (var queue = await Send(HttpMethod.Get, "/api/workspace/queue", cookie: coord.Cookie))
            {
                Check(queue.StatusCode == HttpStatusCode.OK, "Coordinator queue was not available.");
                using var json = JsonDocument.Parse(await queue.Content.ReadAsStringAsync());
                Check(json.RootElement.GetProperty("cases").EnumerateArray().Any(x => x.GetProperty("caseId").GetString() == CaseId), "DEMO-001 was not persisted in the coordinator queue.");
            }
            using (var response = await Send(HttpMethod.Post, "/api/admin/accounts", new { actorId = evaluator, username = evaluatorUser, role = "evaluator", password = evaluatorPassword, totpSecretBase64 = Convert.ToBase64String(evaluatorSecret) }, boot.Cookie, boot.Csrf)) Check(response.StatusCode == HttpStatusCode.OK, "M10 evaluator provisioning failed.");
            var eval = await Login(evaluatorUser, evaluatorPassword, evaluatorSecret);
            using (var forbidden = await Send(HttpMethod.Get, "/api/workspace/queue", cookie: eval.Cookie)) Check(forbidden.StatusCode == HttpStatusCode.Forbidden, "Non-coordinator queue access was admitted.");
            using (var response = await Send(HttpMethod.Post, "/api/admin/accounts/" + coordinator + "/lifecycle", new { disabled = true }, boot.Cookie, boot.Csrf)) Check(response.StatusCode == HttpStatusCode.OK, "M10 account disable failed.");
            using (var denied = await Send(HttpMethod.Post, "/api/auth/password", new { username = coordinatorUser, password = coordinatorReenrolledPassword })) Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Disabled coordinator authenticated.");
            using (var audit = await Send(HttpMethod.Get, "/api/admin/audit", cookie: boot.Cookie))
            {
                Check(audit.StatusCode == HttpStatusCode.OK, "Administrative audit query failed.");
                await using var auditProbe = new NpgsqlCommand("SELECT action FROM audit_event WHERE agency_id=@agency AND action IN ('browser_account_provisioned','browser_credentials_reenrolled','account_enabled_disabled')", admin);
                auditProbe.Parameters.AddWithValue("agency", Agency);
                await using var auditRows = await auditProbe.ExecuteReaderAsync();
                var actions = new HashSet<string>(StringComparer.Ordinal);
                while (await auditRows.ReadAsync()) actions.Add(auditRows.GetString(0));
                foreach (var action in new[] { "browser_account_provisioned", "browser_credentials_reenrolled", "account_enabled_disabled" }) Check(actions.Contains(action), "Missing persisted M10 audit action: " + action);
            }
            Console.WriteLine("M10_ADMIN_BROWSER_ACCEPTANCE_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bootstrapSecret); CryptographicOperations.ZeroMemory(coordinatorSecret); CryptographicOperations.ZeroMemory(coordinatorReenrolledSecret); CryptographicOperations.ZeroMemory(evaluatorSecret);
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, true);
        }
    }
}
