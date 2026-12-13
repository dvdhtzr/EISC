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

                        var eInitial = await QRead(eClient,ePath);
                        var eDecision = eInitial.GetProperty("decision");

                        Check(eDecision.GetProperty("blocked").GetBoolean()
                            && eDecision.GetProperty("reason").GetString()
                                =="missing_signed_health_evidence"
                            && eDecision.GetProperty("followupOwnerId").GetString()
                                =="OSC-001",
                            "Missing verified health evidence did not block packet.");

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

                        Check(eScoped.GetProperty("decision")
                            .GetProperty("blocked").GetBoolean(),
                            "Consent scope incorrectly satisfied health evidence.");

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

                        await LocalAccountProvisioner.ProvisionAsync(
                            Connection("postgres",password),Agency,
                            "M5-EVAL-REVIEWER","m5-eval-reviewer","supervisor",
                            LocalCredentialCrypto.NewToken(),billerSecret,key);

                        var eFixture = System.Text.Encoding.UTF8.GetBytes(
                            "Disposable fictional M5 health evidence fixture.");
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

                        await Execute(admin,"""
                            INSERT INTO assignment(
                                agency_id,id,case_id,agency_user_id,role,scope,
                                "start",approver_id,created_by,created_at)
                            VALUES('AGY-A','M5-EVAL-REVIEW-ASSIGN','DEMO-001',
                                'M5-EVAL-REVIEWER','supervisor','documents_review',
                                clock_timestamp(),'OSC-001','SYNTHETIC-TEST',
                                clock_timestamp());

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

                        Console.WriteLine("M5_EVALUATION_VERIFIED_EVIDENCE_PASS");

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

                        await Expect(Send(eClient,HttpMethod.Get,rPath),
                            HttpStatusCode.Forbidden,"Evaluator recovery access.");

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
                                    == uiEvents + 2 &&
                                await Count(admin,
                                    "SELECT count(*) FROM task")
                                    == uiTasks + 1,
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

                            Console.WriteLine(
                                "M5_BROWSER_COORDINATOR_PERSISTED_PASS");
                        }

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
