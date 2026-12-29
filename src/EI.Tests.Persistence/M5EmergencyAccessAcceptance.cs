using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5EmergencyAccessAsync(
        NpgsqlConnection admin,
        string password,
        string origin,
        X509Certificate2 server,
        byte[] key)
    {
        const string root="/api/workspace/emergency";
        const string grants=root+"/admin/grants";
        const string recipientGrants=root+"/grants";
        const string session="/api/auth/session";
        const string issuer="M5-EMERGENCY-ADMIN";
        const string recipient="M5-EMERGENCY-RECIPIENT";
        const string outsider="M5-EMERGENCY-OUTSIDER";
        const string browserRecipient="M5-EMERGENCY-BROWSER";

        var issuerPassword=LocalCredentialCrypto.NewToken();
        var recipientPassword=LocalCredentialCrypto.NewToken();
        var outsiderPassword=LocalCredentialCrypto.NewToken();
        var browserPassword=LocalCredentialCrypto.NewToken();

        var issuerSecret=LocalCredentialCrypto.NewTotpSecret();
        var recipientSecret=LocalCredentialCrypto.NewTotpSecret();
        var outsiderSecret=LocalCredentialCrypto.NewTotpSecret();
        var browserSecret=LocalCredentialCrypto.NewTotpSecret();

        try
        {
            async Task Provision(
                string actor,string username,string role,
                string loginPassword,byte[] secret)
            {
                await LocalAccountProvisioner.ProvisionAsync(
                    Connection("postgres",password),
                    Agency,actor,username,role,
                    loginPassword,secret,key);
            }

            await Provision(issuer,"m5-emergency-admin",
                "admin",issuerPassword,issuerSecret);

            await Provision(recipient,"m5-emergency-recipient",
                "coordinator",recipientPassword,recipientSecret);

            await Provision(outsider,"m5-emergency-outsider",
                "coordinator",outsiderPassword,outsiderSecret);

            await Provision(browserRecipient,"m5-emergency-browser",
                "coordinator",browserPassword,browserSecret);

            using var manager=CreateApiClient(
                new Uri(origin),server,null);

            using var reader=CreateApiClient(
                new Uri(origin),server,null);

            using var unrelated=CreateApiClient(
                new Uri(origin),server,null);

            using var anonymous=CreateApiClient(
                new Uri(origin),server,null);

            async Task<JsonElement> Send(
                HttpClient client,HttpMethod method,string path,
                HttpStatusCode expected,object? body=null,
                string? csrf=null,string? requestOrigin=null)
            {
                using var request=new HttpRequestMessage(method,path);

                request.Headers.TryAddWithoutValidation(
                    "X-EISC-Request","browser");

                if (method==HttpMethod.Post)
                {
                    request.Headers.TryAddWithoutValidation(
                        "Origin",requestOrigin??origin);

                    request.Content=JsonContent.Create(
                        body??new object(),options:ApiJson);
                }

                if (csrf is not null)
                    request.Headers.TryAddWithoutValidation(
                        "X-EISC-CSRF",csrf);

                using var response=await client.SendAsync(request);

                Check(response.StatusCode==expected,
                    $"Emergency endpoint {path}: expected {expected}, "+
                    $"received {response.StatusCode}.");

                Check(response.Headers.CacheControl?.NoStore==true,
                    "Emergency response cacheable.");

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
                var challenge=await Send(
                    client,HttpMethod.Post,"/api/auth/password",
                    HttpStatusCode.OK,
                    new {username,password=loginPassword});

                await Send(client,HttpMethod.Post,"/api/auth/mfa",
                    HttpStatusCode.OK,new {
                        challengeToken=challenge.GetProperty(
                            "challengeToken").GetString(),
                        code=M5Otp(secret,
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30)
                    });

                var identity=await Send(
                    client,HttpMethod.Get,session,HttpStatusCode.OK);

                Check(!identity.GetProperty("aiEnabled").GetBoolean(),
                    "AI unexpectedly enabled.");

                return identity.GetProperty("csrfToken").GetString()!;
            }

            var managerCsrf=await Login(manager,
                "m5-emergency-admin",issuerPassword,issuerSecret);

            var readerCsrf=await Login(reader,
                "m5-emergency-recipient",
                recipientPassword,recipientSecret);

            _=await Login(unrelated,
                "m5-emergency-outsider",
                outsiderPassword,outsiderSecret);

            object Body(string id,string target=recipient,
                int minutes=15,string reason="Urgent coordination coverage",
                string caseId="DEMO-001") =>
                new {
                    id,caseId,recipientId=target,
                    justification=reason,durationMinutes=minutes
                };

            async Task<long> Audit(string id,string action) =>
                Convert.ToInt64(await Scalar(admin,"""
                    SELECT count(*) FROM audit_event
                    WHERE target_kind='emergency_grant'
                        AND target_id=@id AND action=@action
                    """,("id",id),("action",action)));

            var id=Guid.NewGuid().ToString("N");
            var initial=await Count(admin,
                "SELECT count(*) FROM emergency_access_grant");

            await Send(anonymous,HttpMethod.Get,grants,
                HttpStatusCode.Unauthorized);

            await Send(reader,HttpMethod.Post,grants,
                HttpStatusCode.Forbidden,Body(id),readerCsrf);

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.Forbidden,Body(id));

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.Forbidden,Body(id),
                LocalCredentialCrypto.NewToken());

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.Forbidden,Body(id),
                managerCsrf,"https://example.invalid");

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.BadRequest,
                Body(id,issuer),managerCsrf);

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.BadRequest,
                Body(id,minutes:61),managerCsrf);

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.BadRequest,
                Body(id,minutes:0),managerCsrf);

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.BadRequest,
                Body(id,reason:"short"),managerCsrf);

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.Forbidden,
                Body(id,caseId:"UNASSIGNED"),managerCsrf);

            Check(await Count(admin,
                "SELECT count(*) FROM emergency_access_grant")==initial,
                "Rejected grant requests persisted.");

            Console.WriteLine("M5_EMERGENCY_ADMISSION_SECURITY_PASS");

            // Case assignments share the administrator boundary.
            const string access="/api/admin/cases/DEMO-001/assignments";
            var accessBody=new {
                id=Guid.NewGuid().ToString("N"),
                scope="documents_review",accountId=recipient
            };
            var accessBefore=await Count(admin,
                "SELECT count(*) FROM assignment");

            await Send(anonymous,HttpMethod.Get,access,
                HttpStatusCode.Unauthorized);
            await Send(reader,HttpMethod.Get,access,
                HttpStatusCode.Forbidden);
            await Send(reader,HttpMethod.Post,access,
                HttpStatusCode.Forbidden,accessBody,readerCsrf);
            await Send(manager,HttpMethod.Post,access,
                HttpStatusCode.Forbidden,accessBody);
            await Send(manager,HttpMethod.Post,access,
                HttpStatusCode.Forbidden,accessBody,
                managerCsrf,"https://example.invalid");
            await Send(manager,HttpMethod.Post,access,
                HttpStatusCode.BadRequest,
                new { accessBody.id,scope="events",accountId=recipient },
                managerCsrf);
            await Send(manager,HttpMethod.Post,access,
                HttpStatusCode.Conflict,accessBody,managerCsrf);
            await Send(manager,HttpMethod.Get,
                "/api/admin/cases/UNKNOWN/assignments",
                HttpStatusCode.Forbidden);

            var accessView=await Send(manager,HttpMethod.Get,access,
                HttpStatusCode.OK);

            Check(accessView.EnumerateObject().Select(x=>x.Name).Order()
                    .SequenceEqual(new[] { "assignments","billers","caseId",
                        "coordinatorId","evaluators","reviewers","status" })
                && await Count(admin,"SELECT count(*) FROM assignment")
                    ==accessBefore,
                "Case assignment boundary failed.");

            Console.WriteLine("M5_CASE_ACCESS_BROWSER_BOUNDARY_PASS");

            var body=Body(id);

            var created=await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.OK,body,managerCsrf);

            Check(created.GetProperty("id").GetString()==id
                && created.GetProperty("recipientId").GetString()==recipient
                && created.GetProperty("scope").GetString()
                    =="coordination_summary"
                && created.GetProperty("state").GetString()=="active",
                "Incorrect persisted grant.");

            var repeats=await Task.WhenAll(
                Enumerable.Range(0,3).Select(_ =>
                    Send(manager,HttpMethod.Post,grants,
                        HttpStatusCode.OK,body,managerCsrf)));

            Check(repeats.All(x =>
                x.GetProperty("id").GetString()==id),
                "Identical grant retry failed.");

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.Conflict,
                Body(id,minutes:20),managerCsrf);

            Check(await Count(admin,
                "SELECT count(*) FROM emergency_access_grant")==initial+1
                && await Audit(id,"emergency_grant_created")==1,
                "Grant creation was not exactly once.");

            var available=await Send(reader,HttpMethod.Get,
                recipientGrants,HttpStatusCode.OK);

            Check(available.EnumerateArray().Any(x =>
                x.GetProperty("id").GetString()==id),
                "Recipient grant absent.");

            var hidden=await Send(unrelated,HttpMethod.Get,
                recipientGrants,HttpStatusCode.OK);

            Check(hidden.GetArrayLength()==0,
                "Unrelated account received grant list.");

            await Send(unrelated,HttpMethod.Get,
                recipientGrants+"/"+id,HttpStatusCode.Forbidden);

            await Send(manager,HttpMethod.Get,
                recipientGrants+"/"+id,HttpStatusCode.Forbidden);

            await Send(reader,HttpMethod.Get,grants,
                HttpStatusCode.Forbidden);

            await Send(reader,HttpMethod.Get,
                "/api/workspace/cases/DEMO-001/coordinator",
                HttpStatusCode.Forbidden);

            await Send(reader,HttpMethod.Get,
                "/api/workspace/cases/DEMO-001/evaluation",
                HttpStatusCode.Forbidden);

            await Send(reader,HttpMethod.Get,
                "/api/workspace/billing/lines/M3-ORIGINAL",
                HttpStatusCode.Forbidden);

            var assignmentsBefore=await Count(admin,
                "SELECT count(*) FROM assignment");

            var eventsBefore=await Count(admin,
                "SELECT count(*) FROM event");

            var tasksBefore=await Count(admin,
                "SELECT count(*) FROM task");

            var summaries=await Task.WhenAll(
                Enumerable.Range(0,3).Select(_ =>
                    Send(reader,HttpMethod.Get,
                        recipientGrants+"/"+id,HttpStatusCode.OK)));

            string[] expectedFields=[
                "grantId","caseId","referralDate","status",
                "expiresAt","knownAt","deadlines"
            ];

            foreach (var summary in summaries)
            {
                Check(summary.GetProperty("grantId").GetString()==id
                    && summary.GetProperty("caseId").GetString()=="DEMO-001",
                    "Incorrect restricted summary.");

                Check(summary.EnumerateObject()
                    .Select(x=>x.Name).Order()
                    .SequenceEqual(expectedFields.Order()),
                    "Unexpected restricted summary disclosure.");

                foreach (var deadline in summary
                    .GetProperty("deadlines").EnumerateArray())
                {
                    Check(deadline.EnumerateObject().Count()==5
                        && deadline.GetProperty("kind").GetString()
                            is "confirm_first_visit" or "coordinator_followup"
                        && deadline.GetProperty("status").GetString()!="closed",
                        "Restricted deadline scope exceeded.");
                }
            }

            Check(await Audit(id,"emergency_access_used")==3,
                "Each successful read must have one audit event.");

            Check(await Count(admin,"SELECT count(*) FROM assignment")
                    ==assignmentsBefore
                && await Count(admin,"SELECT count(*) FROM event")
                    ==eventsBefore
                && await Count(admin,"SELECT count(*) FROM task")
                    ==tasksBefore,
                "Emergency reads changed clinical business state.");

            Console.WriteLine("M5_EMERGENCY_RESTRICTED_READ_AUDIT_PASS");

            await using (var runtime=new NpgsqlConnection(
                Connection("eisc_m2_probe",password)))
            {
                await runtime.OpenAsync();

                await Execute(runtime,
                    "SELECT set_config('eisc.agency_id','AGY-B',false)");

                Check(await Count(runtime,
                    "SELECT count(*) FROM emergency_access_grant")==0,
                    "Cross-agency grant leakage.");

                await Execute(runtime,
                    "SELECT set_config('eisc.agency_id','AGY-A',false)");

                Check(!await True(runtime,"""
                    SELECT has_table_privilege(current_user,
                        'emergency_access_grant','DELETE')
                        OR has_table_privilege(current_user,
                        'emergency_access_grant','TRUNCATE')
                        OR has_column_privilege(current_user,
                        'emergency_access_grant','expires_at','UPDATE')
                    """),
                    "Runtime may rewrite emergency history.");
            }

            Console.WriteLine("M5_EMERGENCY_TENANT_HISTORY_GUARD_PASS");

            await Send(reader,HttpMethod.Post,
                grants+"/"+id+"/revoke",HttpStatusCode.Forbidden,
                new object(),readerCsrf);

            var revoked=await Send(manager,HttpMethod.Post,
                grants+"/"+id+"/revoke",HttpStatusCode.OK,
                new object(),managerCsrf);

            Check(revoked.GetProperty("disposition").GetString()=="revoked",
                "Revocation not retained.");

            await Send(manager,HttpMethod.Post,
                grants+"/"+id+"/revoke",HttpStatusCode.OK,
                new object(),managerCsrf);

            await Send(reader,HttpMethod.Get,recipientGrants+"/"+id,
                HttpStatusCode.Forbidden);

            Check(await Audit(id,"emergency_grant_revoked")==1
                && await Audit(id,"emergency_access_used")==3,
                "Revocation or denied-read audit counts incorrect.");

            Console.WriteLine("M5_EMERGENCY_REVOCATION_PASS");

            var expiryId=Guid.NewGuid().ToString("N");

            var expiring=await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.OK,
                Body(expiryId,minutes:1),managerCsrf);

            var expiry=expiring.GetProperty("expiresAt")
                .GetDateTimeOffset();

            await Send(reader,HttpMethod.Get,
                recipientGrants+"/"+expiryId,HttpStatusCode.OK);

            // Use actual server time and the real expiry worker.
            // No fabricated disposition or shortened database dates.
            using (var limit=new CancellationTokenSource(
                TimeSpan.FromSeconds(100)))
            {
                while (await Audit(
                    expiryId,"emergency_grant_expired")==0)
                {
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(500),limit.Token);
                }
            }

            Check(DateTimeOffset.UtcNow>=expiry
                && await Audit(expiryId,"emergency_grant_expired")==1,
                "Automatic expiry disposition incorrect.");

            await Send(reader,HttpMethod.Get,
                recipientGrants+"/"+expiryId,HttpStatusCode.Forbidden);

            Check(await Audit(expiryId,"emergency_access_used")==1,
                "Expired read was admitted.");

            Console.WriteLine("M5_EMERGENCY_AUTOMATIC_EXPIRY_PASS");

            var invalidatedId=Guid.NewGuid().ToString("N");

            await Send(manager,HttpMethod.Post,grants,
                HttpStatusCode.OK,Body(invalidatedId),managerCsrf);

            await Execute(admin,"""
                UPDATE user_account
                SET disabled_at=clock_timestamp()
                WHERE agency_id='AGY-A'
                    AND id='M5-EMERGENCY-RECIPIENT'
                """);

            await Send(reader,HttpMethod.Get,
                recipientGrants+"/"+invalidatedId,
                HttpStatusCode.Unauthorized);

            await Execute(admin,"""
                UPDATE user_account SET disabled_at=NULL
                WHERE agency_id='AGY-A'
                    AND id='M5-EMERGENCY-RECIPIENT'
                """);

            Check(await Scalar(admin,"""
                SELECT disposition FROM emergency_access_grant
                WHERE agency_id='AGY-A' AND id=@id
                """,("id",invalidatedId)) is string disposition
                && disposition=="account_invalidated"
                && await Audit(invalidatedId,
                    "emergency_grant_invalidated")==1,
                "Account lifecycle did not permanently invalidate grant.");

            using var reenrolled=CreateApiClient(
                new Uri(origin),server,null);

            _=await Login(reenrolled,
                "m5-emergency-recipient",
                recipientPassword,recipientSecret);

            await Send(reenrolled,HttpMethod.Get,
                recipientGrants+"/"+invalidatedId,
                HttpStatusCode.Forbidden);

            Console.WriteLine("M5_EMERGENCY_ACCOUNT_INVALIDATION_PASS");

            if (Environment.GetEnvironmentVariable(
                "EISC_M5_BROWSER_EXCHANGE") is not null)
            {
                await VerifyM5BrowserJourneyAsync(
                    "emergency-admin",origin,
                    "m5-emergency-admin",
                    issuerPassword,issuerSecret);

                var browserGrant=await Scalar(admin,"""
                    SELECT id FROM emergency_access_grant
                    WHERE agency_id='AGY-A'
                        AND recipient_id='M5-EMERGENCY-BROWSER'
                        AND disposition IS NULL
                    """) as string;

                Check(browserGrant is not null,
                    "Browser-issued emergency grant not persisted.");

                Check(await Audit(browserGrant!,
                    "emergency_grant_created")==1,
                    "Browser issuance audit missing.");

                await VerifyM5BrowserJourneyAsync(
                    "emergency-recipient",origin,
                    "m5-emergency-browser",
                    browserPassword,browserSecret);

                Check(await Audit(browserGrant!,
                    "emergency_access_used")==1,
                    "Browser summary read audit missing.");

                await VerifyM5BrowserJourneyAsync(
                    "emergency-revoke",origin,
                    "m5-emergency-admin",
                    issuerPassword,issuerSecret);

                Check(await Audit(browserGrant!,
                    "emergency_grant_revoked")==1,
                    "Browser revocation audit missing.");

                Check(await Scalar(admin,"""
                    SELECT disposition FROM emergency_access_grant
                    WHERE agency_id='AGY-A' AND id=@id
                    """,("id",browserGrant!)) is string terminal
                    && terminal=="revoked",
                    "Browser revocation not persisted.");

                Console.WriteLine(
                    "M5_EMERGENCY_BROWSER_PERSISTED_PASS");
            }

            Check(await True(admin,
                "SELECT eisc_verify_audit_chain()"),
                "Emergency access damaged audit chain.");

            Console.WriteLine(
                "M5_EMERGENCY_ACCESS_ACCEPTANCE_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(issuerSecret);
            CryptographicOperations.ZeroMemory(recipientSecret);
            CryptographicOperations.ZeroMemory(outsiderSecret);
            CryptographicOperations.ZeroMemory(browserSecret);
        }
    }
}
