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
    private static async Task VerifyM5EmergencyLifecycleAsync(
        NpgsqlConnection admin,string password)
    {
        const string issuer="M5-EL-ADMIN";
        const string recipient="M5-EL-RECIPIENT";
        const string issuerName="m5-el-admin";
        const string recipientName="m5-el-recipient";

        const string grants="/api/workspace/emergency/admin/grants";
        const string reads="/api/workspace/emergency/grants";
        const string session="/api/auth/session";

        var issuerPassword=LocalCredentialCrypto.NewToken();
        var recipientPassword=LocalCredentialCrypto.NewToken();

        var issuerSecret=LocalCredentialCrypto.NewTotpSecret();
        var recipientSecret=LocalCredentialCrypto.NewTotpSecret();

        var key=RandomNumberGenerator.GetBytes(32);

        var directory=Path.Combine(
            Path.GetTempPath(),
            "eisc-emergency-lifecycle-"+Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        var previousSteps=new Dictionary<string,long>();

        try
        {
            await LocalAccountProvisioner.ProvisionAsync(
                Connection("postgres",password),
                Agency,issuer,issuerName,"admin",
                issuerPassword,issuerSecret,key);

            await LocalAccountProvisioner.ProvisionAsync(
                Connection("postgres",password),
                Agency,recipient,recipientName,"coordinator",
                recipientPassword,recipientSecret,key);

            var keyPath=Path.Combine(directory,"totp.key");
            await File.WriteAllBytesAsync(keyPath,key);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath,
                    UnixFileMode.UserRead|UnixFileMode.UserWrite);

            using var server=CreateApiCertificate(
                "CN=127.0.0.1",true);

            using var certificate=CreateApiCertificate(
                "CN=EISC synthetic emergency lifecycle",false);

            var pfx=Path.Combine(directory,"server.pfx");
            var bindings=Path.Combine(directory,"bindings.json");
            var pfxPassword=LocalCredentialCrypto.NewToken();

            await File.WriteAllBytesAsync(
                pfx,server.Export(
                    X509ContentType.Pfx,pfxPassword));

            await File.WriteAllTextAsync(
                bindings,JsonSerializer.Serialize(
                    new[] {
                        new ClientCertificateBinding(
                            Pin(certificate),issuer)
                    },ApiJson));

            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var origin="https://127.0.0.1:"+port;

            string[] arguments=[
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
                "--BrowserAuth:DataMode=synthetic"
            ];

            HttpClient Client() =>
                CreateApiClient(new Uri(origin),server,null);

            async Task RunHost(Func<Task> exercise)
            {
                await using var host=ApiHost.Build(arguments);

                using var start=new CancellationTokenSource(
                    TimeSpan.FromSeconds(30));

                await host.StartAsync(start.Token);

                try
                {
                    await exercise();
                }
                finally
                {
                    using var stop=new CancellationTokenSource(
                        TimeSpan.FromSeconds(10));

                    await host.StopAsync(stop.Token);
                }
            }

            async Task<JsonElement> Send(
                HttpClient client,HttpMethod method,string path,
                HttpStatusCode expected,object? body=null,
                string? csrf=null)
            {
                using var request=new HttpRequestMessage(
                    method,path);

                request.Headers.TryAddWithoutValidation(
                    "X-EISC-Request","browser");

                if (method==HttpMethod.Post)
                {
                    request.Headers.TryAddWithoutValidation(
                        "Origin",origin);

                    request.Content=JsonContent.Create(
                        body??new object(),options:ApiJson);
                }

                if (csrf is not null)
                    request.Headers.TryAddWithoutValidation(
                        "X-EISC-CSRF",csrf);

                using var response=await client.SendAsync(request);

                Check(response.StatusCode==expected,
                    $"Lifecycle endpoint {path}: expected "+
                    $"{expected}, received {response.StatusCode}.");

                Check(response.Headers.CacheControl?.NoStore==true,
                    "Lifecycle response was cacheable.");

                if (expected!=HttpStatusCode.OK)
                    return default;

                using var json=JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync());

                return json.RootElement.Clone();
            }

            async Task<string> Login(
                HttpClient client,string username,
                string loginPassword,byte[] secret)
            {
                // Wait for a fresh TOTP counter when authenticating
                // the same account again. Never reset replay state.
                using var limit=new CancellationTokenSource(
                    TimeSpan.FromSeconds(40));

                while (true)
                {
                    var seconds=DateTimeOffset.UtcNow
                        .ToUnixTimeSeconds();

                    var step=seconds/30;

                    if ((!previousSteps.TryGetValue(
                            username,out var previous)
                            || step>previous)
                        && seconds%30<=23)
                        break;

                    await Task.Delay(
                        TimeSpan.FromMilliseconds(500),
                        limit.Token);
                }

                var challenge=await Send(
                    client,HttpMethod.Post,"/api/auth/password",
                    HttpStatusCode.OK,
                    new {username,password=loginPassword});

                var counter=DateTimeOffset.UtcNow
                    .ToUnixTimeSeconds()/30;

                await Send(
                    client,HttpMethod.Post,"/api/auth/mfa",
                    HttpStatusCode.OK,
                    new {
                        challengeToken=challenge.GetProperty(
                            "challengeToken").GetString(),
                        code=M5Otp(secret,counter)
                    });

                previousSteps[username]=counter;

                var identity=await Send(
                    client,HttpMethod.Get,session,
                    HttpStatusCode.OK);

                Check(!identity.GetProperty(
                    "aiEnabled").GetBoolean(),"AI enabled.");

                return identity.GetProperty(
                    "csrfToken").GetString()!;
            }

            object Body(string id) => new {
                id,
                caseId="DEMO-001",
                recipientId=recipient,
                justification="Synthetic emergency lifecycle coverage",
                durationMinutes=30
            };

            async Task<long> Audit(string id,string action) =>
                Convert.ToInt64(await Scalar(admin,"""
                    SELECT count(*) FROM audit_event
                    WHERE agency_id='AGY-A'
                      AND target_kind='emergency_grant'
                      AND target_id=@id AND action=@action
                    """,("id",id),("action",action)));

            async Task<string> Create(
                HttpClient client,string csrf)
            {
                var id=Guid.NewGuid().ToString("N");

                var result=await Send(client,HttpMethod.Post,
                    grants,HttpStatusCode.OK,Body(id),csrf);

                Check(result.GetProperty("id").GetString()==id
                    && result.GetProperty("state").GetString()=="active",
                    "Active lifecycle grant not created.");

                Check(await Audit(id,"emergency_grant_created")==1,
                    "Lifecycle creation audit incorrect.");

                return id;
            }

            async Task RequireTerminal(
                string id,string disposition,string action)
            {
                Check(await Scalar(admin,"""
                    SELECT disposition FROM emergency_access_grant
                    WHERE agency_id='AGY-A' AND id=@id
                    """,("id",id)) is string state
                    && state==disposition,
                    "Grant terminal disposition not retained.");

                Check(await Audit(id,action)==1,
                    "Terminal grant audit was not exactly once.");
            }

            string activeId="";
            string revokedId="";

            // Host instance one: create and exercise two grants.
            await RunHost(async () =>
            {
                using var manager=Client();
                using var reader=Client();

                var managerCsrf=await Login(manager,issuerName,
                    issuerPassword,issuerSecret);

                _=await Login(reader,recipientName,
                    recipientPassword,recipientSecret);

                activeId=await Create(manager,managerCsrf);
                revokedId=await Create(manager,managerCsrf);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+activeId,HttpStatusCode.OK);

                await Send(manager,HttpMethod.Post,
                    grants+"/"+revokedId+"/revoke",
                    HttpStatusCode.OK,new object(),managerCsrf);

                await RequireTerminal(revokedId,"revoked",
                    "emergency_grant_revoked");

                Check(await Audit(
                    activeId,"emergency_access_used")==1,
                    "Initial use audit missing.");
            });

            // Host instance two: new DI graph, new application
            // services, new HTTP clients and fresh authentication.
            await RunHost(async () =>
            {
                using var manager=Client();
                using var reader=Client();

                var managerCsrf=await Login(manager,issuerName,
                    issuerPassword,issuerSecret);

                _=await Login(reader,recipientName,
                    recipientPassword,recipientSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+activeId,HttpStatusCode.OK);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+revokedId,HttpStatusCode.Forbidden);

                await Send(manager,HttpMethod.Post,
                    grants,HttpStatusCode.OK,
                    Body(activeId),managerCsrf);

                Check(await Audit(
                    activeId,"emergency_grant_created")==1
                    && await Audit(
                        activeId,"emergency_access_used")==2,
                    "Restart duplicated or lost grant history.");

                await RequireTerminal(revokedId,"revoked",
                    "emergency_grant_revoked");

                Console.WriteLine(
                    "M5_EMERGENCY_HOST_RESTART_PASS");

                // Recipient role removal and restoration.
                await Execute(admin,"""
                    UPDATE user_account SET roles=ARRAY['evaluator']
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-RECIPIENT'
                    """);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+activeId,
                    HttpStatusCode.Unauthorized);

                await Execute(admin,"""
                    UPDATE user_account SET roles=ARRAY['coordinator']
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-RECIPIENT'
                    """);

                _=await Login(reader,recipientName,
                    recipientPassword,recipientSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+activeId,HttpStatusCode.Forbidden);

                await RequireTerminal(
                    activeId,"account_invalidated",
                    "emergency_grant_invalidated");

                Console.WriteLine(
                    "M5_EMERGENCY_RECIPIENT_ROLE_LIFECYCLE_PASS");

                // Recipient credential recovery must not
                // resurrect grants issued before recovery.
                var recipientCredentialId=
                    await Create(manager,managerCsrf);

                recipientPassword=LocalCredentialCrypto.NewToken();

                CryptographicOperations.ZeroMemory(recipientSecret);
                recipientSecret=LocalCredentialCrypto.NewTotpSecret();

                await LocalAccountProvisioner.ProvisionAsync(
                    Connection("postgres",password),
                    Agency,recipient,recipientName,null,
                    recipientPassword,recipientSecret,key);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+recipientCredentialId,
                    HttpStatusCode.Unauthorized);

                _=await Login(reader,recipientName,
                    recipientPassword,recipientSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+recipientCredentialId,
                    HttpStatusCode.Forbidden);

                await RequireTerminal(
                    recipientCredentialId,"account_invalidated",
                    "emergency_grant_invalidated");

                Console.WriteLine(
                    "M5_EMERGENCY_RECIPIENT_CREDENTIAL_LIFECYCLE_PASS");

                // Issuer authority removed: recipient must
                // immediately lose access to that grant.
                var issuerRoleId=await Create(
                    manager,managerCsrf);

                await Execute(admin,"""
                    UPDATE user_account SET roles=ARRAY['supervisor']
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-ADMIN'
                    """);

                await Send(manager,HttpMethod.Get,session,
                    HttpStatusCode.Unauthorized);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+issuerRoleId,
                    HttpStatusCode.Forbidden);

                await Execute(admin,"""
                    UPDATE user_account SET roles=ARRAY['admin']
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-ADMIN'
                    """);

                managerCsrf=await Login(manager,issuerName,
                    issuerPassword,issuerSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+issuerRoleId,
                    HttpStatusCode.Forbidden);

                await RequireTerminal(
                    issuerRoleId,"account_invalidated",
                    "emergency_grant_invalidated");

                Console.WriteLine(
                    "M5_EMERGENCY_ISSUER_ROLE_LIFECYCLE_PASS");

                // Issuer credential recovery also permanently
                // invalidates grants issued before recovery.
                var issuerCredentialId=await Create(
                    manager,managerCsrf);

                issuerPassword=LocalCredentialCrypto.NewToken();

                CryptographicOperations.ZeroMemory(issuerSecret);
                issuerSecret=LocalCredentialCrypto.NewTotpSecret();

                await LocalAccountProvisioner.ProvisionAsync(
                    Connection("postgres",password),
                    Agency,issuer,issuerName,null,
                    issuerPassword,issuerSecret,key);

                await Send(manager,HttpMethod.Get,session,
                    HttpStatusCode.Unauthorized);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+issuerCredentialId,
                    HttpStatusCode.Forbidden);

                managerCsrf=await Login(manager,issuerName,
                    issuerPassword,issuerSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+issuerCredentialId,
                    HttpStatusCode.Forbidden);

                await RequireTerminal(
                    issuerCredentialId,"account_invalidated",
                    "emergency_grant_invalidated");

                Console.WriteLine(
                    "M5_EMERGENCY_ISSUER_CREDENTIAL_LIFECYCLE_PASS");

                // Issuer disablement and subsequent restoration.
                var disabledIssuerId=await Create(
                    manager,managerCsrf);

                await Execute(admin,"""
                    UPDATE user_account SET disabled_at=clock_timestamp()
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-ADMIN'
                    """);

                await Send(manager,HttpMethod.Get,session,
                    HttpStatusCode.Unauthorized);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+disabledIssuerId,
                    HttpStatusCode.Forbidden);

                await Execute(admin,"""
                    UPDATE user_account SET disabled_at=NULL
                    WHERE agency_id='AGY-A'
                      AND id='M5-EL-ADMIN'
                    """);

                _=await Login(manager,issuerName,
                    issuerPassword,issuerSecret);

                await Send(reader,HttpMethod.Get,
                    reads+"/"+disabledIssuerId,
                    HttpStatusCode.Forbidden);

                await RequireTerminal(
                    disabledIssuerId,"account_invalidated",
                    "emergency_grant_invalidated");

                Console.WriteLine(
                    "M5_EMERGENCY_ISSUER_DISABLE_LIFECYCLE_PASS");

                var remaining=await Send(
                    reader,HttpMethod.Get,reads,HttpStatusCode.OK);

                Check(remaining.GetArrayLength()==0,
                    "Invalidated emergency grants remained active.");

                Check(await True(admin,
                    "SELECT eisc_verify_audit_chain()"),
                    "Emergency lifecycle damaged audit integrity.");

                Console.WriteLine(
                    "M5_EMERGENCY_LIFECYCLE_ACCEPTANCE_PASS");
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(issuerSecret);
            CryptographicOperations.ZeroMemory(recipientSecret);
            Directory.Delete(directory,true);
        }
    }
}
