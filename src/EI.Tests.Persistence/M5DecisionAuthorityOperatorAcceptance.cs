using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5DecisionAuthorityOperatorAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity)
    {
        const string login="eisc_r34_authority_probe";
        const string caseId="R34-AMBIG", person="R34-CAREGIVER", service="R34-SERVICE-A", purpose="other-purpose";
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-authority-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        var secret=LocalCredentialCrypto.NewToken();
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','R34-REVIEWER');
            """);
        try
        {
            var client=new PacketDocumentClient(Connection(login,secret),store);
            var runtimeClient=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            var path=Path.Combine(directory,"synthetic.pdf");
            var absent=Path.Combine(directory,"missing.pdf");
            await File.WriteAllBytesAsync(path,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC AUTHORITY REVIEW ONLY\n%%EOF\n"));
            string Copy()=>Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf");
            string Id()=>Guid.NewGuid().ToString("N");
            var start=DateTimeOffset.Parse("2026-09-01T00:00:00Z",System.Globalization.CultureInfo.InvariantCulture);
            var approve=new DecisionAuthorityDecision("foster_caregiver","authorized",start,null,"Synthetic verified authority evidence");
            DecisionAuthorityDecision Unexpected(string _,string __)=>throw new InvalidOperationException("Unauthorized file inspection.");
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch (PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected operator rejection: "+state);
            }
            await Denied("42501",()=>runtimeClient.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewDecisionAuthorityAsync("R34-GOOD",person,service,purpose,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewDecisionAuthorityAsync(caseId,person,"SVC-SPCH-001",purpose,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewDecisionAuthorityAsync(caseId,"PRN-001",service,purpose,Id(),0,absent,Copy(),Unexpected));
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_packet_operator','decision_authority_review','SELECT')
                    AND NOT has_table_privilege('eisc_packet_operator','decision_authority_review','INSERT')
                    AND NOT has_function_privilege('eisc_runtime','eisc_decision_review_source(text,text,text,text)','EXECUTE')
                """),"Unexpected decision-review permissions.");
            Console.WriteLine("M5_R34B3B1_OPERATOR_ADMISSION_PASS");
            var id=Id();
            var altered=Copy();
            await Reject<InvalidDataException>(()=>client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,id,0,path,altered,(_,_)=>
            {
                File.AppendAllText(altered,"changed");
                return approve;
            }));
            var receipt=await client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,id,0,path,Copy(),(_,_)=>approve);
            var replay=await client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,id,0,path,Copy(),(_,_)=>approve);
            Check(receipt==id && replay==id,"Exact retry did not return its review receipt.");
            await Denied("23505",()=>client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,id,0,path,Copy(),(_,_)=>approve with { Finding="Conflicting synthetic review finding" }));
            await Denied("23514",()=>client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,Id(),0,path,Copy(),(_,_)=>approve));
            Check(await True(admin,$"""
                SELECT (SELECT count(*) FROM decision_authority_review WHERE purpose='{purpose}')=1
                    AND EXISTS (SELECT 1 FROM decision_authority_review r JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                        WHERE r.request_id='{id}' AND r.reviewer_id='R34-REVIEWER' AND r.version=1 AND r.decision='authorized'
                        AND b.bucket='originals' AND b.hash IS NOT NULL AND r.request_hash IS NOT NULL)
                    AND NOT EXISTS (SELECT 1 FROM consent WHERE purpose='{purpose}')
                    AND eisc_verify_audit_chain()
                """),"Exact operator receipt or audit lost, or implicit consent created.");
            Console.WriteLine("M5_R34B3B1_SOURCE_AND_REPLAY_PASS");
            var bound=await repository.BindDocumentAsync(identity,"consent",
                new DocumentWriteCommand(caseId,"R34-CONSENT-PURPOSE","R34-OPERATOR-CONSENT","0"));
            Check(bound.Version==1 && await True(admin,"""
                SELECT eisc_consent_authority_status('R34-AMBIG','R34-CONSENT-PURPOSE',1,'OSC-001','coordinator')='authority_current'
                """),"Operator review did not support explicit consent binding.");
            Console.WriteLine("M5_R34B3B1_EXPLICIT_BINDING_PASS");
            var revoke=approve with { Decision="revoked",Finding="Synthetic authority revocation evidence" };
            var revokedId=Id();
            await client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,revokedId,1,path,Copy(),(_,_)=>revoke);
            await Denied("42501",()=>client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,Id(),2,path,Copy(),(_,_)=>
            {
                Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'").GetAwaiter().GetResult();
                return approve;
            }));
            Check(await True(admin,$"""
                SELECT (SELECT count(*) FROM decision_authority_review WHERE purpose='{purpose}')=2
                    AND EXISTS (SELECT 1 FROM decision_authority_review WHERE request_id='{revokedId}' AND version=2 AND decision='revoked')
                    AND (SELECT count(*) FROM consent WHERE purpose='{purpose}')=1
                    AND eisc_consent_authority_status('R34-AMBIG','R34-CONSENT-PURPOSE',1,'OSC-001','coordinator')='review_required'
                    AND eisc_verify_audit_chain()
                """),"Revoked operator recorded a review or historical authority changed.");
            Console.WriteLine("M5_R34B3B1_OPERATOR_REVOCATION_PASS");
        }
        finally
        {
            try
            {
                await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;");
            }
            finally { Directory.Delete(directory,true); }
        }
        Console.WriteLine("M5_R34B3B1_DECISION_OPERATOR_PASS");
    }
}
