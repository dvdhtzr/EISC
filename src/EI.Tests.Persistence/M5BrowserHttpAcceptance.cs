using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Blobs;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5BrowserHttpAsync(
        NpgsqlConnection admin,
        string password,
        bool packetBrowserOnly=false, bool intakeBrowserOnly=false,bool exceptionBrowserOnly=false)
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
                async Task VerifyPacketBrowserAsync()
                {
                    Check(webRoot=="/ui",
                        "Qualified browser application required.");

                    const string packetActor="Q43-PACKET-BROWSER";
                    const string packetUsername="q43-packet-browser";

                    var packetPassword=LocalCredentialCrypto.NewToken();
                    var packetSecret=LocalCredentialCrypto.NewTotpSecret();

                    try
                    {
                        await LocalAccountProvisioner.ProvisionAsync(
                            Connection("postgres",password),
                            Agency,packetActor,packetUsername,
                            "evaluator",packetPassword,packetSecret,key);

                        await VerifyM5PacketDocumentsAsync(
                            admin,password,async phase =>
                            {
                                if (phase=="packet-pending")
                                {
                                    await Execute(admin,"""
                                        INSERT INTO assignment(
                                            agency_id,id,case_id,
                                            agency_user_id,role,scope,
                                            "start",approver_id,
                                            created_by,created_at)
                                        VALUES(
                                            'AGY-A','Q43-BROWSER-EVAL',
                                            'Q43-PACKET-CASE',
                                            'Q43-PACKET-BROWSER',
                                            'evaluator','evaluation',
                                            clock_timestamp(),'OSC-001',
                                            'TEST',clock_timestamp())
                                        """);
                                }

                                if (phase=="packet-consent-scoped")
                                {
                                    await Execute(admin,"""
                                        INSERT INTO assignment(
                                            agency_id,id,case_id,
                                            agency_user_id,role,scope,
                                            "start",approver_id,
                                            created_by,created_at)
                                        VALUES(
                                            'AGY-A','Q43-BROWSER-CONSENT',
                                            'Q43-PACKET-CASE',
                                            'Q43-PACKET-BROWSER',
                                            'evaluator','consents',
                                            clock_timestamp(),'OSC-001',
                                            'TEST',clock_timestamp())
                                        """);
                                }

                                await VerifyM5BrowserJourneyAsync(
                                    phase,origin,packetUsername,
                                    packetPassword,packetSecret);
                            });

                        Console.WriteLine(
                            "M5_PACKET_BROWSER_INTEGRATION_PASS");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(
                            packetSecret);
                    }
                }

                if (intakeBrowserOnly)
                {
                    var intakeSecret=LocalCredentialCrypto.NewTotpSecret();
                    var intakePassword=LocalCredentialCrypto.NewToken();
                    try
                    {
                        // Fixture initialization replaces credentials with synthetic placeholders.
                        // Provision real browser credentials only at the first protected checkpoint.
                        var provisioned=false;
                        IntakeBrowserCheckpoint=async phase =>
                        {
                            if (!provisioned)
                            {
                                await LocalAccountProvisioner.ProvisionAsync(Connection("postgres",password),
                                    Agency,"OSC-001","synthetic-osc",null,intakePassword,intakeSecret,key);
                                provisioned=true;
                            }
                            // Every checkpoint authenticates afresh. Preserve the production eight-attempt,
                            // five-minute password and MFA limits rather than resetting or bypassing them.
                            if (exceptionBrowserOnly)
                            {
                                var digest=Convert.ToHexStringLower(SHA256.HashData(
                                    System.Text.Encoding.UTF8.GetBytes("OSC-001")));
                                var remaining=Convert.ToDouble(await Scalar(admin,"""
                                    SELECT greatest(0,coalesce(max(extract(epoch FROM
                                        (window_start + interval '301 seconds' - clock_timestamp()))),0))::double precision
                                    FROM browser_auth_throttle
                                    WHERE agency_id='AGY-A' AND attempts>=8
                                      AND bucket IN (@passwordBucket,@mfaBucket)
                                    """,("passwordBucket","password:"+digest),("mfaBucket","mfa:"+digest)));
                                Check(remaining<=302,"Unexpected browser throttle window.");
                                if (remaining>0)
                                {
                                    Console.WriteLine($"Waiting {Math.Ceiling(remaining)} seconds for the synthetic account authentication window before {phase}.");
                                    await Task.Delay(TimeSpan.FromSeconds(Math.Ceiling(remaining)));
                                }
                            }
                            string? requestKey=null;
                            await VerifyM5BrowserJourneyAsync(phase,origin,"synthetic-osc",intakePassword,intakeSecret,
                                completedKey:phase is "intake-combined-contact" or "intake-combined-appointment" or "exception-submit"
                                    ? value=>requestKey=value : null);
                            return requestKey;
                        };
                        await VerifyM5ReferralClockAsync(admin,password,includeException:exceptionBrowserOnly,
                            includeExceptionReview:exceptionBrowserOnly);
                        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"Integrated intake audit invalid.");
                        if (exceptionBrowserOnly) Console.WriteLine("M5_R34D1C_EXCEPTION_BROWSER_PERSISTED_PASS");
                        Console.WriteLine("M5_R34_INTAKE_BROWSER_PERSISTED_PASS");
                    }
                    finally
                    {
                        IntakeBrowserCheckpoint=null;
                        CryptographicOperations.ZeroMemory(intakeSecret);
                    }
                    return;
                }

                if (packetBrowserOnly)
                {
                    await VerifyPacketBrowserAsync();
                    return;
                }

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
                        "/cases/DEMO-001/closing",
                        "/cases/DEMO-002/supervision",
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
                            "(?:src|href)=\"(/assets/[^\"]+)\"",
                            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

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
                            .GetArrayLength()==0
                        && empty.RootElement.GetProperty("attention")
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

                    if (Environment.GetEnvironmentVariable(
                        "EISC_M5_AUTH_ONLY") == "1")
                    {
                        const string qCase =
                            "/api/workspace/cases/DEMO-001";

                        async Task<JsonElement> QRead(
                            HttpClient client,string path)
                        {
                            using var response = await Send(
                                client,HttpMethod.Get,path);
                            Check(response.StatusCode==HttpStatusCode.OK,
                                $"Read failed: {path}: {response.StatusCode}");
                            using var doc = JsonDocument.Parse(
                                await response.Content.ReadAsStringAsync());
                            return doc.RootElement.Clone();
                        }

                        var qCsrf = (await QRead(assignedClient,session))
                            .GetProperty("csrfToken").GetString()!;

                        async Task<HttpResponseMessage> QPost(
                            HttpClient client,string path,object body,
                            string requestKey,string? version,string? csrf)
                        {
                            using var request = new HttpRequestMessage(
                                HttpMethod.Post,path);
                            request.Headers.Add("Origin",origin);
                            request.Headers.Add("X-EISC-Request","browser");
                            request.Headers.Add("Idempotency-Key",requestKey);
                            if (version is not null)
                                request.Headers.Add("If-Match",$"\"{version}\"");
                            if (csrf is not null)
                                request.Headers.Add("X-EISC-CSRF",csrf);
                            request.Content = new StringContent(
                                JsonSerializer.Serialize(body),
                                System.Text.Encoding.UTF8,"application/json");
                            return await client.SendAsync(request);
                        }

                        async Task<JsonElement> QWrite(
                            string path,object body,string requestKey,
                            string version)
                        {
                            using var response = await QPost(
                                assignedClient,path,body,
                                requestKey,version,qCsrf);
                            Check(response.StatusCode==HttpStatusCode.OK,
                                $"Write failed: {path}: {response.StatusCode}");
                            using var doc = JsonDocument.Parse(
                                await response.Content.ReadAsStringAsync());
                            return doc.RootElement.Clone();
                        }

                        await Expect(
                            Send(anonymous,HttpMethod.Get,qCase+"/coordinator"),
                            HttpStatusCode.Unauthorized,"Anonymous case access.");

                        await Expect(
                            Send(browser,HttpMethod.Get,qCase+"/coordinator"),
                            HttpStatusCode.Forbidden,"Unassigned case access.");

                        await Expect(
                            Send(billerClient,HttpMethod.Get,qCase+"/coordinator"),
                            HttpStatusCode.Forbidden,"Biller case access.");

                        var qOverview = await QRead(
                            assignedClient,qCase+"/coordinator");

                        Check(qOverview.GetProperty("caseId").GetString()
                            =="DEMO-001"
                            && qOverview.GetProperty("childName").GetString()
                            =="Maya Example","Incorrect case projection.");

                        var qHistory = qOverview.GetProperty("history");

                        Check(qHistory.GetProperty("events").GetArrayLength()>0,
                            "Case history missing.");

                        Check(qHistory.GetProperty("plans").GetArrayLength()==0
                            && qHistory.GetProperty("consents").GetArrayLength()==0,
                            "Restricted documents exposed.");

                        await Expect(
                            Send(assignedClient,HttpMethod.Get,qCase+"/staffing"),
                            HttpStatusCode.Forbidden,"Staffing scope bypassed.");

                        Console.WriteLine("M5_COORDINATOR_CASE_SCOPE_PASS");

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,
                                role,scope,"start",approver_id,
                                created_by,created_at)
                            VALUES(
                                'AGY-A','M5-TEST-STAFFING',
                                'DEMO-001','OSC-001','coordinator',
                                'staffing',clock_timestamp(),'OSC-001',
                                'SYNTHETIC-TEST',clock_timestamp());
                            """);

                        var qStaffing = (await QRead(
                            assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("services")
                            .EnumerateArray().ToArray();

                        Check(!qStaffing.Single(s =>
                            s.GetProperty("serviceId").GetString()=="SVC-SPCH-001")
                            .GetProperty("firstVisitConfirmed").GetBoolean()
                            && qStaffing.Single(s =>
                            s.GetProperty("serviceId").GetString()=="SVC-SI-001")
                            .GetProperty("firstVisitConfirmed").GetBoolean(),
                            "Independent first-visit decisions incorrect.");

                        Console.WriteLine(
                            "M5_COORDINATOR_INDEPENDENT_STAFFING_PASS");

                        var speechPlanning = qStaffing.Single(s =>
                            s.GetProperty("serviceId").GetString()
                                == "SVC-SPCH-001")
                            .GetProperty("planning");

                        var specialPlanning = qStaffing.Single(s =>
                            s.GetProperty("serviceId").GetString()
                                == "SVC-SI-001")
                            .GetProperty("planning");

                        Check(speechPlanning
                                .GetProperty("recordedWeeklyVisits")
                                .GetInt32()==2 &&
                            specialPlanning
                                .GetProperty("recordedWeeklyVisits")
                                .GetInt32()==2,
                            "Independent recorded frequencies were lost.");

                        Check(speechPlanning
                                .GetProperty("authorizationId")
                                .GetString()=="AUTH-SPCH-001" &&
                            specialPlanning
                                .GetProperty("authorizationId")
                                .GetString()=="AUTH-SI-001",
                            "Service authority was mixed across services.");

                        foreach (var item in qStaffing)
                        {
                            var planning = item.GetProperty("planning");

                            var allowed = planning
                                .GetProperty("canPrepareStaffing")
                                .GetBoolean();

                            Check(allowed ==
                                (planning.GetProperty("status")
                                    .GetString()=="current"),
                                "Staffing preparation authority inconsistent.");

                            Check(allowed
                                ? planning.GetProperty("currentWeeklyVisits")
                                    .GetInt32()==2
                                : planning.GetProperty("currentWeeklyVisits")
                                    .ValueKind==JsonValueKind.Null,
                                "Unqualified schedule exposed as current.");
                        }

                        var speechCommitment = qStaffing.Single(s =>
                            s.GetProperty("serviceId").GetString()
                                =="SVC-SPCH-001")
                            .GetProperty("tasks")
                            .EnumerateArray().Single(t =>
                                t.GetProperty("id").GetString()
                                    =="TASK-SPCH-FIRST");

                        Check(speechCommitment
                                .GetProperty("status").GetString()=="open" &&
                            speechCommitment
                                .GetProperty("ownerId").GetString()=="OSC-001" &&
                            speechCommitment
                                .GetProperty("dueAt").GetDateTimeOffset()==
                                new DateTimeOffset(
                                    2026,10,27,21,0,0,TimeSpan.Zero),
                            "Original first-visit commitment changed.");

                        Console.WriteLine(
                            "M5_R32A_STAFFING_AUTHORITY_PASS");

                        var qAt = DateTimeOffset.FromUnixTimeSeconds(
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                        var qDue = qAt.AddDays(1);
                        var qContactPath = qCase + "/contacts";
                        const string qContactKey = "M5-SYNTHETIC-CONTACT";
                        var qContact = new {
                            kind = "service_coordination",
                            channel = "live_phone",
                            start = qAt.AddMinutes(-10),
                            end = qAt.AddMinutes(-5),
                            businessEffectiveAt = qAt.AddMinutes(-10),
                            facts = new[] {
                                new {
                                    id = "F-M5",
                                    text = "Coordinator commits to a synthetic follow-up.",
                                    attributedTo = "osc"
                                }
                            },
                            followup = new { factId = "F-M5", dueAt = qDue }
                        };
                        var qEventsBefore = await Count(admin,
                            "SELECT count(*) FROM event");
                        var qTasksBefore = await Count(admin,
                            "SELECT count(*) FROM task");

                        await Expect(QPost(assignedClient,qContactPath,
                            qContact,qContactKey,"new",null),
                            HttpStatusCode.Forbidden,"Missing CSRF accepted.");
                        await Expect(QPost(assignedClient,qContactPath,
                            qContact,qContactKey,"new","forged-csrf"),
                            HttpStatusCode.Forbidden,"Forged CSRF accepted.");
                        await Expect(QPost(assignedClient,qContactPath,
                            qContact,qContactKey,null,qCsrf),
                            (HttpStatusCode)428,"Missing If-Match accepted.");

                        var qOtherCsrf = (await QRead(browser,session))
                            .GetProperty("csrfToken").GetString()!;
                        await Expect(QPost(browser,qContactPath,
                            qContact,"M5-UNASSIGNED","new",qOtherCsrf),
                            HttpStatusCode.Forbidden,"Unassigned write accepted.");

                        Check(await Count(admin,"SELECT count(*) FROM event")
                            == qEventsBefore &&
                            await Count(admin,"SELECT count(*) FROM task")
                            == qTasksBefore,"Rejected writes left effects.");

                        var qCreated = await QWrite(qContactPath,
                            qContact,qContactKey,"new");
                        var qEventId = qCreated.GetProperty("event")
                            .GetProperty("id").GetString()!;
                        var qTaskId = qCreated.GetProperty("derivedTaskId")
                            .GetString()!;

                        Check(qTaskId=="followup-"+qEventId,
                            "Incorrect derived follow-up identity.");

                        Check(await Scalar(admin,"""
                            SELECT count(*) = 1 FROM task
                            WHERE id = @task AND case_id = 'DEMO-001'
                              AND owner_id = 'OSC-001'
                              AND kind = 'coordinator_followup'
                              AND status = 'open' AND due_at = @due
                              AND deadline_basis = @basis
                            """,("task",qTaskId),("due",qDue),
                            ("basis","event_commitment:"+qEventId+":F-M5"))
                            is true,"Follow-up persistence incorrect.");

                        var qContactReplay = await QWrite(qContactPath,
                            qContact,qContactKey,"new");
                        Check(qContactReplay.GetRawText()==qCreated.GetRawText(),
                            "Contact replay response changed.");

                        Check(await Count(admin,"SELECT count(*) FROM event")
                            == qEventsBefore+1 &&
                            await Count(admin,"SELECT count(*) FROM task")
                            == qTasksBefore+1,"Incorrect persisted effects.");

                        Console.WriteLine("M5_COORDINATOR_CONTACT_FOLLOWUP_PASS");

                        var qTaskPath = qCase+"/tasks/"+qTaskId;
                        var qEvidencePath = qTaskPath+"/completion-evidence";
                        var qClosePath = qTaskPath+"/close";

                        await Expect(QPost(assignedClient,qClosePath,
                            new { evidenceEventId = qEventId },
                            "M5-INVALID-EVIDENCE","1",qCsrf),
                            HttpStatusCode.Conflict,
                            "Contact accepted as completion evidence.");

                        await Expect(QPost(assignedClient,qEvidencePath,
                            new { text = "", businessEffectiveAt = qAt },
                            "M5-EMPTY-EVIDENCE","new",qCsrf),
                            HttpStatusCode.BadRequest,
                            "Empty completion evidence accepted.");

                        var qEvidenceBody = new {
                            text = "Synthetic follow-up was completed.",
                            businessEffectiveAt = qAt
                        };

                        var qEvidence = await QWrite(qEvidencePath,
                            qEvidenceBody,"M5-COMPLETION-EVIDENCE","new");

                        var qEvidenceId = qEvidence.GetProperty("event")
                            .GetProperty("id").GetString()!;

                        var qEvidenceReplay = await QWrite(qEvidencePath,
                            qEvidenceBody,"M5-COMPLETION-EVIDENCE","new");

                        Check(qEvidenceReplay.GetRawText()==qEvidence.GetRawText(),
                            "Completion evidence replay changed.");

                        Check(await Count(admin,"SELECT count(*) FROM event")
                            == qEventsBefore+2,"Evidence not persisted once.");

                        Check(await Scalar(admin,"""
                            SELECT count(*) = 1 FROM task
                            WHERE id = @task AND status = 'open'
                              AND closing_evidence_event_id IS NULL
                            """,("task",qTaskId)) is true,
                            "Recording evidence implicitly closed the task.");

                        var qCloseBody = new { evidenceEventId = qEvidenceId };

                        await Expect(QPost(assignedClient,qClosePath,
                            qCloseBody,"M5-STALE-VERSION","2",qCsrf),
                            HttpStatusCode.Conflict,"Stale version accepted.");

                        var qClosed = await QWrite(qClosePath,
                            qCloseBody,"M5-TASK-CLOSURE","1");

                        Check(qClosed.GetProperty("taskId").GetString()==qTaskId
                            && qClosed.GetProperty("status").GetString()=="closed"
                            && qClosed.GetProperty("version").GetInt32()==2,
                            "Incorrect task closure result.");

                        var qCloseReplay = await QWrite(qClosePath,
                            qCloseBody,"M5-TASK-CLOSURE","1");

                        Check(qCloseReplay.GetRawText()==qClosed.GetRawText(),
                            "Task closure replay changed.");

                        Check(await Scalar(admin,"""
                            SELECT count(*) = 1 FROM task
                            WHERE id = @task AND status = 'closed'
                              AND closing_evidence_event_id = @evidence
                            """,("task",qTaskId),("evidence",qEvidenceId))
                            is true,"Task closure not persisted.");

                        var qAfter = await QRead(assignedClient,
                            qCase+"/coordinator");

                        var qHistoryTask = qAfter.GetProperty("history")
                            .GetProperty("tasks").EnumerateArray()
                            .Single(t => t.GetProperty("id").GetString()==qTaskId);

                        Check(qHistoryTask.GetProperty("status").GetString()
                            =="closed","Case history did not reflect closure.");

                        var qChangedContact = qContact with {
                            followup = new { factId = "F-M5", dueAt = qDue.AddDays(1) }
                        };

                        await Expect(QPost(assignedClient,qContactPath,
                            qChangedContact,qContactKey,"new",qCsrf),
                            HttpStatusCode.Conflict,
                            "Altered contact replay accepted.");

                        await Expect(QPost(assignedClient,qEvidencePath,
                            qEvidenceBody with { text = "Altered synthetic evidence." },
                            "M5-COMPLETION-EVIDENCE","new",qCsrf),
                            HttpStatusCode.Conflict,
                            "Altered evidence replay accepted.");

                        await Expect(QPost(assignedClient,qClosePath,
                            new { evidenceEventId = qEventId },
                            "M5-TASK-CLOSURE","1",qCsrf),
                            HttpStatusCode.Conflict,
                            "Altered closure replay accepted.");

                        var qFinalQueue = await QRead(assignedClient,queuePath);
                        var qFinalCases = qFinalQueue.GetProperty("cases")
                            .EnumerateArray().ToArray();
                        var qFinalTasks = qFinalQueue.GetProperty("tasks")
                        .EnumerateArray().ToArray();

                        var qQueueTask = qFinalTasks.Single(t =>
                            t.GetProperty("taskId").GetString()==qTaskId);

                        Check(qQueueTask.GetProperty("status").GetString()=="closed"
                            && qQueueTask.GetProperty("priority").GetString()=="completed",
                            "Completed task not propagated to work queue.");

                        Console.WriteLine("M5_COORDINATOR_TASK_LIFECYCLE_PASS");

                        foreach (var qSpecial in new[] {
                            "TASK-SPCH-FIRST", "TASK-HEALTH"
                        })
                        {
                            await Expect(QPost(assignedClient,
                                qCase+"/tasks/"+qSpecial+"/close",
                                qCloseBody,"M5-SPECIAL-"+qSpecial,"1",qCsrf),
                                HttpStatusCode.Conflict,
                                "Generic evidence closed a specialized task.");

                            Check(await Scalar(admin,"""
                                SELECT count(*) = 1 FROM task
                                WHERE id = @task AND status = 'open'
                                  AND closing_evidence_event_id IS NULL
                                """,("task",qSpecial)) is true,
                                "Rejected specialized closure changed task.");
                        }

                        Check(await Count(admin,"SELECT count(*) FROM event")
                            == qEventsBefore+2 &&
                            await Count(admin,"SELECT count(*) FROM task")
                            == qTasksBefore+1,
                            "Rejected or replayed mutations duplicated effects.");

                        Check(await Scalar(admin,"""
                            SELECT count(*) = 1 FROM audit_event
                            WHERE action = 'derive_followup_task'
                              AND actor_id = 'OSC-001'
                              AND target_id = @task
                            """,("task",qTaskId)) is true,
                            "Follow-up derivation audit missing.");

                        Check(await True(admin,
                            "SELECT eisc_verify_audit_chain()"),
                            "Coordinator operations damaged audit chain.");

                        Console.WriteLine("M5_COORDINATOR_MUTATION_SAFETY_PASS");

                        var ePassword = LocalCredentialCrypto.NewToken();
                        await LocalAccountProvisioner.ProvisionAsync(
                            Connection("postgres",password),Agency,
                            "M5-EVALUATOR","m5-evaluator","evaluator",
                            ePassword,billerSecret,key);

                        using var eClient = CreateApiClient(address,server,null);
                        await SignInQueueAccount(eClient,"m5-evaluator",
                            ePassword,billerSecret);

                        var ePath = qCase+"/evaluation";
                        const string eQueue = "/api/workspace/evaluation/cases";

                        await Expect(Send(anonymous,HttpMethod.Get,ePath),
                            HttpStatusCode.Unauthorized,"Anonymous evaluation access.");
                        await Expect(Send(assignedClient,HttpMethod.Get,ePath),
                            HttpStatusCode.Forbidden,"Coordinator bypassed evaluator role.");
                        await Expect(Send(billerClient,HttpMethod.Get,ePath),
                            HttpStatusCode.Forbidden,"Biller gained evaluation access.");
                        await Expect(Send(eClient,HttpMethod.Get,ePath),
                            HttpStatusCode.Forbidden,"Unassigned evaluation access.");

                        Check((await QRead(eClient,eQueue))
                            .GetProperty("cases").GetArrayLength()==0,
                            "Unassigned evaluator received cases.");

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            VALUES('AGY-A','M5-EVAL-ASSIGN','DEMO-001',
                                'M5-EVALUATOR','evaluator','evaluation',
                                clock_timestamp(),'OSC-001','SYNTHETIC-TEST',
                                clock_timestamp());
                            """);

                        var eCases = (await QRead(eClient,eQueue))
                            .GetProperty("cases").EnumerateArray().ToArray();

                        Check(eCases.Length==1 &&
                            eCases[0].GetProperty("caseId").GetString()=="DEMO-001",
                            "Incorrect evaluator assignment projection.");

                        await Expect(Send(eClient,HttpMethod.Get,
                            "/api/workspace/cases/UNASSIGNED/evaluation"),
                            HttpStatusCode.Forbidden,"Cross-case evaluation access.");

                        await Expect(Send(eClient,HttpMethod.Get,qCase+"/coordinator"),
                            HttpStatusCode.Forbidden,"Evaluator gained coordinator access.");

                        await LocalAccountProvisioner.ProvisionAsync(
                            Connection("postgres",password),Agency,
                            "M5-EVAL-REVIEWER","m5-eval-reviewer","supervisor",
                            LocalCredentialCrypto.NewToken(),billerSecret,key);
                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            VALUES('AGY-A','M5-EVAL-REVIEW-ASSIGN','DEMO-001',
                                'M5-EVAL-REVIEWER','supervisor','documents_review',
                                clock_timestamp(),'OSC-001','SYNTHETIC-TEST',
                                clock_timestamp());
                            """);

                        await Execute(admin,"""
                            INSERT INTO policy_rule(
                                agency_id,id,jurisdiction,activity,
                                source_doc_id,section,effective_from,
                                rule_json,version,created_by,created_at)
                            SELECT
                                'AGY-A','Q43-MDE-POLICY','SYNTHETIC',
                                'mde_packet','SYNTHETIC-NOT-AUTHORITATIVE',
                                'Original demonstration',
                                '2026-01-01'::date,
                                '{"calendar_days":30,
                                  "anchor_is_day_one":true}'::jsonb,
                                1,'SYNTHETIC-TEST',clock_timestamp()
                            WHERE NOT EXISTS (
                                SELECT 1 FROM policy_rule
                                WHERE agency_id='AGY-A'
                                  AND activity='mde_packet'
                                  AND effective_from<='2026-09-01'
                                  AND (effective_to IS NULL
                                    OR effective_to>='2026-09-01')
                            );
                            """);

                        using var evaluationStore=new LocalBlobStore(
                            new Uri("http://127.0.0.1:9000/"),
                            RequiredEnvironment("EISC_M2_BLOB_KEY"),
                            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

                        await evaluationStore.ProvisionBucketsAsync();

                        foreach (var item in new[]
                        {
                            (Id:"01",Kind:"mde_submission_checklist"),
                            (Id:"02",Kind:"mde_signed_evaluation_consent"),
                            (Id:"03",Kind:"mde_eihub_summary"),
                            (Id:"05",Kind:"mde_report"),
                            (Id:"06",Kind:"mde_summary")
                        })
                        {
                            var blobId="Q43-MDE-BLOB-"+item.Id;

                            await RegisterRevenueBlob(
                                admin,evaluationStore,blobId,
                                new {
                                    synthetic=true,
                                    caseId="DEMO-001",
                                    documentKind=item.Kind,
                                    fixtureOnly=true
                                });

                            await Scalar(admin,"""
                                INSERT INTO case_stage_evidence(
                                    agency_id,id,case_id,kind,blob_id,
                                    event_id,reviewer_id,created_by,created_at)
                                VALUES(
                                    'AGY-A',@id,'DEMO-001',@kind,@blob,
                                    NULL,'M5-EVAL-REVIEWER',
                                    'M5-EVAL-REVIEWER',clock_timestamp())
                                RETURNING id
                                """,
                                ("id","Q43-MDE-REG-"+item.Id),
                                ("kind",item.Kind),
                                ("blob",blobId));
                        }

                        var eInitial = await QRead(eClient,ePath);

                        var eItems=eInitial.GetProperty(
                            "packetChecklist").EnumerateArray().ToArray();

                        Check(eItems.Length==6,
                            "Six checklist items required.");

                        Check(eItems.Count(item =>
                            item.GetProperty("status").GetString()
                                =="verified")==4,
                            "Restricted checklist incorrect.");

                        var eRestrictedConsent=eItems.Single(item =>
                            item.GetProperty("id").GetString()=="02");

                        Check(eRestrictedConsent.GetProperty(
                                "status").GetString()=="restricted"
                            && eRestrictedConsent.GetProperty(
                                "sourceBlobIds").GetArrayLength()==0,
                            "Restricted consent metadata leaked.");

                        Check(eInitial.GetProperty("packetDeadline")
                                .GetProperty("due").GetString()=="2026-09-30"
                            && eInitial.GetProperty("packetOverdue").GetBoolean(),
                            "Original referral clock incorrect.");

                        Check(!eInitial.GetProperty(
                                "submissionAuthorized").GetBoolean(),
                            "Checklist incorrectly authorized submission.");
                        var eDecision = eInitial.GetProperty("decision");

                        Check(eDecision.GetProperty("blocked").GetBoolean()
                            && eDecision.GetProperty("reason").GetString()
                                =="missing_signed_health_evidence"
                            && eDecision.GetProperty("followupOwnerId").GetString()
                                =="M5-EVALUATOR",
                            "Missing verified health evidence did not block packet.");

                        var responsibility = eInitial.GetProperty(
                            "responsibility");

                        Check(
                            responsibility.GetProperty("status").GetString()
                                == "resolved"
                            && responsibility.GetProperty("ownerId").GetString()
                                == "M5-EVALUATOR"
                            && !responsibility.GetProperty("hasOpenTask").GetBoolean(),
                            "Eligibility was confused with persisted assignment.");

                        // Existing records remain immutable until the
                        // explicit ownership-transition workflow.
                        Check(eInitial.GetProperty("followups")
                            .EnumerateArray().Any(t =>
                                t.GetProperty("id").GetString() == "TASK-HEALTH"
                                && !t.GetProperty("ownerCurrentlyEligible")
                                    .GetBoolean()),
                            "Legacy ownership was presented as evaluation authority.");

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            SELECT 'AGY-A','M5-R31A-COORD-EVAL',
                                'DEMO-001','OSC-001','coordinator','evaluation',
                                clock_timestamp(),'OSC-001','SYNTHETIC-TEST',
                                clock_timestamp()
                            WHERE NOT EXISTS (
                                SELECT 1 FROM assignment
                                WHERE agency_id='AGY-A'
                                  AND case_id='DEMO-001'
                                  AND agency_user_id='OSC-001'
                                  AND role='coordinator'
                                  AND scope='evaluation'
                                  AND "start"<=clock_timestamp()
                                  AND ("end" IS NULL OR "end">clock_timestamp()))
                            """);

                        var coordinatorDelay = (await QRead(
                            assignedClient,qCase+"/coordinator"))
                            .GetProperty("evaluationDelay");

                        Check(coordinatorDelay.GetProperty("reason").GetString()
                                == "missing_signed_health_evidence"
                            && coordinatorDelay.GetProperty("packetDueDate")
                                .GetString() == "2026-09-30"
                            && coordinatorDelay.EnumerateObject().Count() == 2,
                            "Coordinator delay warning disclosed evidence or changed deadline.");

                        // Ambiguity must remain unresolved; neither
                        // the caller nor the coordinator is a fallback.
                        await LocalAccountProvisioner.ProvisionAsync(
                            Connection("postgres",password),Agency,
                            "M5-R31A-EVAL-SECOND","m5-r31a-eval-second",
                            "evaluator",LocalCredentialCrypto.NewToken(),
                            billerSecret,key);

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            VALUES('AGY-A','M5-R31A-EVAL-SECOND-ASGN',
                                'DEMO-001','M5-R31A-EVAL-SECOND',
                                'evaluator','evaluation',
                                clock_timestamp(),'OSC-001',
                                'SYNTHETIC-TEST',clock_timestamp())
                            """);

                        var ambiguous = await QRead(eClient,ePath);

                        Check(ambiguous.GetProperty("responsibility")
                                .GetProperty("status").GetString() == "ambiguous"
                            && ambiguous.GetProperty("decision")
                                .GetProperty("followupOwnerId").ValueKind
                                    == JsonValueKind.Null
                            && !ambiguous.GetProperty("responsibility")
                                .GetProperty("hasOpenTask").GetBoolean(),
                            "Multiple eligible evaluators selected an implicit owner.");

                        await Execute(admin,"""
                            UPDATE assignment
                            SET "end"=clock_timestamp()
                            WHERE agency_id='AGY-A'
                              AND id='M5-R31A-EVAL-SECOND-ASGN'
                            """);

                        var resolvedAgain = await QRead(eClient,ePath);

                        Check(resolvedAgain.GetProperty("responsibility")
                                .GetProperty("status").GetString() == "resolved"
                            && resolvedAgain.GetProperty("decision")
                                .GetProperty("followupOwnerId").GetString()
                                    == "M5-EVALUATOR",
                            "Expired evaluator assignment remained eligible.");

                        Check(eInitial.GetProperty("verifiedEvidence").GetArrayLength()==0,
                            "Reported facts treated as verified evidence.");

                        Check(eInitial.GetProperty("followups").EnumerateArray().Any(t =>
                            t.GetProperty("id").GetString()=="TASK-HEALTH" &&
                            t.GetProperty("ownerId").GetString()=="OSC-001" &&
                            t.GetProperty("status").GetString()=="open"),
                            "Persisted health follow-up missing or reassigned.");

                        Console.WriteLine("M5_EVALUATION_AUTHORIZATION_PASS");
                        Console.WriteLine("M5_EVALUATION_BLOCKER_PASS");
                        await VerifyM5BrowserJourneyAsync(
                            "evaluation-restricted",origin,
                            "m5-evaluator",ePassword,billerSecret);

                        Check(!eInitial.GetProperty("consentAccess").GetBoolean()
                            && eInitial.GetProperty("consents").GetArrayLength()==0,
                            "Evaluation assignment exposed restricted consent.");

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            VALUES('AGY-A','M5-EVAL-CONSENT','DEMO-001',
                                'M5-EVALUATOR','evaluator','consents',
                                clock_timestamp(),'OSC-001','SYNTHETIC-TEST',
                                clock_timestamp());
                            """);

                        var eScoped = await QRead(eClient,ePath);
                        Check(eScoped.GetProperty("consentAccess").GetBoolean(),
                            "Explicit consent assignment not recognized.");

                        var eConsent = eScoped.GetProperty("consents")
                            .EnumerateArray().Single(c =>
                                c.GetProperty("id").GetString()=="CONSENT-SPCH");

                        Check(eConsent.GetProperty("serviceId").GetString()=="SVC-SPCH-001"
                            && eConsent.GetProperty("purpose").GetString()
                                =="synthetic-service-coordination"
                            && eConsent.GetProperty("evidenceBlobId").GetString()
                                =="BLOB-CONSENT"
                            && eConsent.GetProperty("fields").EnumerateArray()
                                .Any(f => f.GetString()=="service-status"),
                            "Consent purpose, scope or provenance incorrect.");

                        Check(eConsent.GetProperty("currentAuthorityStatus").GetString()=="review_required",
                            "Historical consent was incorrectly presented as current authority.");

                        Check(eScoped.GetProperty("decision")
                            .GetProperty("blocked").GetBoolean(),
                            "Consent scope incorrectly satisfied health evidence.");

                        Check(eScoped.GetProperty("packetChecklist")
                            .EnumerateArray().Count(item =>
                                item.GetProperty("status").GetString()
                                    =="verified")==5,
                            "Five registered packet items expected.");

                        Check(!eScoped.GetProperty(
                            "baseItemsVerified").GetBoolean(),
                            "Missing health evidence did not hold checklist.");

                        Console.WriteLine("M5_EVALUATION_CONSENT_SCOPE_PASS");
                        await VerifyM5BrowserJourneyAsync(
                            "evaluation-scoped",origin,
                            "m5-evaluator",ePassword,billerSecret);

                        var eCsrf = (await QRead(eClient,session))
                            .GetProperty("csrfToken").GetString()!;

                        var eEventCount = await Count(admin,"SELECT count(*) FROM event");
                        var eTaskCount = await Count(admin,"SELECT count(*) FROM task");

                        await Expect(QPost(eClient,qContactPath,qContact,
                            "M5-EVALUATOR-CONTACT","new",eCsrf),
                            HttpStatusCode.Forbidden,
                            "Evaluator acquired coordinator documentation authority.");

                        await Expect(QPost(eClient,qCase+"/tasks/TASK-HEALTH/close",
                            qCloseBody,"M5-EVALUATOR-CLOSE","1",eCsrf),
                            HttpStatusCode.Forbidden,
                            "Evaluator acquired coordinator closure authority.");

                        Check(await Count(admin,"SELECT count(*) FROM event")==eEventCount
                            && await Count(admin,"SELECT count(*) FROM task")==eTaskCount,
                            "Rejected evaluator mutation changed persisted work.");

                        Console.WriteLine("M5_EVALUATION_MUTATION_ISOLATION_PASS");



                        var eFixture = System.Text.Encoding.UTF8.GetBytes(
                            "Disposable fictional M5 health evidence fixture.");
                        var eAddress=await evaluationStore.PutAsync(
                            "originals",eFixture,"text/plain");

                        var eFetched = await evaluationStore
                            .FetchVerifiedAsync(eAddress);

                        Check(eFixture.SequenceEqual(eFetched),
                            "Health source object integrity failed.");

                        var eHash = Convert.ToHexString(
                            System.Security.Cryptography.SHA256.HashData(eFixture))
                            .ToLowerInvariant();

                        await Scalar(admin,"""
                            INSERT INTO blob(agency_id,id,bucket,hash,
                                length_bytes,content_type,created_by,created_at)
                            VALUES('AGY-A','M5-HEALTH-FIXTURE','originals',
                                @hash,@length,'text/plain','SYNTHETIC-TEST',
                                clock_timestamp()) RETURNING id
                            """,("hash",eHash),("length",eFixture.Length));

                        var eUnverified = await QRead(eClient,ePath);
                        Check(eUnverified.GetProperty("decision")
                            .GetProperty("blocked").GetBoolean(),
                            "Unregistered source incorrectly satisfied blocker.");

                        var assignmentRepository =
                            new EI.Data.ScopedEventRepository(
                                Connection("eisc_m2_probe",password),
                                Agency);

                        var evaluatorIdentity =
                            new EI.Data.RepositoryIdentity(
                                Agency,"M5-EVALUATOR","evaluation");

                        const string evalRecoveryPath =
                            "/api/workspace/recovery";

                        var hasEvaluationBrowser =
                            Environment.GetEnvironmentVariable(
                                "EISC_M5_BROWSER_EXCHANGE") is not null;

                        // Canonical persistence CI runs without a browser.
                        // Exercise the same protected mutation boundary.
                        // Browser qualification must still create its
                        // own receipt through the real operator action.
                        if (!hasEvaluationBrowser)
                        {
                            const string httpClaimKey =
                                "M5-R31-HTTP-CLAIM";

                            await Expect(QPost(
                                eClient,evalRecoveryPath+"/prepare",
                                new {
                                    path=ePath+"/claim",
                                    payload=new object()
                                },httpClaimKey,"0",eCsrf),
                                HttpStatusCode.OK,
                                "HTTP evaluation claim preparation failed.");

                            await Expect(QPost(
                                eClient,evalRecoveryPath+"/execute",
                                new object(),httpClaimKey,"0",eCsrf),
                                HttpStatusCode.OK,
                                "HTTP evaluation claim execution failed.");
                        }

                        var pendingAssignment =
                            (await QRead(eClient,evalRecoveryPath))
                            .GetProperty("pending");

                        Check(pendingAssignment.ValueKind==
                                JsonValueKind.Object &&
                            pendingAssignment.GetProperty("state")
                                .GetString()=="confirmed" &&
                            pendingAssignment.GetProperty("path")
                                .GetString()==ePath+"/claim" &&
                            pendingAssignment.GetProperty(
                                "expectedVersion").GetString()=="0",
                            "Browser responsibility recovery was not retained.");

                        var assignmentKey = pendingAssignment
                            .GetProperty("requestKey").GetString()!;

                        var assignmentCommand =
                            new EI.Data.EvaluationAssignmentCommand(
                                "DEMO-001",assignmentKey,0);

                        // The browser already performed the mutation.
                        // Repository execution must return its receipt,
                        // not create a second assignment.

                        var claimed = await assignmentRepository
                            .ClaimEvaluationFollowupAsync(
                                evaluatorIdentity,assignmentCommand);

                        Check(claimed.Version==1 &&
                            claimed.OwnerId=="M5-EVALUATOR" &&
                            claimed.LegacyTaskId=="TASK-HEALTH" &&
                            claimed.PacketDueDate==
                                new DateOnly(2026,9,30),
                            "Persistent evaluation responsibility incorrect.");

                        var reopenedAssignmentRepository =
                            new EI.Data.ScopedEventRepository(
                                Connection("eisc_m2_probe",password),
                                Agency);

                        var replayedAssignment =
                            await reopenedAssignmentRepository
                                .ClaimEvaluationFollowupAsync(
                                    evaluatorIdentity,assignmentCommand);

                        Check(replayedAssignment==claimed,
                            "Assignment replay changed the receipt.");

                        using (var acknowledged = await QPost(
                            eClient,evalRecoveryPath+"/acknowledge",
                            new object(),assignmentKey,"0",eCsrf))
                        {
                            Check(acknowledged.IsSuccessStatusCode,
                                "Evaluation recovery acknowledgement failed.");
                        }

                        Check((await QRead(eClient,evalRecoveryPath))
                                .GetProperty("pending").ValueKind==
                                JsonValueKind.Null,
                            "Acknowledged evaluation recovery remained pending.");

                        await Expect(QPost(
                            eClient,evalRecoveryPath+"/prepare",
                            new {
                                path=qContactPath,
                                payload=qContact
                            },"M5-R31B2-DENY-CONTACT","new",eCsrf),
                            HttpStatusCode.Forbidden,
                            "Evaluator acquired coordinator recovery authority.");

                        await Expect(QPost(
                            assignedClient,evalRecoveryPath+"/prepare",
                            new {
                                path=ePath+"/claim",
                                payload=new object()
                            },"M5-R31B2-DENY-COORD","0",qCsrf),
                            HttpStatusCode.Forbidden,
                            "Coordinator acquired evaluator recovery authority.");

                        await Expect(QPost(
                            eClient,evalRecoveryPath+"/prepare",
                            new {
                                path="/api/workspace/cases/UNASSIGNED/evaluation/claim",
                                payload=new object()
                            },"M5-R31B2-DENY-CASE","0",eCsrf),
                            HttpStatusCode.Forbidden,
                            "Cross-case evaluation recovery accepted.");

                        await Expect(QPost(
                            eClient,evalRecoveryPath+"/prepare",
                            new {
                                path=ePath+"/claim",
                                payload=new { ownerId="OSC-001" }
                            },"M5-R31B2-DENY-OWNER","0",eCsrf),
                            HttpStatusCode.BadRequest,
                            "Client-selected evaluation owner accepted.");

                        await Expect(QPost(
                            eClient,evalRecoveryPath+"/prepare",
                            new {
                                path=ePath+"/claim",
                                payload=new object()
                            },"M5-R31B2-DENY-CSRF","0",null),
                            HttpStatusCode.Forbidden,
                            "Evaluation recovery CSRF bypass.");

                        Check((await QRead(eClient,evalRecoveryPath))
                                .GetProperty("pending").ValueKind==
                                JsonValueKind.Null,
                            "Rejected recovery created pending work.");

                        Console.WriteLine(
                            "M5_R31B2_HTTP_RESPONSIBILITY_PASS");

                        if (hasEvaluationBrowser)
                            Console.WriteLine(
                                "M5_R31B2_BROWSER_RESPONSIBILITY_PASS");

                        var missingCompletionRejected = false;

                        try
                        {
                            await assignmentRepository
                                .CompleteEvaluationFollowupAsync(
                                    evaluatorIdentity,
                                    new EI.Data.EvaluationCompletionCommand(
                                        "DEMO-001",
                                        "M5-R31C1-UNVERIFIED",
                                        1,"M5-HEALTH-FIXTURE"));
                        }
                        catch (InvalidOperationException)
                        {
                            missingCompletionRejected = true;
                        }

                        Check(missingCompletionRejected,
                            "Unverified source completed responsibility.");

                        Check(await Scalar(admin,"""
                            SELECT count(*)=0
                            FROM evaluation_followup_completion
                            WHERE agency_id='AGY-A'
                            """) is true,
                            "Rejected completion persisted a receipt.");

                        var claimProjection =
                            (await QRead(eClient,ePath))
                            .GetProperty("responsibility");

                        Check(claimProjection
                                .GetProperty("assignmentVersion")
                                .GetInt32()==1
                            && claimProjection
                                .GetProperty("persistedOwnerId")
                                .GetString()=="M5-EVALUATOR"
                            && claimProjection
                                .GetProperty("hasOpenTask")
                                .GetBoolean(),
                            "Persistent assignment readback failed.");

                        var staleRejected = false;

                        try
                        {
                            await assignmentRepository
                                .ClaimEvaluationFollowupAsync(
                                    evaluatorIdentity,
                                    assignmentCommand with
                                    {
                                        IdempotencyKey =
                                            "m5-r31b1-stale"
                                    });
                        }
                        catch (InvalidOperationException)
                        {
                            staleRejected = true;
                        }

                        Check(staleRejected,
                            "Stale responsibility version accepted.");

                        var conflictRejected = false;

                        try
                        {
                            await assignmentRepository
                                .ClaimEvaluationFollowupAsync(
                                    evaluatorIdentity,
                                    assignmentCommand with
                                    {
                                        ExpectedVersion=1
                                    });
                        }
                        catch (InvalidOperationException)
                        {
                            conflictRejected = true;
                        }

                        Check(conflictRejected,
                            "Changed request reused assignment identity.");

                        var unauthorizedRejected = false;

                        try
                        {
                            await assignmentRepository
                                .ClaimEvaluationFollowupAsync(
                                    new EI.Data.RepositoryIdentity(
                                        Agency,"OSC-001","evaluation"),
                                    assignmentCommand);
                        }
                        catch (UnauthorizedAccessException)
                        {
                            unauthorizedRejected = true;
                        }

                        Check(unauthorizedRejected,
                            "Coordinator gained evaluator ownership.");

                        Check(await Scalar(admin,"""
                            SELECT count(*)=1
                            FROM evaluation_followup_assignment
                            WHERE agency_id='AGY-A'
                              AND case_id='DEMO-001'
                            """) is true,
                            "Duplicate responsibility records persisted.");

                        Check(await Scalar(admin,"""
                            SELECT count(*)=1
                            FROM task
                            WHERE id='TASK-HEALTH'
                              AND owner_id='OSC-001'
                              AND status='open'
                              AND due_at=
                                  '2026-10-27T21:00:00Z'::timestamptz
                            """) is true,
                            "Original task history or deadline changed.");

                        Check(await Scalar(admin,"""
                            SELECT NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_assignment',
                                'UPDATE')
                              AND NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_assignment',
                                'DELETE')
                              AND NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_assignment',
                                'TRUNCATE')
                            """) is true,
                            "Responsibility history is mutable by runtime.");

                        Console.WriteLine(
                            "M5_R31B1_DURABLE_RESPONSIBILITY_PASS");

                        await Execute(admin,"""


                            INSERT INTO case_stage_evidence(
                                agency_id,id,case_id,kind,blob_id,event_id,
                                reviewer_id,created_by,created_at)
                            VALUES('AGY-A','M5-HEALTH-VERIFIED','DEMO-001',
                                'signed_health_evidence','M5-HEALTH-FIXTURE',NULL,
                                'M5-EVAL-REVIEWER','M5-EVAL-REVIEWER',
                                clock_timestamp());
                            """);

                        var eVerified = await QRead(eClient,ePath);

                        Check(!eVerified.GetProperty("decision")
                            .GetProperty("blocked").GetBoolean(),
                            "Independent verified evidence not recognized.");

                        Check(eVerified.GetProperty("verifiedEvidence")
                            .EnumerateArray().Any(v =>
                                v.GetProperty("sourceBlobId").GetString()
                                    =="M5-HEALTH-FIXTURE"),
                            "Verified source provenance missing.");

                        Check(await Scalar(admin,"""
                            SELECT count(*) = 1 FROM task
                            WHERE id='TASK-HEALTH' AND status='open'
                              AND owner_id='OSC-001'
                            """) is true,
                            "Verification implicitly closed or reassigned follow-up.");

                        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),
                            "Evaluation operations damaged audit chain.");

                        Check(eVerified.GetProperty(
                                "baseItemsVerified").GetBoolean()
                            && eVerified.GetProperty("packetChecklist")
                                .EnumerateArray().All(item =>
                                    item.GetProperty("status").GetString()
                                        =="verified"),
                            "Completed checklist not recognized.");

                        Check(eVerified.GetProperty("packetReviewRequired")
                                .GetBoolean()
                            && !eVerified.GetProperty("submissionAuthorized")
                                .GetBoolean(),
                            "Verification implied submission permission.");

                        Check(eVerified.GetProperty("packetDeadline")
                                .GetProperty("due").GetString()=="2026-09-30",
                            "Evidence verification reset referral clock.");

                        Check((await QRead(
                                assignedClient,qCase+"/coordinator"))
                                .GetProperty("evaluationDelay").ValueKind
                                    == JsonValueKind.Null,
                            "Verified health evidence did not clear the delay warning.");

                        var verifiedResponsibility =
                            eVerified.GetProperty("responsibility");

                        Check(verifiedResponsibility
                                .GetProperty("status").GetString()
                                    == "not_required" &&
                            verifiedResponsibility
                                .GetProperty("hasOpenTask").GetBoolean() &&
                            !verifiedResponsibility
                                .GetProperty("canClaim").GetBoolean(),
                            "Evidence verification implicitly disposed of responsibility.");

                        Console.WriteLine("M5_R31A_RESPONSIBILITY_PASS");
                        Console.WriteLine("M5_EVALUATION_VERIFIED_EVIDENCE_PASS");
                        Console.WriteLine("M5_MDE_CHECKLIST_PERSISTED_PASS");

                        await VerifyM5BrowserJourneyAsync(
                            "evaluation-verified",origin,
                            "m5-evaluator",ePassword,billerSecret);

                        if (!hasEvaluationBrowser)
                        {
                            const string httpCompleteKey =
                                "M5-R31-HTTP-COMPLETE";

                            await Expect(QPost(
                                eClient,evalRecoveryPath+"/prepare",
                                new {
                                    path=ePath+"/complete",
                                    payload=new {
                                        sourceBlobId="M5-HEALTH-FIXTURE"
                                    }
                                },httpCompleteKey,"1",eCsrf),
                                HttpStatusCode.OK,
                                "HTTP evaluation completion preparation failed.");

                            await Expect(QPost(
                                eClient,evalRecoveryPath+"/execute",
                                new object(),httpCompleteKey,"1",eCsrf),
                                HttpStatusCode.OK,
                                "HTTP evaluation completion execution failed.");

                            var settledCompletion =
                                (await QRead(eClient,evalRecoveryPath))
                                    .GetProperty("pending");

                            Check(settledCompletion
                                    .GetProperty("state").GetString()
                                        =="confirmed",
                                "HTTP evaluation completion did not settle.");

                            await Expect(QPost(
                                eClient,evalRecoveryPath+"/acknowledge",
                                new object(),httpCompleteKey,"1",eCsrf),
                                HttpStatusCode.NoContent,
                                "HTTP completion acknowledgement failed.");
                        }

                        var completedEvaluation =
                            await QRead(eClient,ePath);

                        var completedResponsibility =
                            completedEvaluation.GetProperty("responsibility");

                        var completionReceipt =
                            completedResponsibility.GetProperty("completion");

                        Check(!completedResponsibility
                                .GetProperty("hasOpenTask").GetBoolean()
                            && completionReceipt.GetProperty("ownerId")
                                .GetString()=="M5-EVALUATOR"
                            && completionReceipt.GetProperty("sourceBlobId")
                                .GetString()=="M5-HEALTH-FIXTURE"
                            && !completedEvaluation
                                .GetProperty("submissionAuthorized")
                                .GetBoolean(),
                            "Explicit evaluation completion was not retained.");

                        Check(await Scalar(admin,"""
                            SELECT count(*)=1
                            FROM evaluation_followup_completion c
                            JOIN evaluation_followup_assignment a
                              ON a.agency_id=c.agency_id
                             AND a.id=c.assignment_id
                            WHERE a.agency_id='AGY-A'
                              AND a.case_id='DEMO-001'
                              AND a.owner_id='M5-EVALUATOR'
                              AND c.source_blob_id='M5-HEALTH-FIXTURE'
                            """) is true,
                            "Missing or duplicate completion receipts.");

                        Check(await Scalar(admin,"""
                            SELECT count(*)=1
                            FROM task
                            WHERE agency_id='AGY-A'
                              AND id='TASK-HEALTH'
                              AND owner_id='OSC-001'
                              AND status='open'
                              AND due_at=
                                '2026-10-27T21:00:00Z'::timestamptz
                            """) is true,
                            "Evaluator completion rewrote coordinator history.");

                        Check(await Scalar(admin,"""
                            SELECT NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_completion',
                                'UPDATE')
                              AND NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_completion',
                                'DELETE')
                              AND NOT has_table_privilege(
                                'eisc_runtime',
                                'evaluation_followup_completion',
                                'TRUNCATE')
                            """) is true,
                            "Completion history is mutable by runtime.");

                        Check(await True(admin,
                            "SELECT eisc_verify_audit_chain()"),
                            "Evaluation completion damaged audit history.");

                        Console.WriteLine(
                            "M5_R31C1_EXPLICIT_COMPLETION_PASS");

                        await VerifyBlobsAsync(admin);

                        const string bQueue = "/api/workspace/billing/lines";
                        const string bOriginal = bQueue+"/M3-ORIGINAL";

                        var bCsrf = (await QRead(billerClient,session))
                            .GetProperty("csrfToken").GetString()!;

                        await VerifyRevenueAsync(admin,password,async command =>
                        {
                            await Expect(Send(anonymous,HttpMethod.Get,bOriginal),
                                HttpStatusCode.Unauthorized,"Anonymous billing access.");

                            await Expect(Send(assignedClient,HttpMethod.Get,bOriginal),
                                HttpStatusCode.Forbidden,"Coordinator billing access.");

                            await Expect(Send(billerClient,HttpMethod.Get,bOriginal),
                                HttpStatusCode.Forbidden,"Unassigned billing access.");

                            Check((await QRead(billerClient,bQueue))
                                .GetProperty("lines").GetArrayLength()==0,
                                "Unassigned biller received financial lines.");

                            await Execute(admin,"""
                                INSERT INTO assignment(
                                    agency_id,id,case_id,agency_user_id,
                                    role,scope,"start",approver_id,
                                    created_by,created_at)
                                VALUES('AGY-A','M5-BILLING-ASSIGN',
                                    'M3-CASE','M5-QUEUE-BILLER',
                                    'biller','billing',clock_timestamp(),
                                    'M3-REVIEWER','SYNTHETIC-TEST',
                                    clock_timestamp());
                                """);

                            var lines = (await QRead(billerClient,bQueue))
                                .GetProperty("lines").EnumerateArray().ToArray();

                            Check(lines.Length==1 &&
                                lines[0].GetProperty("lineId").GetString()=="M3-ORIGINAL",
                                "Incorrect billing queue projection.");

                            await Expect(Send(billerClient,HttpMethod.Get,
                                bQueue+"/UNASSIGNED"),
                                HttpStatusCode.Forbidden,"Unknown billing line disclosed.");

                            Console.WriteLine("M5_BILLING_AUTHORIZATION_PASS");

                            var detail = await QRead(billerClient,bOriginal);
                            var original = detail.GetProperty("line");

                            Check(original.GetProperty("countedMinutes").GetDecimal()==16m &&
                                original.GetProperty("units").GetInt32()==2 &&
                                original.GetProperty("amount").GetDecimal()==38.18m &&
                                detail.GetProperty("policyId").GetString()=="SYNTHETIC-SC-BILLING" &&
                                detail.GetProperty("rateId").GetString()=="SYNTHETIC-RATE-V1" &&
                                detail.GetProperty("trace").GetArrayLength()==5,
                                "T04 authoritative browser projection incorrect.");

                            Console.WriteLine("M5_BILLING_T04_PROJECTION_PASS");

                            Check(detail.GetProperty("registeredEvidence")
                                .EnumerateArray().Any(e =>
                                    e.GetProperty("id").GetString()==command.EvidenceId &&
                                    e.GetProperty("kind").GetString()=="correction"),
                                "Registered correction evidence missing.");

                            var body = new {
                                evidenceId=command.EvidenceId,
                                newLineId=command.NewLineId
                            };

                            var version = command.ExpectedRevision.ToString(
                                System.Globalization.CultureInfo.InvariantCulture);

                            await Expect(QPost(billerClient,bOriginal+"/correct",
                                body,"M5-NO-CSRF",version,null),
                                HttpStatusCode.Forbidden,"Missing billing CSRF accepted.");

                            await Expect(QPost(billerClient,bOriginal+"/correct",
                                body,"M5-NO-VERSION",null,bCsrf),
                                (HttpStatusCode)428,"Missing billing revision accepted.");

                            await Expect(QPost(billerClient,bOriginal+"/correct",
                                body,"M5-STALE-REVISION","1",bCsrf),
                                HttpStatusCode.Conflict,"Stale billing revision accepted.");

                            await Expect(QPost(billerClient,bOriginal+"/correct",
                                body with { evidenceId="UNVERIFIED" },
                                "M5-INVALID-EVIDENCE",version,bCsrf),
                                HttpStatusCode.Conflict,"Unverified correction accepted.");

                            await Expect(QPost(billerClient,bOriginal+"/submit",
                                body,"M5-FORBIDDEN-SUBMIT",version,bCsrf),
                                HttpStatusCode.BadRequest,"Browser submission enabled.");

                            var before = await Count(admin,
                                "SELECT count(*) FROM revenue_line");

                            using var first = await QPost(
                                billerClient,bOriginal+"/correct",body,
                                command.IdempotencyKey,version,bCsrf);

                            Check(first.StatusCode==HttpStatusCode.OK,
                                "Browser correction failed: "+first.StatusCode);

                            var raw = await first.Content.ReadAsStringAsync();

                            using var replay = await QPost(
                                billerClient,bOriginal+"/correct",body,
                                command.IdempotencyKey,version,bCsrf);

                            Check(replay.StatusCode==HttpStatusCode.OK &&
                                await replay.Content.ReadAsStringAsync()==raw,
                                "Correction replay response changed.");

                            await Expect(QPost(billerClient,bOriginal+"/correct",
                                body with { newLineId="M5-CONFLICTING-LINE" },
                                command.IdempotencyKey,version,bCsrf),
                                HttpStatusCode.Conflict,"Conflicting correction replay accepted.");

                            Check(await Count(admin,"SELECT count(*) FROM revenue_line")
                                ==before+1,"Correction replay created duplicate lines.");

                            var corrected = (await QRead(billerClient,
                                bQueue+"/"+command.NewLineId)).GetProperty("line");

                            var retained = (await QRead(billerClient,bOriginal))
                                .GetProperty("line");

                            Check(corrected.GetProperty("state").GetString()=="CorrectionReview" &&
                                corrected.GetProperty("previousLineId").GetString()=="M3-ORIGINAL" &&
                                corrected.GetProperty("correctedAmount").GetDecimal()==19.09m &&
                                corrected.GetProperty("originalPaidAmount").GetDecimal()==38.18m &&
                                corrected.GetProperty("paidDifference").GetDecimal()==19.09m &&
                                retained.GetProperty("paidAmount").GetDecimal()==38.18m &&
                                retained.GetProperty("revision").GetInt32()==command.ExpectedRevision,
                                "T06 immutable correction lineage violated.");

                            Console.WriteLine("M5_BILLING_T06_CORRECTION_PASS");
                            Console.WriteLine("M5_BILLING_T09_REPLAY_PASS");

                            return JsonSerializer.Deserialize<EI.Data.RevenueResult>(
                                raw,new JsonSerializerOptions(JsonSerializerDefaults.Web))
                                ?? throw new InvalidOperationException(
                                    "Missing correction result.");
                        },"M5-QUEUE-BILLER");

                        var bHeld = (await QRead(billerClient,
                            bQueue+"/M3-BALANCE-LINE")).GetProperty("line");

                        Check(bHeld.GetProperty("state").GetString()=="Held" &&
                            bHeld.GetProperty("holdReasons").EnumerateArray().Any(
                                reason => reason.GetString()=="authorization_balance_insufficient"),
                            "T05 financial hold not preserved.");

                        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),
                            "Billing workspace audit integrity failed.");

                        Console.WriteLine("M5_BILLING_T05_HOLD_PASS");
                        await VerifyM5BrowserJourneyAsync(
                            "billing",origin,
                            "m5-queue-biller",billerPassword,billerSecret);

                        await VerifyM5BrowserFinancialAsync(
                            admin,password,origin,
                            billerPassword,billerSecret);

                        var dPath = qCase+"/ai/status";
                        var dDeepLink = qCase+"/ai/drafts/NONEXISTENT";

                        await Expect(Send(anonymous,HttpMethod.Get,dPath),
                            HttpStatusCode.Unauthorized,"Anonymous drafting access.");

                        await Expect(Send(browser,HttpMethod.Get,dPath),
                            HttpStatusCode.Forbidden,"Unassigned drafting access.");

                        await Expect(Send(billerClient,HttpMethod.Get,dPath),
                            HttpStatusCode.Forbidden,"Biller drafting access.");

                        await Expect(Send(eClient,HttpMethod.Get,dPath),
                            HttpStatusCode.Forbidden,"Evaluator drafting access.");

                        await Expect(Send(assignedClient,HttpMethod.Get,
                            "/api/workspace/cases/UNASSIGNED/ai/drafts/NONEXISTENT"),
                            HttpStatusCode.Forbidden,"Cross-case drafting access.");

                        Console.WriteLine("M5_DRAFTING_AUTHORIZATION_PASS");

                        var dJobs = await Count(admin,"SELECT count(*) FROM workflow_job");
                        var dAttempts = await Count(admin,"SELECT count(*) FROM workflow_attempt");
                        var dResults = await Count(admin,"SELECT count(*) FROM workflow_result");
                        var dEvents = await Count(admin,"SELECT count(*) FROM event");
                        var dTasks = await Count(admin,"SELECT count(*) FROM task");

                        foreach (var dRoute in new[] { dPath,dDeepLink })
                        {
                            var d = await QRead(assignedClient,dRoute);

                            Check(d.GetProperty("caseId").GetString()=="DEMO-001" &&
                                !d.GetProperty("aiEnabled").GetBoolean() &&
                                !d.GetProperty("draftAvailable").GetBoolean() &&
                                d.GetProperty("reason").GetString()=="ai_disabled" &&
                                d.EnumerateObject().Count()==5,
                                "AI-OFF projection exposed or invented drafting content.");
                        }

                        using var dWrite = await QPost(
                            assignedClient,dDeepLink+"/decision",
                            new { decision="accept" },
                            "M5-DRAFT-DENIED","1",qCsrf);

                        Check(!dWrite.IsSuccessStatusCode,
                            "Draft decision accepted while AI disabled.");

                        Check(await Count(admin,"SELECT count(*) FROM workflow_job")==dJobs &&
                            await Count(admin,"SELECT count(*) FROM workflow_attempt")==dAttempts &&
                            await Count(admin,"SELECT count(*) FROM workflow_result")==dResults &&
                            await Count(admin,"SELECT count(*) FROM event")==dEvents &&
                            await Count(admin,"SELECT count(*) FROM task")==dTasks,
                            "Disabled draft review created workflow or clinical work.");

                        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),
                            "Draft availability audit integrity failed.");

                        Console.WriteLine("M5_DRAFTING_DISABLED_NO_WORK_PASS");

                        const string rPath = "/api/workspace/recovery";

                        async Task<JsonElement> RState(HttpClient client) =>
                            (await QRead(client,rPath)).GetProperty("pending");

                        Check((await RState(assignedClient)).ValueKind==
                            JsonValueKind.Null,"Unexpected pending recovery.");

                        await Expect(Send(anonymous,HttpMethod.Get,rPath),
                            HttpStatusCode.Unauthorized,"Anonymous recovery access.");

                        Check((await RState(eClient)).ValueKind==
                            JsonValueKind.Null,
                            "Evaluator recovery state did not clear.");

                        var rBody = new {
                            path=qContactPath,
                            payload=qContact
                        };

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            rBody,qContactKey,"new",null),
                            HttpStatusCode.Forbidden,"Recovery CSRF bypass.");

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            rBody,qContactKey,null,qCsrf),
                            (HttpStatusCode)428,"Recovery version bypass.");

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            new {
                                path="/api/workspace/cases/UNASSIGNED/contacts",
                                payload=qContact
                            },"M5-RECOVERY-UNASSIGNED","new",qCsrf),
                            HttpStatusCode.Forbidden,"Cross-case recovery accepted.");

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            new { path="/api/auth/logout",payload=qContact },
                            "M5-RECOVERY-FORBIDDEN","new",qCsrf),
                            HttpStatusCode.BadRequest,"Unsupported recovery target.");

                        var rEvents = await Count(admin,"SELECT count(*) FROM event");
                        var rTasks = await Count(admin,"SELECT count(*) FROM task");

                        var rPrepared = (await QWrite(
                            rPath+"/prepare",rBody,qContactKey,"new"))
                            .GetProperty("pending");

                        Check(rPrepared.GetProperty("state").GetString()=="prepared" &&
                            rPrepared.GetProperty("attempts").GetInt32()==0 &&
                            rPrepared.GetProperty("requestKey").GetString()==qContactKey &&
                            !rPrepared.TryGetProperty("payload",out _),
                            "Invalid recovery preparation projection.");

                        Check(await Count(admin,"SELECT count(*) FROM event")==rEvents &&
                            await Count(admin,"SELECT count(*) FROM task")==rTasks,
                            "Preparation executed business work.");

                        Check((await RState(billerClient)).ValueKind==
                            JsonValueKind.Null,"Another actor's pending request disclosed.");

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            rBody,"M5-REPLACEMENT","new",qCsrf),
                            HttpStatusCode.Conflict,"Replacement preparation accepted.");

                        await Expect(QPost(assignedClient,rPath+"/prepare",
                            new { path=qContactPath,payload=qChangedContact },
                            qContactKey,"new",qCsrf),
                            HttpStatusCode.Conflict,"Frozen recovery payload changed.");

                        await Expect(QPost(assignedClient,qContactPath,
                            qContact,"M5-DIRECT-BYPASS","new",qCsrf),
                            HttpStatusCode.Conflict,"Direct write bypassed recovery.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),qContactKey,"new",qCsrf),
                            HttpStatusCode.Conflict,"Unresolved recovery cleared.");

                        Console.WriteLine("M5_RECOVERY_ISOLATION_PASS");
                        Console.WriteLine("M5_RECOVERY_IMMUTABILITY_PASS");

                        // Synthetic interruption at the durable attempt
                        // boundary. The original contact receipt already
                        // exists from the qualified coordinator scenario.
                        var rRepo = new EI.Data.ScopedEventRepository(
                            Connection("eisc_m2_probe",password),Agency);

                        var rIdentity = new EI.Data.RepositoryIdentity(
                            Agency,"OSC-001","mutation_recovery");

                        await rRepo.BeginRecoveryAsync(rIdentity,qContactKey);

                        var rReopened = new EI.Data.ScopedEventRepository(
                            Connection("eisc_m2_probe",password),Agency);

                        var rRetained = await rReopened.ReadRecoveryAsync(rIdentity);

                        Check(rRetained is not null &&
                            rRetained.State=="attempted" &&
                            rRetained.Attempts==1 &&
                            rRetained.RequestKey==qContactKey,
                            "Recovery lost across repository recreation.");

                        var rReplay = await QWrite(rPath+"/execute",
                            new object(),qContactKey,"new");

                        Check(rReplay.GetProperty("event").GetProperty("id")
                            .GetString()==qEventId &&
                            await Count(admin,"SELECT count(*) FROM event")==rEvents &&
                            await Count(admin,"SELECT count(*) FROM task")==rTasks,
                            "Interrupted contact replay duplicated business work.");

                        var rConfirmed = await RState(assignedClient);

                        Check(rConfirmed.GetProperty("state").GetString()=="confirmed" &&
                            rConfirmed.GetProperty("attempts").GetInt32()==2,
                            "Replayed request was not settled.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),qContactKey,"new",qCsrf),
                            HttpStatusCode.NoContent,"Confirmed recovery not cleared.");

                        Check((await RState(assignedClient)).ValueKind==
                            JsonValueKind.Null,"Acknowledgement not persisted.");

                        // Replay an already committed task closure.
                        await QWrite(rPath+"/prepare",new {
                            path=qClosePath,payload=qCloseBody
                        },"M5-TASK-CLOSURE","1");

                        var rClosure = await QWrite(rPath+"/execute",
                            new object(),"M5-TASK-CLOSURE","1");

                        Check(rClosure.GetProperty("taskId").GetString()==qTaskId &&
                            rClosure.GetProperty("status").GetString()=="closed",
                            "Task recovery did not reproduce committed closure.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),"M5-TASK-CLOSURE","1",qCsrf),
                            HttpStatusCode.NoContent,"Closure acknowledgement failed.");

                        // Replay the original paid-line correction using
                        // the original authenticated biller's receipt.
                        var rBillingVersion = (await QRead(billerClient,bOriginal))
                            .GetProperty("line").GetProperty("revision")
                            .GetInt32().ToString(
                                System.Globalization.CultureInfo.InvariantCulture);

                        var rRevenueCount = await Count(admin,
                            "SELECT count(*) FROM revenue_line");

                        await Expect(QPost(billerClient,rPath+"/prepare",
                            new {
                                path=bOriginal+"/correct",
                                payload=new {
                                    evidenceId="M3-SIGNED-CORRECTION",
                                    newLineId="M3-CORRECTION"
                                }
                            },"M3-CORRECT-KEY",rBillingVersion,bCsrf),
                            HttpStatusCode.OK,"Billing recovery preparation failed.");

                        await Expect(QPost(billerClient,rPath+"/execute",
                            new object(),"M3-CORRECT-KEY",rBillingVersion,bCsrf),
                            HttpStatusCode.OK,"Billing correction recovery failed.");

                        Check(await Count(admin,"SELECT count(*) FROM revenue_line")
                            ==rRevenueCount,"Recovery duplicated a financial correction.");

                        Check((await RState(billerClient))
                            .GetProperty("state").GetString()=="confirmed",
                            "Billing recovery not settled.");

                        await Expect(QPost(billerClient,rPath+"/acknowledge",
                            new object(),"M3-CORRECT-KEY",rBillingVersion,bCsrf),
                            HttpStatusCode.NoContent,"Billing acknowledgement failed.");

                        Console.WriteLine("M5_RECOVERY_DURABLE_REPLAY_PASS");

                        // Qualify a new operation with concurrent execution.
                        const string rFreshKey = "M5-RECOVERY-FRESH";
                        var rFresh = new {
                            kind="written_update",
                            channel="written_update",
                            businessEffectiveAt=DateTimeOffset.UtcNow.AddMinutes(-1),
                            facts=new[] {
                                new {
                                    id="F-RECOVERY",
                                    text="Synthetic recovery qualification.",
                                    attributedTo="osc"
                                }
                            }
                        };

                        await QWrite(rPath+"/prepare",new {
                            path=qContactPath,payload=rFresh
                        },rFreshKey,"new");

                        var rBefore = await Count(admin,"SELECT count(*) FROM event");

                        var rConcurrent = await Task.WhenAll(
                            QPost(assignedClient,rPath+"/execute",
                                new object(),rFreshKey,"new",qCsrf),
                            QPost(assignedClient,rPath+"/execute",
                                new object(),rFreshKey,"new",qCsrf));

                        try
                        {
                            Check(rConcurrent.Count(x =>
                                x.StatusCode==HttpStatusCode.OK)==1 &&
                                rConcurrent.Count(x =>
                                x.StatusCode==HttpStatusCode.Conflict)==1,
                                "Concurrent recovery responses were inconsistent.");
                        }
                        finally
                        {
                            foreach (var response in rConcurrent)
                                response.Dispose();
                        }

                        Check(await Count(admin,"SELECT count(*) FROM event")
                            ==rBefore+1,"Concurrent execution duplicated the event.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),rFreshKey,"new",qCsrf),
                            HttpStatusCode.NoContent,"Concurrent recovery not cleared.");

                        Console.WriteLine("M5_RECOVERY_CONCURRENT_EXECUTION_PASS");

                        // A definite initial rejection can be acknowledged.
                        const string rRejectedKey="M5-RECOVERY-REJECTED";

                        await QWrite(rPath+"/prepare",new {
                            path=qContactPath,
                            payload=new {
                                kind="invalid",
                                businessEffectiveAt=DateTimeOffset.UtcNow.AddMinutes(-1)
                            }
                        },rRejectedKey,"new");

                        await Expect(QPost(assignedClient,rPath+"/execute",
                            new object(),rRejectedKey,"new",qCsrf),
                            HttpStatusCode.BadRequest,"Invalid recovery accepted.");

                        Check((await RState(assignedClient))
                            .GetProperty("state").GetString()=="rejected",
                            "Initial rejection not recorded.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),rRejectedKey,"new",qCsrf),
                            HttpStatusCode.NoContent,"Rejected recovery not cleared.");

                        await Execute(admin,"""
                            INSERT INTO person(
                                agency_id,id,kind,verified_identity,display_name,
                                created_by,created_at)
                            VALUES (
                                'AGY-A','M5-SECOND-STAFFER','staff',true,
                                'Synthetic Second Staffing Contact',
                                'SYNTHETIC-SEED',clock_timestamp());
                            """);

                        var staffingRoot=qCase+"/services/SVC-SPCH-001/staffing";
                        if (Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE") is null)
                        {
                            var planning=(await QRead(assignedClient,qCase+"/staffing"))
                                .GetProperty("decision").GetProperty("services").EnumerateArray()
                                .Single(s=>s.GetProperty("serviceId").GetString()=="SVC-SPCH-001")
                                .GetProperty("planning");
                            Check(planning.GetProperty("canPrepareStaffing").GetBoolean(),
                                "Synthetic speech authority must be current for staffing qualification.");
                            var staffingAt=DateTimeOffset.UtcNow.AddSeconds(-1);
                            var availableDate=planning.GetProperty("businessDate").GetString();
                            var preferences=new {
                                participantId="PRN-001",note="Synthetic family reports home visits after 3pm.",
                                reportedAt=staffingAt,allowedModes=new[]{"home"},allowedLocations=new[]{"home"},
                                availability=new[]{new {day=1,start="15:00:00",end="18:00:00"},
                                    new {day=3,start="15:00:00",end="18:00:00"}},
                                requiredLanguage="en",constraintsConfirmed=true
                            };
                            async Task<JsonElement> StaffingWrite(string endpoint,object payload,string key,string revision)
                            {
                                await QWrite(rPath+"/prepare",new {path=endpoint,payload},key,revision);
                                var receipt=await QWrite(rPath+"/execute",new object(),key,revision);
                                Check((await RState(assignedClient)).GetProperty("state").GetString()=="confirmed",
                                    "Staffing recovery did not settle.");
                                await Expect(QPost(assignedClient,rPath+"/acknowledge",new object(),key,revision,qCsrf),
                                    HttpStatusCode.NoContent,"Staffing recovery acknowledgement failed.");
                                return receipt;
                            }
                            await Expect(QPost(assignedClient,rPath+"/prepare",new {
                                path=staffingRoot+"/preferences",payload=preferences
                            },"M5-R32-NO-CSRF","0",null),HttpStatusCode.Forbidden,"Staffing CSRF bypass.");
                            await Expect(QPost(assignedClient,rPath+"/prepare",new {
                                path=qCase+"/services/SVC-SC-001/staffing/preferences",payload=preferences
                            },"M5-R32-WRONG-SERVICE","0",qCsrf),HttpStatusCode.Forbidden,"Staffing service scope bypass.");
                            await Expect(QPost(assignedClient,rPath+"/prepare",new {
                                path="/api/workspace/cases/UNASSIGNED/services/SVC-SPCH-001/staffing/preferences",payload=preferences
                            },"M5-R32-WRONG-CASE","0",qCsrf),HttpStatusCode.Forbidden,"Staffing cross-case bypass.");
                            var pref=await StaffingWrite(staffingRoot+"/preferences",preferences,"M5-R32-PREF","0");
                            var prefReplay=await StaffingWrite(staffingRoot+"/preferences",preferences,"M5-R32-PREF","0");
                            Check(pref.GetRawText()==prefReplay.GetRawText(),"Preference exact replay changed.");
                            await StaffingWrite(staffingRoot+"/report",new {
                                operation="open_search",note="Synthetic speech search requested.",reportedAt=staffingAt
                            },"M5-R32-SEARCH","0");
                            var offerBody=new {
                                operation="record_offer",participantId="AGY-A-STAFFER-001",
                                note="Synthetic provider reports one compatible weekly visit.",reportedAt=staffingAt,
                                offer=new {authorizationId="AUTH-SPCH-001",authorizationVersion=1,
                                    mode="home",location="home",languages=new[]{"en"},
                                    visits=new[]{new {day=1,start="15:00:00",end="15:30:00"}},
                                    availableFrom=availableDate,expiresAt=staffingAt.AddHours(2)}
                            };
                            var offer=await StaffingWrite(staffingRoot+"/report",offerBody,"M5-R32-OFFER","1");
                            var offerReplay=await StaffingWrite(staffingRoot+"/report",offerBody,"M5-R32-OFFER","1");
                            Check(offer.GetRawText()==offerReplay.GetRawText(),"Offer exact replay changed.");
                            var wrongChoice=new {operation="record_family_choice",participantId="PRN-001",
                                note="Synthetic stale offer response",reportedAt=staffingAt,offerRevision=1,choice="accept"};
                            await QWrite(rPath+"/prepare",new {path=staffingRoot+"/report",payload=wrongChoice},"M5-R32-STALE","2");
                            await Expect(QPost(assignedClient,rPath+"/execute",new object(),"M5-R32-STALE","2",qCsrf),
                                HttpStatusCode.Conflict,"Stale offer revision accepted.");
                            await Expect(QPost(assignedClient,rPath+"/acknowledge",new object(),"M5-R32-STALE","2",qCsrf),
                                HttpStatusCode.NoContent,"Rejected staffing request not cleared.");
                            await StaffingWrite(staffingRoot+"/report",new {
                                operation="record_offer",
                                participantId="M5-SECOND-STAFFER",
                                note="Synthetic second provider reports a Wednesday visit.",
                                reportedAt=staffingAt,
                                offer=new {
                                    authorizationId="AUTH-SPCH-001",
                                    authorizationVersion=1,
                                    mode="home",location="home",
                                    languages=new[]{"en"},
                                    visits=new[]{new {
                                        day=3,start="15:00:00",end="15:30:00"
                                    }},
                                    availableFrom=availableDate,
                                    expiresAt=staffingAt.AddHours(2)
                                }
                            },"M5-R32-SECOND-OFFER","2");

                            var concurrentReports=(await QRead(
                                assignedClient,qCase+"/staffing"))
                                .GetProperty("decision").GetProperty("services")
                                .EnumerateArray().Single(s=>
                                    s.GetProperty("serviceId").GetString()=="SVC-SPCH-001")
                                .GetProperty("reports");

                            Check(concurrentReports.GetProperty("coverage")
                                .GetProperty("potentialVisits").GetInt32()==2 &&
                                concurrentReports.GetProperty("offers")
                                    .EnumerateArray().Count(o=>
                                        o.GetProperty("canRespond").GetBoolean())==2,
                                "Complementary offers were not retained independently.");

                            await StaffingWrite(staffingRoot+"/report",new {
                                operation="record_family_choice",participantId="PRN-001",
                                note="Synthetic family accepts the first provider's partial offer.",
                                reportedAt=staffingAt,offerRevision=2,choice="accept"
                            },"M5-R32-CHOICE","3");

                            await StaffingWrite(staffingRoot+"/report",new {
                                operation="record_family_choice",participantId="PRN-001",
                                note="Synthetic family declines the second provider.",
                                reportedAt=staffingAt,offerRevision=3,choice="decline"
                            },"M5-R32-SECOND-CHOICE","4");

                            var commitmentBody=new {
                                operation="provider_commitment",
                                offerRevision=2,
                                participantId="AGY-A-STAFFER-001",
                                note="Synthetic provider reports commitment to selected partial offer.",
                                reportedAt=staffingAt
                            };

                            var commitment=await StaffingWrite(
                                staffingRoot+"/delivery",commitmentBody,
                                "M5-R32C1-COMMITMENT","0");

                            var commitmentReplay=await StaffingWrite(
                                staffingRoot+"/delivery",commitmentBody,
                                "M5-R32C1-COMMITMENT","0");

                            Check(commitment.GetRawText()==
                                commitmentReplay.GetRawText(),
                                "Delivery commitment exact replay changed.");

                            var startDate=DateOnly.Parse(
                                availableDate!);

                            startDate=startDate.AddDays(
                                ((8-(int)startDate.DayOfWeek)%7)+7);

                            var startLocal=startDate.ToDateTime(
                                new TimeOnly(15,0));

                            var startZone=TimeZoneInfo.FindSystemTimeZoneById(
                                "America/New_York");

                            var planned=new DateTimeOffset(
                                startLocal,startZone.GetUtcOffset(startLocal));

                            await StaffingWrite(staffingRoot+"/delivery",new {
                                operation="plan_start",
                                offerRevision=2,
                                participantId="AGY-A-STAFFER-001",
                                note="Synthetic provider reports planned appointment.",
                                reportedAt=staffingAt,
                                plannedStart=planned
                            },"M5-R32C1-PLAN","1");

                            await QWrite(rPath+"/prepare",new {
                                path=staffingRoot+"/delivery",
                                payload=new {
                                    operation="missed_start",
                                    offerRevision=2,
                                    participantId="PRN-001",
                                    note="Synthetic premature missed-start report.",
                                    reportedAt=staffingAt
                                }
                            },"M5-R32C1-PREMATURE","2");

                            await Expect(QPost(assignedClient,
                                rPath+"/execute",new object(),
                                "M5-R32C1-PREMATURE","2",qCsrf),
                                HttpStatusCode.Conflict,
                                "Premature missed-start report accepted.");

                            await Expect(QPost(assignedClient,
                                rPath+"/acknowledge",new object(),
                                "M5-R32C1-PREMATURE","2",qCsrf),
                                HttpStatusCode.NoContent,
                                "Premature delivery rejection not cleared.");

                            var specialRoot=qCase+
                                "/services/SVC-SI-001/staffing";

                            var interruptionBody=new {
                                operation="interruption",
                                offerRevision=0,
                                participantId="PRN-001",
                                note="Synthetic family reports interruption of special instruction.",
                                reportedAt=staffingAt
                            };

                            var interruption=await StaffingWrite(
                                specialRoot+"/delivery",interruptionBody,
                                "M5-R32C2-INTERRUPTION","0");

                            var interruptionReplay=await StaffingWrite(
                                specialRoot+"/delivery",interruptionBody,
                                "M5-R32C2-INTERRUPTION","0");

                            Check(interruption.GetRawText()==
                                interruptionReplay.GetRawText(),
                                "Continuity replay changed.");

                            await StaffingWrite(specialRoot+"/report",new {
                                operation="open_replacement_search",
                                note="Synthetic replacement search after reported interruption.",
                                reportedAt=staffingAt
                            },"M5-R32C2-REPLACEMENT","0");

                            var timingBody=new {
                                anchors=new {
                                    parentSignatureOn="2026-10-12",
                                    writtenConsentOn="2026-10-12",
                                    projectedInitiationOn="2026-10-12",
                                    deviceApplicability="ordinary"
                                },
                                sourceReference="SYNTHETIC-IFSP-TIMING",
                                note="Synthetic reported timing evidence.",
                                reportedAt=staffingAt
                            };

                            var timingReceipt=await StaffingWrite(
                                staffingRoot+"/timing",timingBody,
                                "M5-R32D1-TIMING","0");

                            var timingReplay=await StaffingWrite(
                                staffingRoot+"/timing",timingBody,
                                "M5-R32D1-TIMING","0");

                            Check(timingReceipt.GetRawText()==
                                timingReplay.GetRawText(),
                                "Timing replay changed retained result.");

                            var monitoringRoot=qCase+"/staffing/monitoring";

                            var monitoringDecision=(await QRead(
                                assignedClient,qCase+"/staffing"))
                                .GetProperty("decision");

                            var monitoringBindings=monitoringDecision
                                .GetProperty("monitoring")
                                .GetProperty("currentRoster")
                                .EnumerateArray().ToArray();

                            var monitoringRoster=monitoringDecision
                                .GetProperty("services")
                                .EnumerateArray()
                                .Where(item=>monitoringBindings.Any(b=>
                                    b.GetProperty("serviceId").GetString()==
                                    item.GetProperty("serviceId").GetString()))
                                .ToArray();

                            var monitoringAt=DateTimeOffset.UtcNow.AddSeconds(-1);

                            var monitoringDate=DateOnly.FromDateTime(
                                TimeZoneInfo.ConvertTime(
                                    monitoringAt,
                                    TimeZoneInfo.FindSystemTimeZoneById(
                                        "America/New_York")).DateTime);

                            var monthlyBody=new {
                                contactOutcome="conversation",
                                participantId="PRN-001",
                                reportedAt=monitoringAt,
                                contactFacts="Synthetic monthly family conversation.",
                                services=monitoringRoster.Select(item=>new {
                                    binding=monitoringBindings.Single(b=>
                                        b.GetProperty("serviceId").GetString()==
                                        item.GetProperty("serviceId").GetString()),
                                    delivery=item.GetProperty("firstVisitConfirmed")
                                        .GetBoolean() ? "receiving" : "waiting",
                                    missedVisits="not_discussed",
                                    satisfaction="not_discussed",
                                    reportedFacts="Synthetic service status reported."
                                }).ToArray(),
                                dailyRoutines="Synthetic family routine report.",
                                newConcern="When will the remaining speech visits begin?",
                                resolutions=Array.Empty<object>(),
                                nextContactOn=monitoringDate.AddDays(2),
                                nextContactBasis="Synthetic family requests a follow-up."
                            };

                            var monthly=await StaffingWrite(
                                monitoringRoot,monthlyBody,
                                "M5-R32D3-MONTHLY","0");

                            var monthlyReplay=await StaffingWrite(
                                monitoringRoot,monthlyBody,
                                "M5-R32D3-MONTHLY","0");

                            Check(monthly.GetRawText()==monthlyReplay.GetRawText(),
                                "Monthly monitoring replay changed.");

                            await StaffingWrite(monitoringRoot,new {
                                contactOutcome="attempt",
                                reportedAt=monitoringAt.AddMilliseconds(1),
                                contactFacts="Synthetic unanswered follow-up attempt.",
                                services=Array.Empty<object>(),
                                resolutions=Array.Empty<object>(),
                                nextContactOn=monitoringDate.AddDays(5),
                                nextContactBasis="Synthetic reported retry date."
                            },"M5-R32D3-ATTEMPT","1");

                            var outreachBody=new {
                                recipientId="AGY-A-STAFFER-001",
                                channel="phone",
                                recipientApprovalReference=
                                    "SYNTHETIC-RECIPIENT-APPROVAL",
                                channelApprovalReference=
                                    "SYNTHETIC-CHANNEL-APPROVAL",
                                disclosureBasis="generic_capacity_only",
                                recipientAndChannelConfirmed=true,
                                noIdentifyingInformationConfirmed=true,
                                outcome="reported_capacity_lead",
                                reportedAt=monitoringAt.AddMilliseconds(2),
                                internalNote="Synthetic general capacity response."
                            };

                            var outreachReceipt=await StaffingWrite(
                                staffingRoot+"/outreach",outreachBody,
                                "M5-R32D4-OUTREACH","0");

                            var outreachReplay=await StaffingWrite(
                                staffingRoot+"/outreach",outreachBody,
                                "M5-R32D4-OUTREACH","0");

                            Check(outreachReceipt.GetRawText()==
                                outreachReplay.GetRawText(),
                                "Outreach replay changed retained report.");
                        }

                        if (Environment.GetEnvironmentVariable(
                            "EISC_M5_BROWSER_EXCHANGE") is not null)
                        {
                            var uiEvents = await Count(
                                admin,"SELECT count(*) FROM event");
                            var uiTasks = await Count(
                                admin,"SELECT count(*) FROM task");
                            var uiJobs = await Count(
                                admin,"SELECT count(*) FROM workflow_job");
                            var uiAttempts = await Count(
                                admin,"SELECT count(*) FROM workflow_attempt");
                            var uiResults = await Count(
                                admin,"SELECT count(*) FROM workflow_result");

                            await VerifyM5BrowserJourneyAsync(
                                "coordinator",origin,
                                "synthetic-osc",
                                assignedPassword,assignedSecret);

                            Check(
                                await Count(admin,
                                    "SELECT count(*) FROM event")
                                    == uiEvents + 19 &&
                                await Count(admin,
                                    "SELECT count(*) FROM task")
                                    == uiTasks + 3,
                                "Browser operation persistence mismatch.");

                            Check(
                                await Count(admin,
                                    "SELECT count(*) FROM workflow_job")
                                    == uiJobs &&
                                await Count(admin,
                                    "SELECT count(*) FROM workflow_attempt")
                                    == uiAttempts &&
                                await Count(admin,
                                    "SELECT count(*) FROM workflow_result")
                                    == uiResults,
                                "AI-OFF journey generated workflow work.");

                            Check(
                                await True(admin,
                                    "SELECT eisc_verify_audit_chain()"),
                                "Browser journey audit integrity failed.");

                            Check(await True(admin,
                                """
                                SELECT count(*)=2
                                FROM event e
                                JOIN task t
                                  ON t.agency_id=e.agency_id
                                 AND t.case_id=e.case_id
                                 AND t.id='followup-' || e.id
                                WHERE e.agency_id='AGY-A'
                                  AND e.case_id='DEMO-001'
                                  AND t.status='open'
                                  AND t.owner_id='OSC-001'
                                  AND t.closing_evidence_event_id IS NULL
                                  AND t.deadline_basis=
                                    'event_commitment:' ||
                                    e.id || ':commitment'
                                  AND (
                                    (e.kind='contact_attempt'
                                      AND e.channel='phone_attempt'
                                      AND e.confirmed_facts @>
                                        '[{"text":"Q43 synthetic unanswered family call"}]'::jsonb)
                                    OR
                                    (e.kind='voicemail'
                                      AND e.channel='voicemail'
                                      AND e.confirmed_facts @>
                                        '[{"text":"Q43 synthetic voicemail left"}]'::jsonb)
                                  )
                                """),
                                "Independent retry persistence mismatch.");

                            Check(await True(admin,
                                """
                                SELECT EXISTS (
                                    SELECT 1 FROM task
                                    WHERE agency_id='AGY-A'
                                      AND case_id='DEMO-001'
                                      AND id='TASK-SPCH-FIRST'
                                      AND status='open'
                                      AND closing_evidence_event_id IS NULL
                                )
                                """),
                                "Contact attempt closed first-visit task.");

                            // Verify the actual browser-created PAPONE
                            // correction independently of its UI receipt.
                            Check(await True(admin,"""
                                SELECT count(*)=1
                                FROM event original
                                JOIN event corrected
                                  ON corrected.agency_id=original.agency_id
                                 AND corrected.case_id=original.case_id
                                 AND corrected.prev_event_id=original.id
                                JOIN task t
                                  ON t.agency_id=original.agency_id
                                 AND t.case_id=original.case_id
                                 AND t.id='followup-' || original.id
                                WHERE original.agency_id='AGY-A'
                                  AND original.case_id='DEMO-001'
                                  AND original.prev_event_id IS NULL
                                  AND original.confirmed_facts @>
                                    '[{"text":"Q2 synthetic browser contact"}]'::jsonb
                                  AND original.papone_json->'content'->>'outcome'
                                    ='Speech start unresolved'
                                  AND corrected.papone_json->'content'->>'outcome'
                                    ='Synthetic clarified PAPONE outcome; speech remains unresolved.'
                                  AND ((corrected.papone_json->'content') - 'outcome'::text)
                                    =((original.papone_json->'content') - 'outcome'::text)
                                  AND (corrected.papone_json-'content')
                                    =(original.papone_json-'content')
                                  AND corrected.confirmed_facts=original.confirmed_facts
                                  AND corrected.author_id=original.author_id
                                  AND corrected.kind=original.kind
                                  AND corrected.channel=original.channel
                                  AND corrected.participant_id IS NOT DISTINCT FROM
                                      original.participant_id
                                  AND corrected.start_ts IS NOT DISTINCT FROM original.start_ts
                                  AND corrected.end_ts IS NOT DISTINCT FROM original.end_ts
                                  AND corrected.bt_effective_at=original.bt_effective_at
                                  AND corrected.source_blob_id IS NOT DISTINCT FROM
                                      original.source_blob_id
                                  AND corrected.papone_json->>'signatureStatus'='unsigned'
                                  AND corrected.papone_json->>'signedAt' IS NULL
                                  AND t.status='closed'
                                  AND NOT EXISTS (
                                      SELECT 1 FROM task duplicate
                                      WHERE duplicate.agency_id=corrected.agency_id
                                        AND duplicate.case_id=corrected.case_id
                                        AND duplicate.id='followup-' || corrected.id)
                                """),
                                "Independent PAPONE correction persistence mismatch.");

                            Console.WriteLine(
                                "M5_R33_BROWSER_PAPONE_PERSISTED_PASS");

                            Console.WriteLine(
                                "M5_BROWSER_COORDINATOR_RETRY_PERSISTED_PASS");

                            Console.WriteLine(
                                "M5_BROWSER_COORDINATOR_PERSISTED_PASS");

                            await VerifyM5PaponeSigningBrowserAsync(admin,password,origin,assignedPassword,assignedSecret);
                        }

                        var finalStaffing=(await QRead(assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("services").EnumerateArray().ToArray();
                        var finalSpeech=finalStaffing.Single(s=>s.GetProperty("serviceId").GetString()=="SVC-SPCH-001");
                        var finalSpecial=finalStaffing.Single(s=>s.GetProperty("serviceId").GetString()=="SVC-SI-001");
                        var reports=finalSpeech.GetProperty("reports");
                        var retainedOffers=reports.GetProperty("offers")
                            .EnumerateArray().ToArray();

                        var firstOffer=retainedOffers.Single(o=>
                            o.GetProperty("revision").GetInt32()==2);

                        var secondOffer=retainedOffers.Single(o=>
                            o.GetProperty("revision").GetInt32()==3);

                        var match=firstOffer.GetProperty("match");
                        var coverage=reports.GetProperty("coverage");

                        Check(retainedOffers.Length==2 &&
                            firstOffer.GetProperty("current").GetBoolean() &&
                            firstOffer.GetProperty("response").GetString()=="selected" &&
                            !secondOffer.GetProperty("current").GetBoolean() &&
                            secondOffer.GetProperty("response").GetString()=="declined" &&
                            coverage.GetProperty("potentialVisits").GetInt32()==1 &&
                            coverage.GetProperty("familySelectedVisits").GetInt32()==1 &&
                            coverage.GetProperty("remainingSelectedVisits").GetInt32()==1,
                            "Declining one offer disturbed independent selected capacity.");
                        Check(reports.GetProperty("preferenceVersion").GetInt32()==1 &&
                            match.GetProperty("status").GetString()=="partial_match" &&
                            match.GetProperty("matchingVisits").GetInt32()==1 &&
                            match.GetProperty("remainingVisits").GetInt32()==1 &&
                            !match.GetProperty("practitionerIdentified").GetBoolean() &&
                            finalSpeech.GetProperty("staffingHistory").GetProperty("latest")
                                .GetProperty("state").GetString()=="offer_declined" &&
                            !finalSpeech.GetProperty("firstVisitConfirmed").GetBoolean() &&
                            finalSpecial.GetProperty("firstVisitConfirmed").GetBoolean(),
                            "Reported staffing facts were conflated with delivery or remaining need.");
                        Check(await True(admin,"""
                            SELECT (SELECT count(*) FROM staffing_preference WHERE agency_id='AGY-A'
                              AND case_id='DEMO-001' AND service_id='SVC-SPCH-001')=1
                            AND (SELECT count(*) FROM staffing_action WHERE agency_id='AGY-A'
                              AND case_id='DEMO-001' AND service_id='SVC-SPCH-001')=5
                            AND EXISTS (
                                SELECT 1 FROM staffing_action
                                WHERE agency_id='AGY-A' AND case_id='DEMO-001'
                                  AND service_id='SVC-SPCH-001'
                                  AND revision=4 AND response_offer_revision=2
                                  AND state='choice_reported')
                            AND EXISTS (
                                SELECT 1 FROM staffing_action
                                WHERE agency_id='AGY-A' AND case_id='DEMO-001'
                                  AND service_id='SVC-SPCH-001'
                                  AND revision=5 AND response_offer_revision=3
                                  AND state='offer_declined')
                            AND EXISTS (SELECT 1 FROM task WHERE agency_id='AGY-A' AND id='TASK-SPCH-FIRST'
                              AND status='open' AND closing_evidence_event_id IS NULL)
                            AND NOT has_table_privilege('eisc_runtime','staffing_preference','UPDATE')
                            AND NOT has_table_privilege('eisc_runtime','staffing_preference','DELETE')
                            AND NOT has_table_privilege('eisc_runtime','staffing_preference','TRUNCATE')
                            """),"Staffing report retention or privilege separation failed.");
                        Console.WriteLine("M5_R32B_STAFFING_REPORTS_PASS");
                        Console.WriteLine("M5_R32B3_CONCURRENT_OFFERS_PASS");

                        var delivery=finalSpeech.GetProperty("delivery");
                        var deliveryHistory=delivery.GetProperty("history")
                            .EnumerateArray().ToArray();

                        Check(delivery.GetProperty("version").GetInt32()==2 &&
                            deliveryHistory.Length==2 &&
                            deliveryHistory[0].GetProperty("offerRevision")
                                .GetInt32()==2 &&
                            deliveryHistory[0].GetProperty("report")
                                .GetProperty("state").GetString()=="start_planned" &&
                            deliveryHistory[1].GetProperty("report")
                                .GetProperty("state").GetString()==
                                    "provider_commitment_reported" &&
                            !finalSpeech.GetProperty("firstVisitConfirmed")
                                .GetBoolean() &&
                            finalSpecial.GetProperty("firstVisitConfirmed")
                                .GetBoolean(),
                            "Planned appointment was conflated with delivery.");

                        Check(await True(admin,"""
                            SELECT
                            (SELECT count(*) FROM staffing_delivery_report
                              WHERE agency_id='AGY-A'
                                AND service_id='SVC-SPCH-001')=2
                            AND EXISTS (
                                SELECT 1 FROM task
                                WHERE agency_id='AGY-A'
                                  AND id='TASK-SPCH-FIRST'
                                  AND status='open'
                                  AND closing_evidence_event_id IS NULL)
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_delivery_report','UPDATE')
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_delivery_report','DELETE')
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_delivery_report','TRUNCATE')
                            """),
                            "Delivery retention or original task preservation failed.");

                        Console.WriteLine("M5_R32C1_DELIVERY_REPORTS_PASS");

                        var continuity=finalSpecial.GetProperty("delivery");
                        var replacement=continuity.GetProperty("replacement");
                        var retainedInterruption=continuity.GetProperty("history")
                            .EnumerateArray().Single();

                        Check(continuity.GetProperty("version").GetInt32()==1 &&
                            retainedInterruption.GetProperty("offerRevision")
                                .GetInt32()==0 &&
                            retainedInterruption.GetProperty("providerId")
                                .GetString()=="" &&
                            retainedInterruption.GetProperty("report")
                                .GetProperty("state").GetString()=="interruption_reported" &&
                            replacement.GetProperty("required").GetBoolean() &&
                            replacement.GetProperty("searchOpen").GetBoolean() &&
                            finalSpecial.GetProperty("staffingHistory")
                                .GetProperty("latest").GetProperty("state")
                                .GetString()=="replacement_searching" &&
                            finalSpecial.GetProperty("firstVisitConfirmed").GetBoolean() &&
                            finalSpecial.GetProperty("firstVisitOn").GetString()=="2026-10-15",
                            "Replacement altered verified historical delivery.");

                        Check(await True(admin,"""
                            SELECT EXISTS (
                                SELECT 1 FROM staffing_delivery_report
                                WHERE agency_id='AGY-A'
                                  AND service_id='SVC-SI-001'
                                  AND offer_revision IS NULL
                                  AND provider_id IS NULL
                                  AND operation='interruption')
                            AND EXISTS (
                                SELECT 1 FROM service
                                WHERE agency_id='AGY-A'
                                  AND id='SVC-SI-001'
                                  AND first_visit_on='2026-10-15'
                                  AND first_visit_evidence_event_id='SI-FIRST')
                            AND EXISTS (
                                SELECT 1 FROM task
                                WHERE agency_id='AGY-A'
                                  AND id='TASK-SPCH-FIRST'
                                  AND status='open'
                                  AND due_at='2026-10-27T21:00:00Z')
                            """),
                            "Original delivery or follow-up commitment changed.");

                        // Exercise provider departure after the retained
                        // B3 and C1 assertions, preserving those checkpoints.
                        var departureAt=DateTimeOffset.UtcNow;
                        var departureBody=new {
                            operation="provider_departure",
                            offerRevision=2,
                            participantId="AGY-A-STAFFER-001",
                            note="Synthetic selected provider withdraws before first visit.",
                            reportedAt=departureAt
                        };

                        await QWrite(rPath+"/prepare",new {
                            path=staffingRoot+"/delivery",
                            payload=departureBody
                        },"M5-R32C2-DEPARTURE","2");

                        await QWrite(rPath+"/execute",new object(),
                            "M5-R32C2-DEPARTURE","2");

                        await Expect(QPost(assignedClient,
                            rPath+"/acknowledge",new object(),
                            "M5-R32C2-DEPARTURE","2",qCsrf),
                            HttpStatusCode.NoContent,
                            "Provider departure recovery failed.");

                        var departedSpeech=(await QRead(
                            assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("services")
                            .EnumerateArray().Single(s=>
                                s.GetProperty("serviceId").GetString()=="SVC-SPCH-001");

                        var departedCoverage=departedSpeech.GetProperty("reports")
                            .GetProperty("coverage");

                        Check(departedCoverage.GetProperty("potentialVisits")
                                .GetInt32()==0 &&
                            departedCoverage.GetProperty("familySelectedVisits")
                                .GetInt32()==0 &&
                            departedCoverage.GetProperty("remainingSelectedVisits")
                                .GetInt32()==2 &&
                            departedSpeech.GetProperty("delivery")
                                .GetProperty("replacement").GetProperty("required")
                                .GetBoolean() &&
                            !departedSpeech.GetProperty("firstVisitConfirmed")
                                .GetBoolean(),
                            "Departed provider still supplies current capacity.");

                        Console.WriteLine("M5_R32C2_CONTINUITY_PASS");

                        var timing=departedSpeech.GetProperty("timingReports");
                        var originalTiming=timing.GetProperty("original");
                        var timingCalculation=originalTiming.GetProperty("calculation");

                        Check(timing.GetProperty("version").GetInt32()==1 &&
                            timing.GetProperty("history").GetArrayLength()==1 &&
                            timingCalculation.GetProperty("nycExpectation")
                                .GetProperty("due").GetString()=="2026-10-26" &&
                            timingCalculation.GetProperty("stateOutsideLimit")
                                .GetProperty("due").GetString()=="2026-11-11" &&
                            timingCalculation.GetProperty("earliestOrdinaryPolicyDate")
                                .GetString()=="2026-10-26" &&
                            timingCalculation.GetProperty("reviewReasons")
                                .EnumerateArray().Any(r=>
                                    r.GetString()==
                                    "independent_timing_evidence_review_required"),
                            "Original provisional timing evidence not preserved.");

                        Check(await True(admin,"""
                            SELECT
                            (SELECT count(*) FROM staffing_timing_report
                             WHERE agency_id='AGY-A'
                               AND service_id='SVC-SPCH-001')=1
                            AND EXISTS (
                                SELECT 1 FROM task
                                WHERE agency_id='AGY-A'
                                  AND id='TASK-SPCH-FIRST'
                                  AND status='open'
                                  AND due_at='2026-10-27T21:00:00Z')
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_timing_report','UPDATE')
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_timing_report','DELETE')
                            AND NOT has_table_privilege(
                                'eisc_runtime','staffing_timing_report','TRUNCATE')
                            """),
                            "Timing report altered original task or retention boundary.");

                        Console.WriteLine("M5_R32D1_TIMING_REPORTS_PASS");

                        var resumeRoot=qCase+
                            "/services/SVC-SI-001/staffing/delivery";

                        var resumeBody=new {
                            operation="reported_resume",
                            offerRevision=0,
                            participantId="PRN-001",
                            note="Synthetic family reports service resumption.",
                            reportedAt=DateTimeOffset.UtcNow
                        };

                        await QWrite(rPath+"/prepare",new {
                            path=resumeRoot,payload=resumeBody
                        },"M5-R32D2-RESUME","1");

                        await QWrite(rPath+"/execute",new object(),
                            "M5-R32D2-RESUME","1");

                        await Expect(QPost(assignedClient,
                            rPath+"/acknowledge",new object(),
                            "M5-R32D2-RESUME","1",qCsrf),
                            HttpStatusCode.NoContent,
                            "Resumption acknowledgement failed.");

                        var unverifiedServices=(await QRead(
                            assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("services")
                            .EnumerateArray().ToArray();

                        var unverifiedSpecial=unverifiedServices.Single(s=>
                            s.GetProperty("serviceId").GetString()=="SVC-SI-001");

                        var resumed=unverifiedSpecial.GetProperty("delivery")
                            .GetProperty("history").EnumerateArray().First();

                        Check(unverifiedSpecial.GetProperty("delivery")
                            .GetProperty("replacement").GetProperty("required")
                            .GetBoolean(),
                            "Unverified resumption cleared an interruption.");

                        await VerifyM5StaffingReviewAsync(
                            admin,password,
                            originalTiming.GetProperty("sourceEventId").GetString()!,
                            resumed.GetProperty("sourceEventId").GetString()!);

                        var reviewedServices=(await QRead(
                            assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("services")
                            .EnumerateArray().ToArray();

                        var reviewedSpeech=reviewedServices.Single(s=>
                            s.GetProperty("serviceId").GetString()=="SVC-SPCH-001");

                        var reviewedSpecial=reviewedServices.Single(s=>
                            s.GetProperty("serviceId").GetString()=="SVC-SI-001");

                        var reviewedTiming=reviewedSpeech.GetProperty("timingReports")
                            .GetProperty("currentReview");

                        Check(reviewedTiming.GetProperty("status")
                                .GetString()=="ordinary_evidence_reviewed" &&
                            reviewedTiming.GetProperty("evidenceReviewedOrdinaryDate")
                                .GetString()=="2026-10-26" &&
                            !reviewedSpecial.GetProperty("delivery")
                                .GetProperty("replacement").GetProperty("required")
                                .GetBoolean() &&
                            reviewedSpecial.GetProperty("firstVisitConfirmed")
                                .GetBoolean() &&
                            reviewedSpeech.GetProperty("delivery")
                                .GetProperty("replacement").GetProperty("required")
                                .GetBoolean(),
                            "Reviewed resumption or original timing projection changed.");

                        Check(await True(admin,"""
                            SELECT EXISTS (
                                SELECT 1 FROM task
                                WHERE agency_id='AGY-A'
                                  AND id='TASK-SPCH-FIRST'
                                  AND status='open'
                                  AND due_at='2026-10-27T21:00:00Z')
                            AND EXISTS (
                                SELECT 1 FROM service
                                WHERE agency_id='AGY-A'
                                  AND id='SVC-SI-001'
                                  AND first_visit_on='2026-10-15')
                            """),
                            "Independent evidence changed original commitments.");

                        Console.WriteLine("M5_R32D2_REVIEW_PROJECTION_PASS");

                        var retainedDepartures=reviewedSpeech
                            .GetProperty("delivery")
                            .GetProperty("replacement")
                            .GetProperty("disruptions")
                            .EnumerateArray().ToArray();

                        Check(retainedDepartures.Any(d=>
                            d.GetProperty("state").GetString()==
                                "provider_departure_reported" &&
                            !d.GetProperty("resolved").GetBoolean()),
                            "Unrelated service resumption resolved provider departure.");

                        var reviewedSpecialDisposition=reviewedServices
                            .Single(s=>s.GetProperty("serviceId")
                                .GetString()=="SVC-SI-001")
                            .GetProperty("delivery")
                            .GetProperty("replacement")
                            .GetProperty("disruptions")
                            .EnumerateArray().ToArray();

                        Check(reviewedSpecialDisposition.Any(d=>
                            d.GetProperty("offerRevision").GetInt32()==0 &&
                            d.GetProperty("resolved").GetBoolean() &&
                            d.GetProperty("status").GetString()==
                                "service_resumption_reviewed"),
                            "Reviewed resumption disposition missing.");

                        Check(reviewedSpeech.GetProperty("timingReports")
                            .GetProperty("originalReview")
                            .GetProperty("evidenceReviewedOrdinaryDate")
                            .GetString()=="2026-10-26",
                            "Original independently reviewed timing date changed.");

                        Console.WriteLine("M5_R32F_DISPOSITION_PROJECTION_PASS");

                        var monitoring=(await QRead(
                            assignedClient,qCase+"/staffing"))
                            .GetProperty("decision").GetProperty("monitoring");

                        var monitoringHistory=monitoring.GetProperty("history")
                            .EnumerateArray().ToArray();

                        var retainedConversation=monitoring.GetProperty(
                            "currentConversation");

                        Check(monitoring.GetProperty("version").GetInt32()==2 &&
                            monitoringHistory.Length==2 &&
                            monitoringHistory[0].GetProperty("report")
                                .GetProperty("contactOutcome").GetString()=="attempt" &&
                            monitoringHistory[0].GetProperty("report")
                                .GetProperty("services").GetArrayLength()==0 &&
                            retainedConversation.GetProperty("version").GetInt32()==1 &&
                            monitoring.GetProperty("openConcerns")
                                .GetArrayLength()==1 &&
                            monitoring.GetProperty("nextContactOn").GetString()==
                                retainedConversation.GetProperty("report")
                                    .GetProperty("nextContactOn").GetString(),
                            "Unanswered attempt changed current answers, concerns or commitment.");

                        Check(await True(admin,"""
                            SELECT
                                (SELECT count(*) FROM monthly_monitoring
                                 WHERE agency_id='AGY-A'
                                   AND case_id='DEMO-001')=2
                                AND NOT has_table_privilege(
                                    'eisc_runtime','monthly_monitoring','UPDATE')
                                AND NOT has_table_privilege(
                                    'eisc_runtime','monthly_monitoring','DELETE')
                                AND NOT has_table_privilege(
                                    'eisc_runtime','monthly_monitoring','TRUNCATE')
                            """),
                            "Monthly monitoring replay or immutable history failed.");

                        Console.WriteLine("M5_R32D3_MONTHLY_MONITORING_PASS");

                        var outreach=reviewedSpeech.GetProperty("outreach");
                        var outreachHistory=outreach.GetProperty("history")
                            .EnumerateArray().ToArray();

                        Check(outreach.GetProperty("version").GetInt32()==1 &&
                            outreachHistory.Length==1 &&
                            outreachHistory[0].GetProperty("capacityLeadOnly")
                                .GetBoolean() &&
                            !outreach.GetProperty("identifyingDisclosureAllowed")
                                .GetBoolean() &&
                            outreach.GetProperty("genericInquiry").GetString()==
                                "Are you currently accepting new referrals? " +
                                "Please confirm general availability through your approved intake channel." &&
                            !reviewedSpeech.GetProperty("firstVisitConfirmed")
                                .GetBoolean(),
                            "General outreach was conflated with delivery or identifying disclosure.");

                        Check(await True(admin,"""
                            SELECT
                                (SELECT count(*) FROM staffing_outreach
                                 WHERE agency_id='AGY-A'
                                   AND service_id='SVC-SPCH-001')=1
                                AND NOT has_table_privilege(
                                    'eisc_runtime','staffing_outreach','UPDATE')
                                AND NOT has_table_privilege(
                                    'eisc_runtime','staffing_outreach','DELETE')
                                AND NOT has_table_privilege(
                                    'eisc_runtime','staffing_outreach','TRUNCATE')
                            """),
                            "Outreach replay or immutable history failed.");

                        Console.WriteLine("M5_R32D4_OUTREACH_PASS");

                        var coordinationQueue=await QRead(
                            assignedClient,queuePath);

                        var demoAttention=coordinationQueue
                            .GetProperty("attention")
                            .EnumerateArray()
                            .Where(a=>
                                a.GetProperty("caseId").GetString()=="DEMO-001")
                            .ToArray();

                        Check(demoAttention.Any(a=>
                            a.GetProperty("kind").GetString()==
                                "family_concerns_outstanding"),
                            "Open family concerns missing from queue.");

                        Check(demoAttention.Any(a=>
                            a.GetProperty("serviceId").GetString()=="SVC-SPCH-001" &&
                            a.GetProperty("kind").GetString() is
                                "replacement_review" or "replacement_followup"),
                            "Provider departure missing from queue.");

                        var contactAttention=demoAttention.Single(a=>
                            a.GetProperty("kind").GetString()==
                                "monthly_next_contact");

                        Check(contactAttention.GetProperty("dueOn").GetString()==
                            monitoring.GetProperty("nextContactOn").GetString(),
                            "Queue changed recorded monitoring contact date.");

                        Check(!demoAttention.Any(a=>
                            a.GetProperty("serviceId").GetString()=="SVC-SI-001" &&
                            a.GetProperty("kind").GetString() is
                                "replacement_review" or "replacement_followup"),
                            "Reviewed resumption retained a resolved service interruption.");

                        Check(await True(admin,"""
                            SELECT EXISTS (
                                SELECT 1 FROM task
                                WHERE agency_id='AGY-A'
                                  AND id='TASK-SPCH-FIRST'
                                  AND status='open'
                                  AND due_at='2026-10-27T21:00:00Z')
                            """),
                            "Operational queue changed original task.");

                        Console.WriteLine("M5_R32E_OPERATIONAL_ATTENTION_PASS");

                        // A rejection following an earlier uncertain
                        // attempt does not prove the earlier outcome.
                        const string rUncertainKey="M5-RECOVERY-UNCERTAIN";

                        await QWrite(rPath+"/prepare",new {
                            path=qContactPath,
                            payload=new {
                                kind="invalid",
                                businessEffectiveAt=DateTimeOffset.UtcNow.AddMinutes(-1)
                            }
                        },rUncertainKey,"new");

                        await rRepo.BeginRecoveryAsync(rIdentity,rUncertainKey);

                        await Expect(QPost(assignedClient,rPath+"/execute",
                            new object(),rUncertainKey,"new",qCsrf),
                            HttpStatusCode.BadRequest,"Invalid retry accepted.");

                        Check((await RState(assignedClient))
                            .GetProperty("state").GetString()=="attempted",
                            "Later rejection incorrectly settled uncertain attempt.");

                        await Expect(QPost(assignedClient,rPath+"/acknowledge",
                            new object(),rUncertainKey,"new",qCsrf),
                            HttpStatusCode.Conflict,"Uncertain attempt was cleared.");

                        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),
                            "Recovery audit integrity failed.");

                        Console.WriteLine("M5_RECOVERY_SETTLEMENT_SAFETY_PASS");

                        if (Environment.GetEnvironmentVariable(
                            "EISC_M5_BROWSER_EXCHANGE") is not null)
                        {
                            var uncertainEvents = await Count(
                                admin,"SELECT count(*) FROM event");

                            var uncertainTasks = await Count(
                                admin,"SELECT count(*) FROM task");

                            var uncertainBefore =
                                await RState(assignedClient);

                            Check(
                                uncertainBefore.GetProperty("state")
                                    .GetString()=="attempted" &&
                                uncertainBefore.GetProperty("requestKey")
                                    .GetString()==rUncertainKey,
                                "Required unresolved recovery fixture missing.");

                            await VerifyM5BrowserJourneyAsync(
                                "recovery-uncertain",
                                origin,
                                "synthetic-osc",
                                assignedPassword,
                                assignedSecret);

                            var uncertainAfter =
                                await RState(assignedClient);

                            Check(
                                uncertainAfter.GetProperty("state")
                                    .GetString()=="attempted" &&
                                uncertainAfter.GetProperty("requestKey")
                                    .GetString()==rUncertainKey,
                                "Browser incorrectly settled unresolved work.");

                            Check(
                                await Count(admin,
                                    "SELECT count(*) FROM event")
                                    ==uncertainEvents &&
                                await Count(admin,
                                    "SELECT count(*) FROM task")
                                    ==uncertainTasks,
                                "Uncertain browser retry created business work.");

                            Console.WriteLine(
                                "M5_BROWSER_UNCERTAIN_RECOVERY_PERSISTED_PASS");

                            var securityStage = 0;

                            await VerifyM5BrowserJourneyAsync(
                                "security",
                                origin,
                                "m5-evaluator",
                                ePassword,
                                billerSecret,
                                async action =>
                                {
                                    if (action=="revoke-assignment")
                                    {
                                        Check(
                                            securityStage==0,
                                            "Unexpected assignment checkpoint.");

                                        Check(await True(admin,
                                            """
                                            SELECT count(*)=1
                                            FROM assignment
                                            WHERE agency_id='AGY-A'
                                              AND id='M5-EVAL-ASSIGN'
                                              AND agency_user_id='M5-EVALUATOR'
                                              AND "end" IS NULL
                                            """),
                                            "Evaluator assignment fixture missing.");

                                        // Disposable synthetic test only.
                                        // Do not modify runtime privileges.
                                        await Execute(admin,
                                            """
                                            UPDATE assignment
                                            SET "end"=clock_timestamp()
                                            WHERE agency_id='AGY-A'
                                              AND id='M5-EVAL-ASSIGN'
                                              AND agency_user_id='M5-EVALUATOR'
                                              AND "end" IS NULL
                                            """);

                                        Check(await True(admin,
                                            """
                                            SELECT count(*)=1
                                            FROM assignment
                                            WHERE agency_id='AGY-A'
                                              AND id='M5-EVAL-ASSIGN'
                                              AND "end"<=clock_timestamp()
                                            """),
                                            "Assignment revocation not persisted.");

                                        securityStage=1;
                                    }
                                    else if (action=="expire-session")
                                    {
                                        Check(
                                            securityStage==1,
                                            "Unexpected session checkpoint.");

                                        Check(await True(admin,
                                            """
                                            SELECT count(*)>=1
                                            FROM browser_session
                                            WHERE agency_id='AGY-A'
                                              AND actor_id='M5-EVALUATOR'
                                              AND revoked_at IS NULL
                                              AND last_seen_at+
                                                  interval '30 minutes'>
                                                  clock_timestamp()
                                            """),
                                            "Active evaluator session missing.");

                                        // Backdate only the disposable evaluator
                                        // sessions to exercise real idle expiry.
                                        // No clock mocking or forged API response.
                                        await Execute(admin,
                                            """
                                            UPDATE browser_session
                                            SET created_at=LEAST(
                                                    created_at,
                                                    clock_timestamp()-
                                                        interval '32 minutes'),
                                                last_seen_at=
                                                    clock_timestamp()-
                                                        interval '31 minutes'
                                            WHERE agency_id='AGY-A'
                                              AND actor_id='M5-EVALUATOR'
                                              AND revoked_at IS NULL
                                              AND absolute_expires_at>
                                                  clock_timestamp()
                                            """);

                                        Check(await True(admin,
                                            """
                                            SELECT count(*)=0
                                            FROM browser_session
                                            WHERE agency_id='AGY-A'
                                              AND actor_id='M5-EVALUATOR'
                                              AND revoked_at IS NULL
                                              AND absolute_expires_at>
                                                  clock_timestamp()
                                              AND last_seen_at+
                                                  interval '30 minutes'>
                                                  clock_timestamp()
                                            """),
                                            "Evaluator idle expiry not established.");

                                        securityStage=2;
                                    }
                                    else
                                    {
                                        throw new InvalidOperationException(
                                            "Unknown security checkpoint.");
                                    }
                                });

                            Check(
                                securityStage==2,
                                "Browser security checkpoints incomplete.");

                            Check(await True(admin,
                                "SELECT eisc_verify_audit_chain()"),
                                "Security qualification damaged audit chain.");

                            Console.WriteLine(
                                "M5_BROWSER_INTERACTIVE_SECURITY_PERSISTED_PASS");
                        }
                    }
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
                await VerifyM5EmergencyAccessAsync(
                    admin,password,origin,server,key);

                if (Environment.GetEnvironmentVariable(
                        "EISC_M5_BROWSER_EXCHANGE") is not null)
                {
                    await VerifyPacketBrowserAsync();
                }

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
