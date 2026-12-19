using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task<string?> VerifyM5TemporaryCoverageBrowserReadAsync(string password,
        string recipientPassword,byte[] recipientSecret,byte[] key,string primaryPassword,byte[] primarySecret,
        string caseId,string proposalId,string taskId,Func<Task> invalidate,
        Func<Task> revokePrimaryScope,Func<Task> restorePrimaryScope,Func<string,Task> supervision)
    {
        string? renderedReportKey=null;
        var dir=Path.Combine(Path.GetTempPath(),"eisc-coverage-browser-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var keyPath=Path.Combine(dir,"totp.key");
            await File.WriteAllBytesAsync(keyPath,key);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath,UnixFileMode.UserRead|UnixFileMode.UserWrite);

            using var server=CreateApiCertificate("CN=127.0.0.1",true);
            using var certificate=CreateApiCertificate("CN=EISC synthetic coverage",false);
            var pfx=Path.Combine(dir,"server.pfx");
            var bindings=Path.Combine(dir,"bindings.json");
            var pfxPassword=LocalCredentialCrypto.NewToken();
            await File.WriteAllBytesAsync(pfx,server.Export(X509ContentType.Pfx,pfxPassword));
            await File.WriteAllTextAsync(bindings,JsonSerializer.Serialize(
                new[]{new ClientCertificateBinding(Pin(certificate),"R34-COVERAGE-TARGET")},ApiJson));
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var origin="https://127.0.0.1:"+port;

            var browserMode=Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE") is not null;
            if (browserMode)
                Check(Environment.GetEnvironmentVariable("EISC_M5_WEB_ROOT")=="/ui",
                    "Compiled coverage browser application required.");
            await using var app=ApiHost.Build([
                "--environment=Production","--Features:AiEnabled=false","--Agency:Id="+Agency,
                "--ConnectionStrings:RuntimeDb="+Connection("eisc_m2_probe",password),
                "--Api:ServerCertificatePath="+pfx,"--Api:ServerCertificatePassword="+pfxPassword,
                "--Api:ClientBindingsPath="+bindings,"--Api:BindAddress=127.0.0.1","--Api:Port="+port,
                "--BrowserAuth:Enabled=true","--BrowserAuth:Origin="+origin,
                "--BrowserAuth:KeyPath="+keyPath,"--BrowserAuth:DataMode=synthetic",
                ..(browserMode ? new[]{"--BrowserAuth:WebRoot=/ui"} : Array.Empty<string>())]);
            using var startup=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await app.StartAsync(startup.Token);
            try
            {
                var path="/api/workspace/cases/"+Uri.EscapeDataString(caseId)+"/temporary-coverage";
                using var anonymous=CreateApiClient(new Uri(origin),server,null);
                anonymous.DefaultRequestHeaders.Add("X-EISC-Request","browser");
                using(var denied=await anonymous.GetAsync(path))
                    Check(denied.StatusCode==HttpStatusCode.Unauthorized,
                        "Anonymous coverage lookup admitted.");

                using var client=CreateApiClient(new Uri(origin),server,null);
                client.DefaultRequestHeaders.Add("X-EISC-Request","browser");
                client.DefaultRequestHeaders.Add("Origin",origin);
                using var begin=await client.PostAsJsonAsync("/api/auth/password",new {
                    username="r34-coverage-target",password=recipientPassword });
                Check(begin.StatusCode==HttpStatusCode.OK,"Coverage recipient password admission failed.");
                using var challenge=JsonDocument.Parse(await begin.Content.ReadAsStringAsync());
                using var finish=await client.PostAsJsonAsync("/api/auth/mfa",new {
                    challengeToken=challenge.RootElement.GetProperty("challengeToken").GetString(),
                    code=M5Otp(recipientSecret,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30) });
                Check(finish.StatusCode==HttpStatusCode.OK,"Coverage recipient MFA admission failed.");

                using var response=await client.GetAsync(path);
                Check(response.StatusCode==HttpStatusCode.OK &&
                    response.Content.Headers.ContentType?.MediaType=="application/json" &&
                    response.Headers.CacheControl?.NoStore==true,
                    "Current coverage read was not protected JSON.");
                using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var value=json.RootElement;
                Check(value.GetProperty("status").GetString()=="active_task_coverage" &&
                    value.GetProperty("caseId").GetString()==caseId &&
                    value.GetProperty("proposalId").GetString()==proposalId &&
                    value.GetProperty("tasks").GetArrayLength()==1 &&
                    value.GetProperty("tasks")[0].GetProperty("taskId").GetString()==taskId &&
                    value.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                        new[]{"caseId","endsAt","proposalId","startsAt","status","tasks"}.Order()),
                    "Coverage browser projected more or less than the exact authorized task metadata.");
                Check(value.GetProperty("tasks")[0].EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                    new[]{"taskId","kind","originalDueAt","originalDeadlineBasis","priorOwnerId"}.Order()),
                    "Coverage browser disclosed additional task fields.");
                using var other=await client.GetAsync("/api/workspace/cases/R34-AMBIG/temporary-coverage");
                using var ordinary=await client.GetAsync("/api/workspace/cases/"+Uri.EscapeDataString(caseId)+"/coordinator");
                Check(other.StatusCode==HttpStatusCode.Forbidden && ordinary.StatusCode==HttpStatusCode.Forbidden,
                    "Coverage browser granted unrelated or ordinary case access.");
                Console.WriteLine("M5_R34D2C5A_PROTECTED_COVERAGE_READ_PASS");

                // Exercise the browser recovery protocol without ordinary case assignment.
                using var identityResponse=await client.GetAsync("/api/auth/session");
                Check(identityResponse.StatusCode==HttpStatusCode.OK,"Coverage session unavailable.");
                using var identity=JsonDocument.Parse(await identityResponse.Content.ReadAsStringAsync());
                var csrf=identity.RootElement.GetProperty("csrfToken").GetString()!;
                var mutationPath=path+"/"+Uri.EscapeDataString(proposalId)+"/tasks/"+
                    Uri.EscapeDataString(taskId)+"/report";
                const string recovery="/api/workspace/recovery";
                var reportKey=Guid.NewGuid().ToString("N");
                var occurred=DateTimeOffset.UtcNow;
                var payload=new {
                    activity="written_update",occurredAt=occurred,
                    summary="Synthetic browser delegated update.",
                    nextAction="Primary coordinator to review.",retryAt=(DateTimeOffset?)null
                };
                async Task<HttpResponseMessage> Post(string target,object body,string requestKey,
                    string version="new",bool withCsrf=true)
                {
                    using var request=new HttpRequestMessage(HttpMethod.Post,target);
                    request.Headers.Add("Idempotency-Key",requestKey);
                    request.Headers.Add("If-Match",$"\"{version}\"");
                    if (withCsrf) request.Headers.Add("X-EISC-CSRF",csrf);
                    request.Content=JsonContent.Create(body);
                    return await client.SendAsync(request);
                }
                async Task Expect(string target,object body,string requestKey,HttpStatusCode expected,
                    string version="new",bool withCsrf=true)
                {
                    using var result=await Post(target,body,requestKey,version,withCsrf);
                    Check(result.StatusCode==expected,
                        $"Delegated recovery expected {expected}, received {result.StatusCode}.");
                }
                var envelope=new {path=mutationPath,payload};
                await Expect(recovery+"/prepare",envelope,reportKey,HttpStatusCode.Forbidden,withCsrf:false);
                await Expect(recovery+"/prepare",envelope,reportKey,HttpStatusCode.BadRequest,"1");
                await Expect(recovery+"/prepare",new {path=mutationPath+"/close",payload},reportKey,HttpStatusCode.BadRequest);
                await Expect(recovery+"/prepare",new {path=path+"/wrong/tasks/"+taskId+"/report",payload},
                    reportKey,HttpStatusCode.Forbidden);
                await Expect(recovery+"/prepare",new {path=path+"/"+proposalId+"/tasks/wrong/report",payload},
                    reportKey,HttpStatusCode.Forbidden);
                await Expect(recovery+"/prepare",new {path=mutationPath,payload=new {
                    payload.activity,payload.occurredAt,payload.summary,payload.nextAction,payload.retryAt,
                    participantId="not-disclosed"
                }},reportKey,HttpStatusCode.BadRequest);
                await Expect(recovery+"/prepare",envelope,reportKey,HttpStatusCode.OK);
                await Expect(recovery+"/prepare",envelope,Guid.NewGuid().ToString("N"),HttpStatusCode.Conflict);
                await Expect(recovery+"/acknowledge",new {},reportKey,HttpStatusCode.Conflict);
                async Task<string> ExecuteReport()
                {
                    using var result=await Post(recovery+"/execute",new {},reportKey);
                    Check(result.StatusCode==HttpStatusCode.OK && result.Headers.CacheControl?.NoStore==true,
                        "Delegated browser execution did not return a protected receipt.");
                    var receipt=await result.Content.ReadAsStringAsync();
                    using var parsed=JsonDocument.Parse(receipt);
                    Check(parsed.RootElement.GetProperty("reportId").GetString()==reportKey &&
                        parsed.RootElement.GetProperty("proposalId").GetString()==proposalId &&
                        parsed.RootElement.GetProperty("taskId").GetString()==taskId &&
                        parsed.RootElement.GetProperty("status").GetString()=="reported_for_primary_review",
                        "Delegated report receipt mismatch.");
                    return receipt;
                }
                var firstReceipt=await ExecuteReport();
                await Expect(recovery+"/acknowledge",new {},reportKey,HttpStatusCode.NoContent);
                await Expect(recovery+"/prepare",envelope,reportKey,HttpStatusCode.OK);
                Check(await ExecuteReport()==firstReceipt,"Exact browser report replay changed its receipt.");
                await Expect(recovery+"/acknowledge",new {},reportKey,HttpStatusCode.NoContent);
                var changed=new {path=mutationPath,payload=new {
                    payload.activity,payload.occurredAt,summary="Conflicting report.",
                    payload.nextAction,payload.retryAt
                }};
                await Expect(recovery+"/prepare",changed,reportKey,HttpStatusCode.OK);
                await Expect(recovery+"/execute",new {},reportKey,HttpStatusCode.Conflict);
                await Expect(recovery+"/acknowledge",new {},reportKey,HttpStatusCode.NoContent);
                Console.WriteLine("M5_R34D2C5B1_DELEGATED_REPORT_RECOVERY_PASS");

                var handoffPath="/api/workspace/cases/"+Uri.EscapeDataString(caseId)+
                    "/delegated-reports/"+reportKey+"/handoff";
                var handoffBody=new {decision="needs_correction",finding="Synthetic primary browser correction hold."};
                var handoffEnvelope=new {path=handoffPath,payload=handoffBody};
                var inboxPath="/api/workspace/cases/"+Uri.EscapeDataString(caseId)+"/delegated-reports";
                using (var denied=await client.GetAsync(inboxPath))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Recipient accessed primary discovery.");
                using (var denied=await client.GetAsync(handoffPath))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Recipient read primary handoff.");
                await Expect(recovery+"/prepare",handoffEnvelope,Guid.NewGuid().ToString("N"),HttpStatusCode.Forbidden);
                var followupPath=handoffPath.Replace("/handoff","/followup",StringComparison.Ordinal);
                var evidenceEnvelope=new {path=followupPath+"/link",payload=new {eventId=reportKey}};
                using (var denied=await client.GetAsync(followupPath))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Recipient read primary followup.");
                await Expect(recovery+"/prepare",evidenceEnvelope,Guid.NewGuid().ToString("N"),HttpStatusCode.Forbidden);
                using (var denied=await anonymous.GetAsync(followupPath))
                    Check(denied.StatusCode==HttpStatusCode.Unauthorized,"Anonymous primary followup admitted.");
                using (var denied=await anonymous.GetAsync(handoffPath))
                    Check(denied.StatusCode==HttpStatusCode.Unauthorized,"Anonymous primary handoff admitted.");

                if (browserMode)
                {
                    var invalidated=false;
                    await VerifyM5BrowserJourneyAsync("temporary-coverage",origin,
                        "r34-coverage-target",recipientPassword,recipientSecret,async action =>
                        {
                            Check(action=="revoke-coverage" && !invalidated,
                                "Unexpected or repeated temporary coverage revocation.");
                            await invalidate();
                            invalidated=true;
                        },reportId=>renderedReportKey=reportId);
                    Check(invalidated && renderedReportKey is not null,
                        "Real browser report receipt and revocation checkpoint required.");
                    Console.WriteLine("M5_R34D2C5A_RENDERED_COVERAGE_JOURNEY_PASS");
                }
                else await invalidate();
                using var revoked=await client.GetAsync(path);
                Check(revoked.StatusCode==HttpStatusCode.Unauthorized || revoked.StatusCode==HttpStatusCode.Forbidden,
                    "Revoked coverage remained readable in the browser.");
                using var revokedWrite=await Post(recovery+"/prepare",envelope,Guid.NewGuid().ToString("N"));
                Check(revokedWrite.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                    "Revoked delegated report recovery admitted.");
                Console.WriteLine("M5_R34D2C5B1_REVOKED_REPORT_RECOVERY_DENIAL_PASS");
                Console.WriteLine("M5_R34D2C5A_REVOKED_BROWSER_READ_PASS");

                // Historical evidence remains available to the enrolled current primary after grant revocation.
                using var primary=CreateApiClient(new Uri(origin),server,null);
                primary.DefaultRequestHeaders.Add("X-EISC-Request","browser");
                primary.DefaultRequestHeaders.Add("Origin",origin);
                using var primaryBegin=await primary.PostAsJsonAsync("/api/auth/password",new {
                    username="synthetic-osc",password=primaryPassword });
                Check(primaryBegin.StatusCode==HttpStatusCode.OK,"Primary password admission failed.");
                using var primaryChallenge=JsonDocument.Parse(await primaryBegin.Content.ReadAsStringAsync());
                using var primaryFinish=await primary.PostAsJsonAsync("/api/auth/mfa",new {
                    challengeToken=primaryChallenge.RootElement.GetProperty("challengeToken").GetString(),
                    code=M5Otp(primarySecret,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30) });
                Check(primaryFinish.StatusCode==HttpStatusCode.OK,"Primary MFA admission failed.");
                using(var supervisorDenied=await primary.GetAsync("/api/workspace/supervision/queue"))
                    Check(supervisorDenied.StatusCode==HttpStatusCode.Forbidden,"Coordinator read supervision queue.");
                using var primarySession=await primary.GetAsync("/api/auth/session");
                Check(primarySession.StatusCode==HttpStatusCode.OK,"Primary session unavailable.");
                using var primaryIdentity=JsonDocument.Parse(await primarySession.Content.ReadAsStringAsync());
                var primaryCsrf=primaryIdentity.RootElement.GetProperty("csrfToken").GetString()!;
                var handoffKey=Guid.NewGuid().ToString("N");
                async Task<string> PrimaryPost(string target,object body,HttpStatusCode expected,
                    bool withCsrf=true,string version="new")
                {
                    using var request=new HttpRequestMessage(HttpMethod.Post,target);
                    request.Headers.Add("Idempotency-Key",handoffKey);
                    request.Headers.Add("If-Match",$"\"{version}\"");
                    if (withCsrf) request.Headers.Add("X-EISC-CSRF",primaryCsrf);
                    request.Content=JsonContent.Create(body);
                    using var result=await primary.SendAsync(request);
                    Check(result.StatusCode==expected,$"Primary handoff expected {expected}, received {result.StatusCode}.");
                    return await result.Content.ReadAsStringAsync();
                }
                using var read=await primary.GetAsync(handoffPath);
                Check(read.StatusCode==HttpStatusCode.OK && read.Headers.CacheControl?.NoStore==true,
                    "Historical primary handoff not protected.");
                using var handoffRead=JsonDocument.Parse(await read.Content.ReadAsStringAsync());
                Check(handoffRead.RootElement.GetProperty("status").GetString()=="awaiting_primary_review" &&
                    handoffRead.RootElement.GetProperty("handoff").ValueKind==JsonValueKind.Null &&
                    handoffRead.RootElement.GetProperty("report").GetProperty("reportId").GetString()==reportKey,
                    "Historical primary report mismatch.");
                var otherPath="/api/workspace/cases/R34-AMBIG/delegated-reports/"+reportKey+"/handoff";
                using (var denied=await primary.GetAsync(otherPath))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Wrong-case primary handoff read admitted.");
                await PrimaryPost(recovery+"/prepare",new {path=otherPath,payload=handoffBody},HttpStatusCode.Forbidden);
                await PrimaryPost(recovery+"/prepare",handoffEnvelope,HttpStatusCode.Forbidden,withCsrf:false);
                await PrimaryPost(recovery+"/prepare",handoffEnvelope,HttpStatusCode.BadRequest,version:"1");
                await PrimaryPost(recovery+"/prepare",new {path=handoffPath,payload=new {
                    handoffBody.decision,handoffBody.finding,closeTask=true}},HttpStatusCode.BadRequest);
                await PrimaryPost(recovery+"/prepare",handoffEnvelope,HttpStatusCode.OK);
                await PrimaryPost(recovery+"/acknowledge",new {},HttpStatusCode.Conflict);
                var handoffReceipt=await PrimaryPost(recovery+"/execute",new {},HttpStatusCode.OK);
                using (var handoff=JsonDocument.Parse(handoffReceipt))
                    Check(handoff.RootElement.GetProperty("reportId").GetString()==reportKey &&
                        handoff.RootElement.GetProperty("decision").GetString()=="needs_correction" &&
                        handoff.RootElement.GetProperty("status").GetString()=="handoff_only",
                        "Primary handoff receipt mismatch.");
                await PrimaryPost(recovery+"/acknowledge",new {},HttpStatusCode.NoContent);
                await PrimaryPost(recovery+"/prepare",handoffEnvelope,HttpStatusCode.OK);
                Check(await PrimaryPost(recovery+"/execute",new {},HttpStatusCode.OK)==handoffReceipt,
                    "Exact primary handoff replay changed receipt.");
                await PrimaryPost(recovery+"/acknowledge",new {},HttpStatusCode.NoContent);
                await PrimaryPost(recovery+"/prepare",new {path=handoffPath,payload=new {
                    decision="received_for_followup",finding=handoffBody.finding}},HttpStatusCode.OK);
                await PrimaryPost(recovery+"/execute",new {},HttpStatusCode.Conflict);
                await PrimaryPost(recovery+"/acknowledge",new {},HttpStatusCode.NoContent);
                using (var settled=await primary.GetAsync(handoffPath))
                {
                    Check(settled.StatusCode==HttpStatusCode.OK,"Settled primary handoff unavailable.");
                    using var state=JsonDocument.Parse(await settled.Content.ReadAsStringAsync());
                    Check(state.RootElement.GetProperty("status").GetString()=="needs_correction",
                        "Immutable primary correction hold not retained.");
                }
                Console.WriteLine("M5_R34D2C5C1_PRIMARY_HANDOFF_RECOVERY_PASS");
                using (var inboxResponse=await primary.GetAsync(inboxPath))
                {
                    Check(inboxResponse.StatusCode==HttpStatusCode.OK && inboxResponse.Headers.CacheControl?.NoStore==true,
                        "Primary report discovery not protected.");
                    using var inbox=JsonDocument.Parse(await inboxResponse.Content.ReadAsStringAsync());
                    Check(inbox.RootElement.GetProperty("caseId").GetString()==caseId &&
                        inbox.RootElement.GetProperty("reports").GetArrayLength()==(browserMode?3:2) &&
                        inbox.RootElement.GetProperty("reports").EnumerateArray().Any(r=>
                            r.GetProperty("reportId").GetString()==reportKey &&
                            r.GetProperty("status").GetString()=="needs_correction") &&
                        inbox.RootElement.GetProperty("reports").EnumerateArray().All(r=>
                            r.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                                new[]{"activity","occurredAt","reportId","status","taskId"}.Order())),
                        "Exact scoped discovery projection mismatch.");
                }
                using (var empty=await primary.GetAsync("/api/workspace/cases/R34-AMBIG/delegated-reports"))
                {
                    Check(empty.StatusCode==HttpStatusCode.OK && empty.Headers.CacheControl?.NoStore==true,
                        "Authorized empty primary inbox unavailable.");
                    using var state=JsonDocument.Parse(await empty.Content.ReadAsStringAsync());
                    Check(state.RootElement.GetProperty("caseId").GetString()=="R34-AMBIG" &&
                        state.RootElement.GetProperty("reports").GetArrayLength()==0 &&
                        state.RootElement.GetProperty("nextCursor").ValueKind==JsonValueKind.Null,
                        "Authorized empty primary inbox leaked another case's reports.");
                }
                using (var denied=await primary.GetAsync("/api/workspace/cases/R34-NONEXISTENT/delegated-reports"))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Unassigned primary discovery admitted.");
                using (var denied=await primary.GetAsync(inboxPath+"?after="+Guid.NewGuid().ToString("N")))
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Unknown report cursor admitted.");
                Console.WriteLine("M5_R34D2C5C2_PRIMARY_DISCOVERY_PASS");
                await revokePrimaryScope();
                try
                {
                    using var deniedInbox=await primary.GetAsync(inboxPath);
                    Check(deniedInbox.StatusCode==HttpStatusCode.Forbidden,"Revoked primary scope still discovered reports.");
                    using var denied=await primary.GetAsync(handoffPath);
                    Check(denied.StatusCode==HttpStatusCode.Forbidden,"Revoked primary scope still read handoff.");
                    await PrimaryPost(recovery+"/prepare",handoffEnvelope,HttpStatusCode.Forbidden);
                    using var deniedFollowup=await primary.GetAsync(followupPath);
                    Check(deniedFollowup.StatusCode==HttpStatusCode.Forbidden,"Revoked primary followup read admitted.");
                    await PrimaryPost(recovery+"/prepare",evidenceEnvelope,HttpStatusCode.Forbidden);
                }
                finally { await restorePrimaryScope(); }
                Console.WriteLine("M5_R34D2C5D_FOLLOWUP_SCOPE_DENIAL_PASS");
                Console.WriteLine("M5_R34D2C5C1_REVOKED_PRIMARY_HANDOFF_DENIAL_PASS");

                if (browserMode)
                {
                    string? reviewed=null;
                    var scopeRemoved=false;
                    try
                    {
                        await VerifyM5BrowserJourneyAsync("primary-handoff",origin,"synthetic-osc",
                            primaryPassword,primarySecret,async action =>
                            {
                                Check(action=="revoke-primary-scope" && !scopeRemoved,
                                    "Unexpected primary browser checkpoint.");
                                await revokePrimaryScope();
                                scopeRemoved=true;
                            },reportId=>reviewed=reportId);
                        Check(scopeRemoved && reviewed==renderedReportKey,
                            "Primary browser did not review the exact rendered delegated report.");
                    }
                    finally { if (scopeRemoved) await restorePrimaryScope(); }
                }
                await supervision(origin);
            }
            finally
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await app.StopAsync(stop.Token);
            }
        }
        finally
        {
            Directory.Delete(dir,true);
        }
        return renderedReportKey;
    }
}
