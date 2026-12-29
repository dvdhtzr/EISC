using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static byte[] DecodeBase32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(text.Select(c =>
            Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        return Enumerable.Range(0, bits.Length / 8)
            .Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    }

    // An administrator creates role-specific users in the browser, they finish
    // their own setup and sign in, and every restriction holds over HTTPS.
    private static async Task VerifyM10AccountAdministrationAsync(
        NpgsqlConnection admin, string password)
    {
        const string accounts = "/api/admin/accounts";
        const string queue = "/api/workspace/queue";
        const string manager = "M10-ADMIN", coordinator = "M10-COORDINATOR",
            evaluator = "M10-EVALUATOR";

        string Name(string id) => id.ToLowerInvariant();

        var key = RandomNumberGenerator.GetBytes(32);
        var managerSecret = LocalCredentialCrypto.NewTotpSecret();
        var managerPassword = LocalCredentialCrypto.NewToken();
        var directory = Path.Combine(Path.GetTempPath(),
            "eisc-m10-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            // The first administrator exists only through the offline command.
            await LocalAccountProvisioner.ProvisionAsync(
                Connection("postgres", password), Agency, manager, Name(manager),
                "admin", managerPassword, managerSecret, key);

            using var server = CreateApiCertificate("CN=127.0.0.1", true);
            using var certificate = CreateApiCertificate("CN=EISC M10 test", false);
            var pfxPassword = LocalCredentialCrypto.NewToken();
            var pfx = Path.Combine(directory, "server.pfx");
            var bindings = Path.Combine(directory, "bindings.json");
            var keyPath = Path.Combine(directory, "totp.key");
            await File.WriteAllBytesAsync(pfx,
                server.Export(X509ContentType.Pfx, pfxPassword));
            await File.WriteAllTextAsync(bindings, JsonSerializer.Serialize(
                new[] { new ClientCertificateBinding(Pin(certificate), manager) }, ApiJson));
            await File.WriteAllBytesAsync(keyPath, key);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var port = FreeLoopbackPort();
            var origin = $"https://127.0.0.1:{port}";

            await using var app = ApiHost.Build(
            [
                "--environment=Production",
                "--Features:AiEnabled=false",
                "--Agency:Id=" + Agency,
                "--ConnectionStrings:RuntimeDb=" + Connection("eisc_m2_probe", password),
                "--Api:ServerCertificatePath=" + pfx,
                "--Api:ServerCertificatePassword=" + pfxPassword,
                "--Api:ClientBindingsPath=" + bindings,
                "--Api:BindAddress=127.0.0.1",
                "--Api:Port=" + port,
                "--BrowserAuth:Enabled=true",
                "--BrowserAuth:Origin=" + origin,
                "--BrowserAuth:KeyPath=" + keyPath,
                "--BrowserAuth:DataMode=synthetic"
            ]);
            await app.StartAsync();

            using var managerClient = CreateApiClient(new Uri(origin), server, null);
            using var userClient = CreateApiClient(new Uri(origin), server, null);
            using var evaluatorClient = CreateApiClient(new Uri(origin), server, null);
            using var anonymous = CreateApiClient(new Uri(origin), server, null);

            async Task<JsonElement> Send(HttpClient client, string path,
                HttpStatusCode expected, object? body = null, string? csrf = null,
                string? requestOrigin = null)
            {
                using var request = new HttpRequestMessage(
                    body is null ? HttpMethod.Get : HttpMethod.Post, path);
                request.Headers.Add("X-EISC-Request", "browser");

                if (body is not null)
                {
                    request.Headers.Add("Origin", requestOrigin ?? origin);
                    request.Content = JsonContent.Create(body, options: ApiJson);
                }

                if (csrf is not null)
                    request.Headers.Add("X-EISC-CSRF", csrf);

                using var response = await client.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();
                Check(response.StatusCode == expected,
                    $"M10 {path}: expected {expected}, received {response.StatusCode} {text}");
                return expected != HttpStatusCode.OK || text.Length == 0
                    ? default : JsonSerializer.Deserialize<JsonElement>(text);
            }

            async Task<string> SignIn(HttpClient client, string username,
                string loginPassword, byte[] secret, long offset = 0)
            {
                var challenge = await Send(client, "/api/auth/password",
                    HttpStatusCode.OK, new { username, password = loginPassword });
                var result = await Send(client, "/api/auth/mfa", HttpStatusCode.OK, new
                {
                    challengeToken = challenge.GetProperty("challengeToken").GetString(),
                    code = M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + offset)
                });
                return result.GetProperty("csrfToken").GetString()!;
            }

            Task<JsonElement> BeginSetup(string username, string temporary,
                HttpStatusCode expected = HttpStatusCode.OK) =>
                Send(anonymous, "/api/auth/setup/begin", expected,
                    new { username, temporaryPassword = temporary });

            Task CompleteSetup(JsonElement setup, string code, string newPassword,
                HttpStatusCode expected) =>
                Send(anonymous, "/api/auth/setup/complete", expected, new
                {
                    challengeToken = setup.GetProperty("challengeToken").GetString(),
                    code, newPassword
                });

            async Task<byte[]> FinishSetup(string username, string temporary, string newPassword)
            {
                var setup = await BeginSetup(username, temporary);
                var secret = DecodeBase32(setup.GetProperty("setupKey").GetString()!);
                await CompleteSetup(setup,
                    M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30),
                    newPassword, HttpStatusCode.NoContent);
                return secret;
            }

            JsonElement Row(JsonElement view, string id) =>
                view.GetProperty("accounts").EnumerateArray()
                    .Single(a => a.GetProperty("accountId").GetString() == id);
            string? Status(JsonElement view, string id) =>
                Row(view, id).GetProperty("status").GetString();

            var csrf = await SignIn(managerClient, Name(manager), managerPassword, managerSecret);
            var temporary = LocalCredentialCrypto.NewToken();

            object New(string id, string role, string? name = null, string? secret = null) =>
                new { accountId = id, username = name ?? Name(id), role,
                    temporaryPassword = secret ?? temporary };

            // Only an administrator, only same-origin, only valid input.
            await Send(anonymous, accounts, HttpStatusCode.Unauthorized);
            await Send(anonymous, "/api/admin/history", HttpStatusCode.Unauthorized);
            await Send(managerClient, accounts, HttpStatusCode.Forbidden,
                New(coordinator, "coordinator"));
            await Send(managerClient, accounts, HttpStatusCode.Forbidden,
                New(coordinator, "coordinator"), csrf, "https://example.invalid");
            foreach (var invalid in new[]
            {
                New(coordinator, "workflow_worker"), New("bad id", "coordinator"),
                New(coordinator, "coordinator", secret: "too-short")
            })
                await Send(managerClient, accounts, HttpStatusCode.BadRequest, invalid, csrf);
            Check(await Count(admin,
                $"SELECT count(*) FROM user_account WHERE id='{coordinator}'") == 0,
                "A rejected account was created.");

            // A created account cannot sign in until its holder finishes setup.
            var view = await Send(managerClient, accounts, HttpStatusCode.OK,
                New(coordinator, "coordinator"), csrf);
            Check(Status(view, coordinator) == "awaiting_setup" &&
                !view.GetRawText().Contains(temporary, StringComparison.Ordinal) &&
                !view.GetRawText().Contains("argon2", StringComparison.Ordinal),
                "The created account was not awaiting setup or exposed a credential.");
            await Send(managerClient, accounts, HttpStatusCode.Conflict,
                New(coordinator, "coordinator"), csrf);
            await Send(managerClient, accounts, HttpStatusCode.Conflict,
                New("M10-OTHER", "coordinator", Name(coordinator)), csrf);
            await Send(managerClient, $"{accounts}/{coordinator}/status",
                HttpStatusCode.Conflict, new { disabled = false }, csrf);
            await Send(userClient, "/api/auth/password", HttpStatusCode.Unauthorized,
                new { username = Name(coordinator), password = temporary });

            await BeginSetup(Name(coordinator), "wrong-temporary-password",
                HttpStatusCode.Unauthorized);
            await BeginSetup("m10-unknown", temporary, HttpStatusCode.Unauthorized);

            var chosen = LocalCredentialCrypto.NewToken();
            var replaced = await BeginSetup(Name(coordinator), temporary);
            var setup = await BeginSetup(Name(coordinator), temporary);
            var userSecret = DecodeBase32(setup.GetProperty("setupKey").GetString()!);
            string Code() => M5Otp(userSecret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);

            await CompleteSetup(replaced, Code(), chosen, HttpStatusCode.Unauthorized);
            await CompleteSetup(setup, "abcdef", chosen, HttpStatusCode.Unauthorized);
            await CompleteSetup(setup, Code(), "too-short", HttpStatusCode.BadRequest);
            await CompleteSetup(setup, Code(), temporary, HttpStatusCode.BadRequest);
            await CompleteSetup(setup, Code(), chosen, HttpStatusCode.NoContent);
            await CompleteSetup(setup, Code(), chosen, HttpStatusCode.Unauthorized);
            await BeginSetup(Name(coordinator), temporary, HttpStatusCode.Unauthorized);

            // Role restrictions apply to the created users.
            var userCsrf = await SignIn(userClient, Name(coordinator), chosen, userSecret);
            await Send(userClient, queue, HttpStatusCode.OK);
            await Send(userClient, accounts, HttpStatusCode.Forbidden);
            await Send(userClient, "/api/admin/history", HttpStatusCode.Forbidden);
            await Send(userClient, accounts, HttpStatusCode.Forbidden,
                New("M10-ESCALATED", "admin"), userCsrf);

            await Send(managerClient, accounts, HttpStatusCode.OK,
                New(evaluator, "evaluator"), csrf);
            var evaluatorPassword = LocalCredentialCrypto.NewToken();
            var evaluatorSecret = await FinishSetup(
                Name(evaluator), temporary, evaluatorPassword);
            await SignIn(evaluatorClient, Name(evaluator), evaluatorPassword, evaluatorSecret);
            await Send(evaluatorClient, queue, HttpStatusCode.Forbidden);
            await Send(evaluatorClient, "/api/workspace/evaluation/cases", HttpStatusCode.OK);

            // Administrators cannot change their own account or a system identity.
            await Execute(admin, """
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
                VALUES('AGY-A','M10-WORKER-PERSON','staff',true,'Synthetic worker','TEST',clock_timestamp());
                INSERT INTO user_account(agency_id,id,person_id,username,roles,disabled_at,created_by,created_at)
                VALUES('AGY-A','M10-WORKER','M10-WORKER-PERSON','m10-worker',ARRAY['workflow_worker'],clock_timestamp(),'TEST',clock_timestamp());
                """);
            foreach (var protectedId in new[] { manager, "M10-WORKER", "M10-MISSING" })
                foreach (var (action, body) in new (string, object)[]
                {
                    ("reset", new { temporaryPassword = temporary }),
                    ("status", new { disabled = true }),
                    ("role", new { role = "biller" }),
                    ("end-sessions", new { }),
                    ("identity", new { verified = true, basis = "Synthetic check in person" })
                })
                    await Send(managerClient, $"{accounts}/{protectedId}/{action}",
                        HttpStatusCode.Forbidden, body, csrf);

            // An administrator records the identity check of an evaluator, once each way.
            var identityPath = $"{accounts}/{evaluator}/identity";
            object IdentityCheck(bool verified, string basis = "Synthetic check in person") =>
                new { verified, basis };
            await Send(evaluatorClient, identityPath, HttpStatusCode.Forbidden, IdentityCheck(true));
            await Send(managerClient, identityPath, HttpStatusCode.Forbidden, IdentityCheck(true));
            await Send(managerClient, identityPath, HttpStatusCode.BadRequest, IdentityCheck(true, "  short   "), csrf);
            await Send(managerClient, identityPath, HttpStatusCode.BadRequest, new { basis = "Synthetic check" }, csrf);
            await Send(managerClient, identityPath, HttpStatusCode.Conflict, IdentityCheck(false), csrf);
            await Send(managerClient, $"{accounts}/{coordinator}/identity",
                HttpStatusCode.Conflict, IdentityCheck(true), csrf);
            JsonElement Identity(JsonElement source) => Row(source, evaluator).GetProperty("identity");
            Check(!Identity(await Send(managerClient, accounts, HttpStatusCode.OK))
                .GetProperty("verified").GetBoolean(), "A new evaluator was already verified.");
            foreach (var verified in new[] { true, false, true })
            {
                var checkedView = Identity(await Send(managerClient, identityPath,
                    HttpStatusCode.OK, IdentityCheck(verified), csrf));
                Check(checkedView.GetProperty("verified").GetBoolean() == verified &&
                    checkedView.GetProperty("checkedBy").GetString() == manager &&
                    checkedView.GetProperty("basis").GetString() == "Synthetic check in person",
                    "The identity check was not recorded.");
                await Send(managerClient, identityPath, HttpStatusCode.Conflict, IdentityCheck(verified), csrf);
            }
            Check(await Count(admin,
                $"SELECT count(*) FROM identity_verification WHERE actor_id='{evaluator}'") == 3 &&
                await Count(admin, $"SELECT count(*) FROM audit_event WHERE target_id='{evaluator}' AND action LIKE 'account_identity_%'") == 3,
                "Identity checks are missing from the history.");

            // Ending sessions signs the user out but leaves the account usable.
            view = await Send(managerClient, accounts, HttpStatusCode.OK);
            Check(Row(view, coordinator).GetProperty("activeSessions").GetInt32() == 1 &&
                Status(view, coordinator) == "active" &&
                !view.GetRawText().Contains("M10-WORKER", StringComparison.Ordinal),
                "Unexpected account list.");
            view = await Send(managerClient, $"{accounts}/{coordinator}/end-sessions",
                HttpStatusCode.OK, new { }, csrf);
            Check(Row(view, coordinator).GetProperty("activeSessions").GetInt32() == 0,
                "Sessions were not ended.");
            await Send(userClient, queue, HttpStatusCode.Unauthorized);

            // A role cannot change underneath current case assignments.
            await Execute(admin, $"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','M10-ASSIGNMENT','{CaseId}','{coordinator}','coordinator','events',
                    clock_timestamp(),'{manager}','TEST',clock_timestamp());
                """);
            await Send(managerClient, $"{accounts}/{coordinator}/role",
                HttpStatusCode.Conflict, new { role = "biller" }, csrf);
            await Execute(admin,
                "UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='M10-ASSIGNMENT'");
            view = await Send(managerClient, $"{accounts}/{coordinator}/role",
                HttpStatusCode.OK, new { role = "biller" }, csrf);
            Check(Row(view, coordinator).GetProperty("roles")[0].GetString() == "biller",
                "The role was not changed.");

            // Disabling blocks sign-in; enabling restores it.
            await Send(managerClient, $"{accounts}/{coordinator}/status",
                HttpStatusCode.OK, new { disabled = true }, csrf);
            await Send(userClient, "/api/auth/password", HttpStatusCode.Unauthorized,
                new { username = Name(coordinator), password = chosen });
            await Send(managerClient, $"{accounts}/{coordinator}/status",
                HttpStatusCode.OK, new { disabled = false }, csrf);
            await SignIn(userClient, Name(coordinator), chosen, userSecret, 1);
            await Send(userClient, queue, HttpStatusCode.Forbidden);

            // A reset stops the old credentials at once and needs a new setup.
            await Send(managerClient, $"{accounts}/{coordinator}/reset",
                HttpStatusCode.OK, new { temporaryPassword = temporary }, csrf);
            await Send(userClient, "/api/workspace/recovery", HttpStatusCode.Unauthorized);
            await Send(userClient, "/api/auth/password", HttpStatusCode.Unauthorized,
                new { username = Name(coordinator), password = chosen });
            await Execute(admin, $"""
                UPDATE account_setup SET issued_at=issued_at-interval '25 hours',
                    expires_at=expires_at-interval '25 hours' WHERE actor_id='{coordinator}'
                """);
            await BeginSetup(Name(coordinator), temporary, HttpStatusCode.Unauthorized);
            Check(Status(await Send(managerClient, accounts, HttpStatusCode.OK), coordinator)
                == "setup_expired", "An expired setup was not shown.");
            await Send(managerClient, $"{accounts}/{coordinator}/reset",
                HttpStatusCode.OK, new { temporaryPassword = temporary }, csrf);
            var pending = await BeginSetup(Name(coordinator), temporary);
            view = await Send(managerClient, $"{accounts}/{coordinator}/status",
                HttpStatusCode.OK, new { disabled = true }, csrf);
            Check(Status(view, coordinator) == "no_credentials", "Setup was not cancelled.");
            await CompleteSetup(pending, M5Otp(DecodeBase32(
                    pending.GetProperty("setupKey").GetString()!),
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30),
                chosen, HttpStatusCode.Unauthorized);

            // Every change is in the history, without sign-ins or credentials.
            var history = await Send(managerClient, "/api/admin/history", HttpStatusCode.OK);
            var entries = history.GetProperty("entries").EnumerateArray().ToArray();
            string[] expectedActions =
            [
                "account_created", "account_setup_completed", "account_sessions_ended",
                "account_role_changed", "account_disabled", "account_enabled",
                "account_credentials_reset"
            ];
            Check(expectedActions.All(action => entries.Any(e =>
                    e.GetProperty("action").GetString() == action &&
                    e.GetProperty("targetId").GetString() == coordinator)) &&
                entries.All(e => !e.GetProperty("action").GetString()!
                    .StartsWith("browser_session", StringComparison.Ordinal)),
                "Administrative history is incomplete.");
            var newest = entries[0].GetProperty("sequence").GetInt64();
            var older = await Send(managerClient, $"/api/admin/history?before={newest}",
                HttpStatusCode.OK);
            Check(older.GetProperty("entries")[0].GetProperty("sequence").GetInt64()
                == entries[1].GetProperty("sequence").GetInt64(), "History paging failed.");

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','user_account','INSERT')
                    AND NOT has_any_column_privilege('eisc_runtime','user_account','UPDATE')
                    AND NOT has_table_privilege('eisc_runtime','account_setup','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','account_setup','DELETE')
                    AND NOT has_table_privilege('eisc_runtime','identity_verification','SELECT,INSERT,UPDATE,DELETE')
                    AND NOT has_any_column_privilege('eisc_runtime','person','UPDATE')
                    AND NOT has_column_privilege('eisc_runtime','account_setup','temporary_hash','UPDATE')
                    AND NOT has_column_privilege('eisc_runtime','account_setup','expires_at','UPDATE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_account\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                """), "Unexpected account administration privileges.");

            Console.WriteLine("M10_ACCOUNT_ADMINISTRATION_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, true);
        }
    }
}
