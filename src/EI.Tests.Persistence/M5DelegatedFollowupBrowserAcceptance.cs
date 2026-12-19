using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5DelegatedFollowupBrowserMutationAsync(
        NpgsqlConnection admin,string password,string primaryPassword,byte[] primarySecret,byte[] key,
        string caseId,string reportId,string eventId,string? reviewId)
    {
        var dir=Path.Combine(Path.GetTempPath(),"eisc-followup-browser-"+Guid.NewGuid().ToString("N"));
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
            await using var app=ApiHost.Build([
                "--environment=Production","--Features:AiEnabled=false","--Agency:Id="+Agency,
                "--ConnectionStrings:RuntimeDb="+Connection("eisc_m2_probe",password),
                "--Api:ServerCertificatePath="+pfx,"--Api:ServerCertificatePassword="+pfxPassword,
                "--Api:ClientBindingsPath="+bindings,"--Api:BindAddress=127.0.0.1","--Api:Port="+port,
                "--BrowserAuth:Enabled=true","--BrowserAuth:Origin="+origin,
                "--BrowserAuth:KeyPath="+keyPath,"--BrowserAuth:DataMode=synthetic"]);
            using var startup=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await app.StartAsync(startup.Token);
            try
            {
                // Do not bypass MFA replay protection when the earlier actual browser journey
                // has used the same primary account within this time window.
                var last=Convert.ToInt64(await Scalar(admin,"""
                    SELECT coalesce(max(last_step),0) FROM browser_totp_replay
                    WHERE agency_id='AGY-A' AND actor_id='OSC-001'
                    """));
                using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(95));
                while(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30<=last)
                    await Task.Delay(250,wait.Token);
                using var client=CreateApiClient(new Uri(origin),server,null);
                client.DefaultRequestHeaders.Add("X-EISC-Request","browser");
                client.DefaultRequestHeaders.Add("Origin",origin);
                using var begin=await client.PostAsJsonAsync("/api/auth/password",new {
                    username="synthetic-osc",password=primaryPassword });
                Check(begin.StatusCode==HttpStatusCode.OK,"Followup primary password denied.");
                using var challenge=JsonDocument.Parse(await begin.Content.ReadAsStringAsync());
                using var finish=await client.PostAsJsonAsync("/api/auth/mfa",new {
                    challengeToken=challenge.RootElement.GetProperty("challengeToken").GetString(),
                    code=M5Otp(primarySecret,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30) });
                Check(finish.StatusCode==HttpStatusCode.OK,"Followup primary MFA denied.");
                using var session=await client.GetAsync("/api/auth/session");
                Check(session.StatusCode==HttpStatusCode.OK,"Followup primary session denied.");
                using var identity=JsonDocument.Parse(await session.Content.ReadAsStringAsync());
                var csrf=identity.RootElement.GetProperty("csrfToken").GetString()!;
                var path="/api/workspace/cases/"+Uri.EscapeDataString(caseId)+"/delegated-reports/"+reportId+"/followup";
                var reconcile=reviewId is not null;
                var operation=path+(reconcile?"/reconcile":"/link");
                var expected=reconcile?"primary_followup_reconciled":"primary_followup_documented";
                using(var read=await client.GetAsync(path))
                {
                    Check(read.StatusCode==HttpStatusCode.OK && read.Headers.CacheControl?.NoStore==true,
                        "Followup status not protected.");
                    using var json=JsonDocument.Parse(await read.Content.ReadAsStringAsync());
                    Check(json.RootElement.GetProperty("status").GetString()==
                        (reconcile?"superseded_evidence_hold":"awaiting_primary_followup"),"Unexpected followup starting state.");
                }
                object payload=reconcile ? new {eventId,reviewId} : new {eventId};
                var envelope=new {path=operation,payload};
                var requestKey=Guid.NewGuid().ToString("N");
                const string recovery="/api/workspace/recovery";
                async Task<string> Post(string target,object body,HttpStatusCode status,bool withCsrf=true)
                {
                    using var request=new HttpRequestMessage(HttpMethod.Post,target);
                    request.Headers.Add("Idempotency-Key",requestKey);
                    request.Headers.Add("If-Match","\"new\"");
                    if(withCsrf) request.Headers.Add("X-EISC-CSRF",csrf);
                    request.Content=JsonContent.Create(body);
                    using var response=await client.SendAsync(request);
                    Check(response.StatusCode==status,$"Followup recovery {target}: expected {status}, received {response.StatusCode}.");
                    return await response.Content.ReadAsStringAsync();
                }
                await Post(recovery+"/prepare",envelope,HttpStatusCode.Forbidden,false);
                var bad=new {path=operation,payload=new {eventId,reviewId,closeTask=true}};
                await Post(recovery+"/prepare",bad,HttpStatusCode.BadRequest);
                await Post(recovery+"/prepare",envelope,HttpStatusCode.OK);
                var receipt=await Post(recovery+"/execute",new {},HttpStatusCode.OK);
                using(var json=JsonDocument.Parse(receipt))
                {
                    var r=json.RootElement;
                    Check(r.GetProperty("reportId").GetString()==reportId &&
                        r.GetProperty("caseId").GetString()==caseId &&
                        r.GetProperty("eventId").GetString()==eventId &&
                        r.GetProperty("closureAuthority").GetString()=="unchanged" &&
                        r.GetProperty("status").GetString()==expected &&
                        (!reconcile || r.GetProperty("reviewId").GetString()==reviewId),
                        "Followup exact receipt mismatch.");
                }
                await Post(recovery+"/acknowledge",new {},HttpStatusCode.NoContent);
                await Post(recovery+"/prepare",envelope,HttpStatusCode.OK);
                Check(await Post(recovery+"/execute",new {},HttpStatusCode.OK)==receipt,"Followup recovery replay changed receipt.");
                await Post(recovery+"/acknowledge",new {},HttpStatusCode.NoContent);
                using(var read=await client.GetAsync(path))
                {
                    Check(read.StatusCode==HttpStatusCode.OK && read.Headers.CacheControl?.NoStore==true,
                        "Followup receipt read not protected.");
                    using var json=JsonDocument.Parse(await read.Content.ReadAsStringAsync());
                    Check(json.RootElement.GetProperty("status").GetString()==expected,"Followup persisted state mismatch.");
                }
                Console.WriteLine(reconcile?"M5_R34D2C5D_BROWSER_RECONCILIATION_PASS":"M5_R34D2C5D_BROWSER_LINK_PASS");
            }
            finally
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await app.StopAsync(stop.Token);
            }
        }
        finally { Directory.Delete(dir,true); }
    }
}
