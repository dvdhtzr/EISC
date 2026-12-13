using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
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
    private static async Task VerifyM5BrowserHttpAsync(
        NpgsqlConnection admin,
        string password)
    {
        const string actor = "M5-HTTP-SYNTHETIC";
        const string username = "m5-http-synthetic";

        var loginPassword = LocalCredentialCrypto.NewToken();
        var key = RandomNumberGenerator.GetBytes(32);
        var secret = LocalCredentialCrypto.NewTotpSecret();

        var directory = Path.Combine(
            Path.GetTempPath(),
            "eisc-m5-http-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            await LocalAccountProvisioner.ProvisionAsync(
                Connection("postgres",password),
                Agency,actor,username,"coordinator",
                loginPassword,secret,key);

            var keyPath = Path.Combine(directory,"totp.key");

            await File.WriteAllBytesAsync(keyPath,key);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(
                    keyPath,
                    UnixFileMode.UserRead |
                    UnixFileMode.UserWrite);

            using var server = CreateApiCertificate(
                "CN=127.0.0.1",true);

            using var certificate = CreateApiCertificate(
                "CN=EISC synthetic browser test",false);

            var pfx = Path.Combine(directory,"server.pfx");
            var bindings = Path.Combine(directory,"bindings.json");
            var pfxPassword = LocalCredentialCrypto.NewToken();

            await File.WriteAllBytesAsync(
                pfx,
                server.Export(
                    X509ContentType.Pfx,pfxPassword));

            await File.WriteAllTextAsync(
                bindings,
                JsonSerializer.Serialize(
                    new[]
                    {
                        new ClientCertificateBinding(
                            Pin(certificate),actor)
                    },ApiJson));

            var listener = new TcpListener(
                IPAddress.Loopback,0);

            listener.Start();

            var port = ((IPEndPoint)
                listener.LocalEndpoint).Port;

            listener.Stop();

            var origin = "https://127.0.0.1:" + port;

            var webRoot = Environment.GetEnvironmentVariable(
                "EISC_M5_WEB_ROOT");

            await using var app = ApiHost.Build(
            [
                "--environment=Production",
                "--Features:AiEnabled=false",
                "--Agency:Id="+Agency,
                "--ConnectionStrings:RuntimeDb="+
                    Connection("eisc_m2_probe",password),
                "--Api:ServerCertificatePath="+pfx,
                "--Api:ServerCertificatePassword="+pfxPassword,
                "--Api:ClientBindingsPath="+bindings,
                "--Api:BindAddress=127.0.0.1",
                "--Api:Port="+port,
                "--BrowserAuth:Enabled=true",
                "--BrowserAuth:Origin="+origin,
                "--BrowserAuth:KeyPath="+keyPath,
                "--BrowserAuth:DataMode=synthetic",
                ..(webRoot is null
                    ? Array.Empty<string>()
                    : new[] { "--BrowserAuth:WebRoot="+webRoot })
            ]);

            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(30));

            await app.StartAsync(timeout.Token);

            try
            {
                var address = new Uri(app.Urls.Single());

                Check(address.Scheme=="https",
                    "HTTPS is required.");

                using var browser = CreateApiClient(
                    address,server,null);

                using var anonymous = CreateApiClient(
                    address,server,null);

                using var transport = CreateApiClient(
                    address,server,certificate);

                async Task<HttpResponseMessage> Send(
                    HttpClient client,
                    HttpMethod method,
                    string path,
                    object? body=null,
                    string? requestOrigin=null,
                    string? csrf=null,
                    bool header=true,
                    string? cookie=null)
                {
                    using var request =
                        new HttpRequestMessage(method,path);

                    if (body is not null)
                        request.Content = JsonContent.Create(
                            body,options:ApiJson);

                    if (header)
                        request.Headers.TryAddWithoutValidation(
                            "X-EISC-Request","browser");

                    if (requestOrigin is not null)
                        request.Headers.TryAddWithoutValidation(
                            "Origin",requestOrigin);

                    if (csrf is not null)
                        request.Headers.TryAddWithoutValidation(
                            "X-EISC-CSRF",csrf);

                    if (cookie is not null)
                        request.Headers.TryAddWithoutValidation(
                            "Cookie",cookie);

                    return await client.SendAsync(request);
                }

                async Task Expect(
                    Task<HttpResponseMessage> pending,
                    HttpStatusCode expected,
                    string message)
                {
                    using var response = await pending;

                    Check(response.StatusCode==expected,
                        message+" Status="+(int)response.StatusCode);
                }

                if (webRoot is not null)
                {
                    string[] routes =
                    [
                        "/",
                        "/queue",
                        "/cases/DEMO-001/coordinator",
                        "/cases/DEMO-001/evaluation",
                        "/billing/lines/TEST-LINE",
                        "/cases/DEMO-001/ai/drafts/TEST-DRAFT"
                    ];

                    string? index = null;

                    foreach (var route in routes)
                    {
                        using var shell =
                            await anonymous.GetAsync(route);

                        Check(shell.StatusCode==HttpStatusCode.OK,
                            "Application shell route failed: "+route);

                        Check(
                            shell.Content.Headers.ContentType?.MediaType
                                =="text/html",
                            "Application shell content type incorrect.");

                        Check(
                            shell.Headers.CacheControl?.NoStore==true,
                            "Application shell is cacheable.");

                        var policy = string.Join(" ",
                            shell.Headers.GetValues(
                                "Content-Security-Policy"));

                        Check(
                            policy.Contains("connect-src 'self'")
                            && policy.Contains("frame-ancestors 'none'")
                            && policy.Contains("script-src 'self'"),
                            "Application security policy incomplete.");

                        var html =
                            await shell.Content.ReadAsStringAsync();

                        index ??= html;

                        Check(html==index,
                            "Deep link did not serve the same shell.");
                    }

                    var assets =
                        System.Text.RegularExpressions.Regex.Matches(
                            index!,
                            "(?:src|href)=\"(/assets/[^\"]+)\"");

                    Check(assets.Count>=2,
                        "Compiled JavaScript and CSS assets missing.");

                    foreach (
                        System.Text.RegularExpressions.Match asset
                        in assets)
                    {
                        using var response =
                            await anonymous.GetAsync(
                                asset.Groups[1].Value);

                        Check(response.StatusCode==HttpStatusCode.OK,
                            "Compiled application asset unavailable.");

                        Check(
                            (await response.Content
                                .ReadAsByteArrayAsync()).Length>0,
                            "Empty application asset.");
                    }

                    await Expect(
                        Send(anonymous,HttpMethod.Get,
                            "/api/unknown-operation"),
                        HttpStatusCode.NotFound,
                        "Unknown API returned application HTML.");

                    await Expect(
                        anonymous.GetAsync("/assets/missing.js"),
                        HttpStatusCode.NotFound,
                        "Missing asset returned application HTML.");

                    await Expect(
                        anonymous.GetAsync("/unknown-route"),
                        HttpStatusCode.NotFound,
                        "Unknown route returned application HTML.");

                    Console.WriteLine("M5_COMPILED_APPLICATION_HOST_PASS");
                }

                const string login = "/api/auth/password";
                const string mfa = "/api/auth/mfa";
                const string session = "/api/auth/session";
                const string logout = "/api/auth/logout";

                var credentials = new
                {
                    username,
                    password=loginPassword
                };

                await Expect(
                    Send(anonymous,HttpMethod.Get,session),
                    HttpStatusCode.Unauthorized,
                    "Anonymous session admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,login,credentials),
                    HttpStatusCode.Forbidden,
                    "Missing Origin admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,login,credentials,
                        "https://example.invalid"),
                    HttpStatusCode.Forbidden,
                    "Cross-origin login admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,login,credentials,
                        origin,header:false),
                    HttpStatusCode.Forbidden,
                    "Missing browser header admitted.");

                await Expect(
                    Send(transport,HttpMethod.Post,login,
                        credentials,origin),
                    HttpStatusCode.Forbidden,
                    "Certificate admitted to browser login.");

                await Expect(
                    Send(browser,HttpMethod.Post,login,
                        new { username,password="wrong" },origin),
                    HttpStatusCode.Unauthorized,
                    "Wrong password admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,login,
                        new
                        {
                            username,
                            password=loginPassword,
                            roles=new[]{"admin"}
                        },origin),
                    HttpStatusCode.BadRequest,
                    "Caller-controlled roles admitted.");

                using var first = await Send(
                    browser,HttpMethod.Post,login,
                    credentials,origin);

                Check(first.StatusCode==HttpStatusCode.OK,
                    "Correct password rejected.");

                using var challengeJson = JsonDocument.Parse(
                    await first.Content.ReadAsStringAsync());

                var challenge = challengeJson.RootElement
                    .GetProperty("challengeToken").GetString()!;

                await Expect(
                    Send(browser,HttpMethod.Get,session),
                    HttpStatusCode.Unauthorized,
                    "Password alone established session.");

                var code = M5Otp(
                    secret,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);

                using var verified = await Send(
                    browser,HttpMethod.Post,mfa,
                    new { challengeToken=challenge,code },
                    origin);

                Check(verified.StatusCode==HttpStatusCode.OK,
                    "Valid MFA rejected.");

                var cookies = verified.Headers
                    .GetValues("Set-Cookie").ToArray();

                Check(cookies.Length==2,
                    "Expected two protected cookies.");

                foreach (var cookie in cookies)
                {
                    Check(
                        cookie.Contains("; secure",
                            StringComparison.OrdinalIgnoreCase)
                        && cookie.Contains("; httponly",
                            StringComparison.OrdinalIgnoreCase)
                        && cookie.Contains("samesite=strict",
                            StringComparison.OrdinalIgnoreCase)
                        && cookie.Contains("path=/",
                            StringComparison.OrdinalIgnoreCase)
                        && !cookie.Contains("domain=",
                            StringComparison.OrdinalIgnoreCase),
                        "Invalid cookie security attributes.");
                }

                var sessionPair = cookies.Single(c =>
                    c.StartsWith("__Host-eisc-session=",
                        StringComparison.Ordinal)).Split(';')[0];

                var csrfPair = cookies.Single(c =>
                    c.StartsWith("__Host-eisc-csrf=",
                        StringComparison.Ordinal)).Split(';')[0];

                var rawSession =
                    sessionPair["__Host-eisc-session=".Length..];

                var rawCookie = sessionPair+"; "+csrfPair;

                Check(
                    !(await verified.Content.ReadAsStringAsync())
                        .Contains(rawSession,StringComparison.Ordinal),
                    "Session token leaked in JSON.");

                using var current = await Send(
                    browser,HttpMethod.Get,session);

                Check(current.StatusCode==HttpStatusCode.OK,
                    "Browser session unavailable.");

                Check(current.Headers.CacheControl?.NoStore==true,
                    "Sensitive session response is cacheable.");

                using var identityJson = JsonDocument.Parse(
                    await current.Content.ReadAsStringAsync());

                var identity = identityJson.RootElement;

                Check(
                    identity.GetProperty("actorId").GetString()==actor
                    && identity.GetProperty("agencyId").GetString()==Agency
                    && identity.GetProperty("roles")
                        .EnumerateArray()
                        .Select(x=>x.GetString())
                        .SequenceEqual(new[]{"coordinator"})
                    && !identity.GetProperty("aiEnabled").GetBoolean(),
                    "Incorrect browser identity or AI state.");

                Check(
                    identity.GetProperty("dataMode").GetString()
                        =="synthetic",
                    "Server-derived data mode incorrect.");

                var csrfToken = identity.GetProperty("csrfToken")
                    .GetString()!;

                using var repository =
                    new BrowserAuthenticationRepository(
                        Connection("eisc_m2_probe",password),
                        Agency,key);

                var authenticator =
                    new BrowserCallContextAuthenticator(repository);

                var context = await authenticator.AuthenticateAsync(
                    rawSession,csrfToken,true,
                    ToolPurpose.Coordination);

                Check(
                    context.ActorId==actor
                    && context.AgencyId==Agency
                    && context.Purpose==ToolPurpose.Coordination,
                    "Incorrect trusted context.");

                await Reject<UnauthorizedAccessException>(
                    ()=>authenticator.AuthenticateAsync(
                        rawSession,csrfToken,true,
                        ToolPurpose.Billing));

                await Reject<UnauthorizedAccessException>(
                    ()=>authenticator.AuthenticateAsync(
                        rawSession,null,true,
                        ToolPurpose.Coordination));

                await Expect(
                    Send(browser,HttpMethod.Get,
                        "/cases/DEMO-001"),
                    HttpStatusCode.Unauthorized,
                    "Browser unlocked certificate-only route.");

                await Expect(
                    Send(transport,HttpMethod.Get,
                        "/cases/DEMO-001",cookie:rawCookie),
                    HttpStatusCode.Forbidden,
                    "Mixed credentials admitted.");

                await Expect(
                    Send(transport,HttpMethod.Get,session,
                        cookie:rawCookie),
                    HttpStatusCode.Forbidden,
                    "Certificate unlocked browser session.");

                Console.WriteLine("M5_HTTPS_BROWSER_IDENTITY_PASS");

                const string queuePath = "/api/workspace/queue";

                await Expect(
                    Send(anonymous,HttpMethod.Get,queuePath),
                    HttpStatusCode.Unauthorized,
                    "Anonymous queue access admitted.");

                using (var unassigned = await Send(
                    browser,HttpMethod.Get,queuePath))
                {
                    Check(unassigned.StatusCode==HttpStatusCode.OK,
                        "Unassigned coordinator queue failed.");

                    using var empty = JsonDocument.Parse(
                        await unassigned.Content.ReadAsStringAsync());

                    Check(
                        empty.RootElement.GetProperty("cases")
                            .GetArrayLength()==0
                        && empty.RootElement.GetProperty("tasks")
                            .GetArrayLength()==0,
                        "Unassigned coordinator received case data.");
                }

                await Execute(admin,"""
                    INSERT INTO task(
                        agency_id,id,case_id,service_id,kind,
                        owner_id,due_at,deadline_basis,status,
                        created_by,created_at)
                    VALUES (
                        'AGY-A','M5-OTHER-OWNER-TASK','DEMO-001',
                        NULL,'obtain_signed_health_evidence',
                        'M5-HTTP-SYNTHETIC',
                        clock_timestamp()-interval '1 day',
                        'synthetic_followup','open',
                        'SYNTHETIC-SEED',clock_timestamp());
                    """);

                async Task SignInQueueAccount(
                    HttpClient client,
                    string accountUsername,
                    string accountPassword,
                    byte[] accountSecret)
                {
                    using var start = await Send(
                        client,HttpMethod.Post,login,
                        new
                        {
                            username=accountUsername,
                            password=accountPassword
                        },
                        origin);

                    Check(start.StatusCode==HttpStatusCode.OK,
                        "Queue account password authentication failed.");

                    using var challengeBody = JsonDocument.Parse(
                        await start.Content.ReadAsStringAsync());

                    var challengeToken = challengeBody.RootElement
                        .GetProperty("challengeToken").GetString()!;

                    using var finish = await Send(
                        client,HttpMethod.Post,mfa,
                        new
                        {
                            challengeToken,
                            code=M5Otp(
                                accountSecret,
                                DateTimeOffset.UtcNow
                                    .ToUnixTimeSeconds()/30)
                        },
                        origin);

                    Check(finish.StatusCode==HttpStatusCode.OK,
                        "Queue account MFA failed.");
                }

                var assignedSecret =
                    LocalCredentialCrypto.NewTotpSecret();

                var billerSecret =
                    LocalCredentialCrypto.NewTotpSecret();

                try
                {
                    var assignedPassword =
                        LocalCredentialCrypto.NewToken();

                    await LocalAccountProvisioner.ProvisionAsync(
                        Connection("postgres",password),
                        Agency,"OSC-001","synthetic-osc",null,
                        assignedPassword,assignedSecret,key);

                    using var assignedClient = CreateApiClient(
                        address,server,null);

                    await SignInQueueAccount(
                        assignedClient,"synthetic-osc",
                        assignedPassword,assignedSecret);

                    using var queueResponse = await Send(
                        assignedClient,HttpMethod.Get,queuePath);

                    Check(queueResponse.StatusCode==HttpStatusCode.OK,
                        "Assigned coordinator queue failed.");

                    using var queueJson = JsonDocument.Parse(
                        await queueResponse.Content.ReadAsStringAsync());

                    var queue = queueJson.RootElement;
                    var knownAt = queue.GetProperty("knownAt")
                        .GetDateTimeOffset();

                    var cases = queue.GetProperty("cases")
                        .EnumerateArray().ToArray();

                    var tasks = queue.GetProperty("tasks")
                        .EnumerateArray().ToArray();

                    var expectedCases = (string[])(await Scalar(
                        admin,"""
                        SELECT ARRAY(
                            SELECT c.id FROM "case" c
                            WHERE c.agency_id='AGY-A'
                            AND EXISTS (
                                SELECT 1 FROM assignment a
                                WHERE a.agency_id=c.agency_id
                                AND a.case_id=c.id
                                AND a.agency_user_id='OSC-001'
                                AND a.role='coordinator'
                                AND a.scope='events'
                                AND a."start"<=@now
                                AND (a."end" IS NULL OR a."end">@now)))
                        """,("now",knownAt)))!;

                    var actualCases = cases.Select(c =>
                        c.GetProperty("caseId").GetString()!)
                        .ToArray();

                    Check(
                        actualCases.Order(StringComparer.Ordinal)
                        .SequenceEqual(
                            expectedCases.Order(StringComparer.Ordinal)),
                        "Queue case assignment projection differs from database.");

                    var expectedTasks = (string[])(await Scalar(
                        admin,"""
                        SELECT ARRAY(
                            SELECT t.id FROM task t
                            WHERE t.agency_id='AGY-A'
                              AND t.owner_id='OSC-001'
                              AND t.created_at<=@now
                              AND t.case_id=ANY(@cases))
                        """,
                        ("now",knownAt),
                        ("cases",expectedCases)))!;

                    var actualTasks = tasks.Select(t =>
                        t.GetProperty("taskId").GetString()!)
                        .ToArray();

                    Check(
                        actualTasks.Order(StringComparer.Ordinal)
                        .SequenceEqual(
                            expectedTasks.Order(StringComparer.Ordinal)),
                        "Queue task ownership projection differs from database.");

                    Check(
                        !actualTasks.Contains("M5-OTHER-OWNER-TASK"),
                        "Another account's task was disclosed.");

                    var demo = cases.Single(c =>
                        c.GetProperty("caseId").GetString()=="DEMO-001");

                    Check(
                        demo.GetProperty("childName").GetString()
                            =="Maya Example",
                        "DEMO-001 persisted identity was not projected.");

                    Check(
                        queue.GetProperty("timeZone").GetString()
                            =="America/New_York",
                        "Agency timezone incorrect.");

                    foreach (var task in tasks)
                    {
                        var id = task.GetProperty("taskId").GetString()!;
                        var status = task.GetProperty("status").GetString()!;
                        var due = task.GetProperty("dueAt")
                            .GetDateTimeOffset();

                        Check(
                            await Scalar(admin,"""
                                SELECT status=@status AND due_at=@due
                                FROM task
                                WHERE agency_id='AGY-A' AND id=@id
                                """,
                                ("status",status),
                                ("due",due),
                                ("id",id)) is true,
                            "Queue task status or deadline differs from database.");

                        var expectedPriority = status=="closed"
                            ? "completed"
                            : status!="open"
                                ? "review"
                                : due<=knownAt
                                    ? "overdue"
                                    : due<=knownAt.AddHours(48)
                                        ? "due_soon"
                                        : "upcoming";

                        Check(
                            task.GetProperty("priority").GetString()
                                ==expectedPriority,
                            "Queue priority incorrect.");
                    }

                    Check(
                        actualTasks.Contains("TASK-SPCH-FIRST")
                        && actualTasks.Contains("TASK-SI-FIRST")
                        && actualTasks.Contains("TASK-HEALTH"),
                        "Required DEMO-001 task records missing.");

                    Console.WriteLine("M5_REAL_QUEUE_PROJECTION_PASS");

                    var billerPassword =
                        LocalCredentialCrypto.NewToken();

                    await LocalAccountProvisioner.ProvisionAsync(
                        Connection("postgres",password),
                        Agency,"M5-QUEUE-BILLER","m5-queue-biller",
                        "biller",billerPassword,billerSecret,key);

                    using var billerClient = CreateApiClient(
                        address,server,null);

                    await SignInQueueAccount(
                        billerClient,"m5-queue-biller",
                        billerPassword,billerSecret);

                    await Expect(
                        Send(billerClient,HttpMethod.Get,queuePath),
                        HttpStatusCode.Forbidden,
                        "Biller gained coordinator queue access.");

                    Check(
                        await True(admin,"""
                            SELECT EXISTS (
                                SELECT 1 FROM audit_event
                                WHERE agency_id='AGY-A'
                                AND actor_id='OSC-001'
                                AND action='work_queue_read'
                                AND purpose='coordination')
                            """),
                        "Queue read audit was not recorded.");

                    Console.WriteLine("M5_REAL_QUEUE_AUTHORIZATION_PASS");
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(assignedSecret);
                    CryptographicOperations.ZeroMemory(billerSecret);
                }

                await Expect(
                    Send(browser,HttpMethod.Post,logout,
                        new object(),origin),
                    HttpStatusCode.Forbidden,
                    "Logout without CSRF admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,logout,
                        new object(),origin,
                        LocalCredentialCrypto.NewToken()),
                    HttpStatusCode.Forbidden,
                    "Forged CSRF admitted.");

                await Expect(
                    Send(browser,HttpMethod.Post,logout,
                        new object(),"https://example.invalid",
                        csrfToken),
                    HttpStatusCode.Forbidden,
                    "Cross-origin logout admitted.");

                await Expect(
                    Send(browser,HttpMethod.Get,session),
                    HttpStatusCode.OK,
                    "Rejected logout revoked session.");

                await Expect(
                    Send(browser,HttpMethod.Post,logout,
                        new object(),origin,csrfToken),
                    HttpStatusCode.NoContent,
                    "Authorized logout failed.");

                await Expect(
                    Send(browser,HttpMethod.Get,session),
                    HttpStatusCode.Unauthorized,
                    "Logged-out session remained active.");

                await Expect(
                    Send(anonymous,HttpMethod.Get,session,
                        cookie:rawCookie),
                    HttpStatusCode.Unauthorized,
                    "Revoked cookie remained reusable.");

                await Expect(
                    Send(browser,HttpMethod.Post,mfa,
                        new { challengeToken=challenge,code },
                        origin),
                    HttpStatusCode.Unauthorized,
                    "Consumed MFA challenge reused.");

                Check(
                    await True(admin,
                        "SELECT eisc_verify_audit_chain()"),
                    "Authentication audit chain invalid.");

                Console.WriteLine("M5_HTTPS_BROWSER_CSRF_LOGOUT_PASS");
                Console.WriteLine("M5_BROWSER_HTTP_ACCEPTANCE_PASS");
            }
            finally
            {
                using var stop = new CancellationTokenSource(
                    TimeSpan.FromSeconds(10));

                await app.StopAsync(stop.Token);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(secret);
            Directory.Delete(directory,true);
        }
    }
}
