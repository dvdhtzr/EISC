using System.Text;
using System.Text.Json;
using EI.Data;
using EI.Blobs;
using EI.Ingest;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5PaponeSigningBrowserAsync(NpgsqlConnection admin,string password,
        string origin,string loginPassword,byte[] secret)
    {
        const string policy="R33-BROWSER-SIGNING-POLICY";
        const string system="SYNTHETIC-BROWSER-SIGNING";
        const string login="eisc_r33_browser_reviewer";
        var reviewerPassword=LocalCredentialCrypto.NewToken();
        var target=(string)(await Scalar(admin,"""
            SELECT id FROM event WHERE agency_id='AGY-A' AND case_id='DEMO-001'
              AND prev_event_id IS NOT NULL AND papone_json->'content'->>'outcome'
                ='Synthetic clarified PAPONE outcome; speech remains unresolved.'
            """) ?? throw new InvalidOperationException("Expected browser-corrected PAPONE note missing."));
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB NOREPLICATION NOBYPASSRLS PASSWORD '{reviewerPassword}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id)
                VALUES('{login}','AGY-A','M5-EVAL-REVIEWER');
            INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,created_by,created_at)
                VALUES('AGY-A','{policy}',1,'SYNTHETIC','papone_external_signing','SYNTHETIC-NOT-AUTHORITATIVE',
                    'browser acceptance only',CURRENT_DATE-1,jsonb_build_object('approved',true,'system','{system}'),'TEST',clock_timestamp());
            """);
        var directory=Path.Combine(Path.GetTempPath(),"eisc-signing-browser-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,
            UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        try
        {
            using var store=new LocalBlobStore(new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),RequiredEnvironment("EISC_M2_BLOB_SECRET"));
            await store.ProvisionBucketsAsync();
            var connection=Connection(login,reviewerPassword);
            string digest;
            await using (var reader=new NpgsqlConnection(connection))
            {
                await reader.OpenAsync();
                digest=(string)(await Scalar(reader,"SELECT eisc_papone_signing_source(@case_id,@target)->>'targetHash'",
                    ("case_id",CaseId),("target",target)))!;
            }
            var signedAt=new DateTimeOffset((DateTime)(await Scalar(admin,"SELECT clock_timestamp()"))!);
            var receipt=Path.Combine(directory,"synthetic.pdf");
            await File.WriteAllBytesAsync(receipt,Encoding.UTF8.GetBytes($"%PDF-1.4\n% SYNTHETIC {digest} OSC-001 {signedAt:O} {system}\n%%EOF\n"));
            var reviewer=new PacketDocumentClient(connection,store);
            await reviewer.ReviewPaponeSigningAsync(CaseId,target,Guid.NewGuid().ToString("N"),0,receipt,
                Path.Combine(directory,"rejected.pdf"),(_,_)=>new PaponeSigningDecision("rejected","Synthetic receipt initially rejected."));
            var reviewId=Guid.NewGuid().ToString("N");
            await reviewer.ReviewPaponeSigningAsync(CaseId,target,reviewId,1,receipt,
                Path.Combine(directory,"verified.pdf"),(note,_)=>
                {
                    using var json=JsonDocument.Parse(note);
                    Check(json.RootElement.GetProperty("targetHash").GetString()==digest,"Browser fixture digest changed.");
                    return new PaponeSigningDecision("verified","Synthetic independent signing receipt inspection.",
                        digest,"OSC-001",signedAt,system,"SYNTHETIC-BROWSER-RECEIPT",policy,1);
                });
            var events=await Count(admin,"SELECT count(*) FROM event");
            var tasks=await Count(admin,"SELECT count(*) FROM task");
            await VerifyM5BrowserJourneyAsync("papone-signing",origin,"synthetic-osc",loginPassword,secret);
            Check(await Count(admin,"SELECT count(*) FROM event")==events+1 &&
                await Count(admin,"SELECT count(*) FROM task")==tasks,"Signing browser correction duplicated activity or tasks.");
            Check(await Scalar(admin,"""
                SELECT count(*)=1 FROM event e JOIN papone_signing_review r
                  ON r.agency_id=e.agency_id AND r.target_event_id=e.prev_event_id
                WHERE r.id=@review AND r.signed_at=@signed AND r.decision='verified'
                  AND e.papone_json->>'signatureStatus'='unsigned'
                  AND e.papone_json->'content'->>'outcome'='Synthetic post-signing narrative clarification.'
                  AND NOT EXISTS (SELECT 1 FROM papone_signing_review n WHERE n.agency_id=e.agency_id AND n.target_event_id=e.id)
                """,("review",reviewId),("signed",signedAt)) is true,"Signing browser correction inherited evidence or altered receipt.");
            Check(await Count(admin,"SELECT count(*) FROM papone_signing_review")==2,"Signing browser changed immutable review count.");
            await Execute(admin,$"""
                INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,created_by,created_at)
                VALUES('AGY-A','{policy}',2,'SYNTHETIC','papone_external_signing','SYNTHETIC-NOT-AUTHORITATIVE',
                    'revoked',CURRENT_DATE-1,jsonb_build_object('approved',false,'system','{system}'),'TEST',clock_timestamp());
                """);
            var repo=new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
            var snapshot=await repo.ReadCoordinatorCaseAsync(new RepositoryIdentity(Agency,"OSC-001","coordination"),CaseId);
            Check(snapshot.PaponeSigningReviews.Single(r=>r.ReviewId==reviewId).Status=="review_required",
                "Policy revocation left signing evidence current.");
            Console.WriteLine("M5_R33C2_BROWSER_SIGNING_PERSISTED_PASS");
        }
        finally
        {
            try
            {
                await Execute(admin,$"""
                    UPDATE mde_packet_principal
                    SET revoked_at=clock_timestamp()
                    WHERE login_name='{login}'
                      AND agency_id='AGY-A'
                      AND actor_id='M5-EVAL-REVIEWER'
                      AND revoked_at IS NULL;
                    ALTER ROLE {login} NOLOGIN;
                    """);
            }
            finally
            {
                Directory.Delete(directory,true);
            }
        }

        Check(await True(admin,$"""
            SELECT EXISTS (
                SELECT 1 FROM mde_packet_principal
                WHERE login_name='{login}'
                  AND revoked_at IS NOT NULL)
            AND NOT EXISTS (
                SELECT 1 FROM mde_packet_principal
                WHERE agency_id='AGY-A'
                  AND actor_id='M5-EVAL-REVIEWER'
                  AND revoked_at IS NULL)
            AND EXISTS (
                SELECT 1 FROM pg_roles
                WHERE rolname='{login}' AND NOT rolcanlogin)
            AND (SELECT count(*) FROM papone_signing_review
                 WHERE agency_id='AGY-A' AND case_id='DEMO-001')=2
            """),"Signing fixture retirement failed.");

        Console.WriteLine("M5_R33C2_SIGNING_REVIEWER_RETIRED_PASS");
    }
}
