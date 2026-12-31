using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5ReferralIdentityOperatorAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity)
    {
        const string login="eisc_r34_identity_probe", evidence="R34-UNREVIEWED-EVIDENCE";
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-identity-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        var secret=LocalCredentialCrypto.NewToken();
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','R34-REVIEWER');
            INSERT INTO referral_identity_scope(agency_id,id,evidence_id,reviewer_id,starts_at,ends_at)
            VALUES('AGY-A','R34-ID-SCOPE','{evidence}','R34-REVIEWER',clock_timestamp()-interval '1 minute',clock_timestamp()+interval '1 hour'),
                ('AGY-A','R34-ID-EXPIRED','R34-NUMBER-EVIDENCE','R34-REVIEWER',clock_timestamp()-interval '2 hours',clock_timestamp()-interval '1 hour'),
                ('AGY-A','R34-ID-INCOMPLETE','R34-INCOMPLETE-EVIDENCE','R34-REVIEWER',clock_timestamp()-interval '1 minute',clock_timestamp()+interval '1 hour');
            """);
        try
        {
            var client=new PacketDocumentClient(Connection(login,secret),store);
            var runtimeClient=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            var path=Path.Combine(directory,"synthetic.pdf");
            var absent=Path.Combine(directory,"missing.pdf");
            await File.WriteAllBytesAsync(path,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC IDENTITY REVIEW ONLY\n%%EOF\n"));
            string Copy()=>Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf");
            string Id()=>Guid.NewGuid().ToString("N");
            var approve=new ReferralIdentityDecision("verified","SYNTHETIC-R34-UNREVIEWED",new Dictionary<string,string>(),"Synthetic independent identity review");
            var hold=approve with { Decision="hold",EiNumber=null,Finding="Synthetic unresolved identity conflict" };
            ReferralIdentityDecision Unexpected(string _,string __)=>throw new InvalidOperationException("Unauthorized inspection.");
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch (PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected identity operator rejection: "+state);
            }
            await Denied("42501",()=>runtimeClient.ReviewReferralIdentityAsync(evidence,Id(),2,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewReferralIdentityAsync("R34-SECOND-EVIDENCE",Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewReferralIdentityAsync("R34-NUMBER-EVIDENCE",Id(),1,absent,Copy(),Unexpected));
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_packet_operator','referral_identity_review','INSERT')
                    AND NOT has_table_privilege('eisc_packet_operator','referral_identity_scope','SELECT')
                    AND NOT has_table_privilege('eisc_runtime','referral_identity_scope','INSERT')
                    AND NOT has_function_privilege('eisc_runtime','eisc_identity_review_source(text)','EXECUTE')
                """),"Unexpected identity operator permissions.");
            Console.WriteLine("M5_R34B3B2_REFERRAL_SCOPE_PASS");
            var incomplete=Id();
            await Denied("22023",()=>client.ReviewReferralIdentityAsync("R34-INCOMPLETE-EVIDENCE",Id(),0,path,Copy(),(_,_)=>approve));
            await client.ReviewReferralIdentityAsync("R34-INCOMPLETE-EVIDENCE",incomplete,0,path,Copy(),(_,_)=>hold);
            Check(await True(admin,$"""
                SELECT EXISTS (SELECT 1 FROM referral_identity_review WHERE request_id='{incomplete}'
                    AND decision='hold' AND reviewed_birth_date IS NULL AND ei_number IS NULL)
                """),"Incomplete identity did not retain a hold.");
            var altered=Copy();
            var id=Id();
            await Reject<InvalidDataException>(()=>client.ReviewReferralIdentityAsync(evidence,id,2,path,altered,(_,_)=>
            {
                File.AppendAllText(altered,"changed"); return approve;
            }));
            var reviewed=await client.ReviewReferralIdentityAsync(evidence,id,2,path,Copy(),(_,_)=>approve);
            var reviewReplay=await client.ReviewReferralIdentityAsync(evidence,id,2,path,Copy(),(_,_)=>approve);
            Check(reviewed==id && reviewReplay==id,"Exact review replay failed.");
            await Denied("23505",()=>client.ReviewReferralIdentityAsync(evidence,id,2,path,Copy(),(_,_)=>hold));
            await Denied("23514",()=>client.ReviewReferralIdentityAsync(evidence,Id(),2,path,Copy(),(_,_)=>approve));
            Check(await True(admin,$"""
                SELECT EXISTS (SELECT 1 FROM referral_identity_review r JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                    WHERE r.request_id='{id}' AND r.scope_id='R34-ID-SCOPE' AND r.version=3 AND r.decision='verified' AND b.bucket='originals')
                    AND NOT EXISTS (SELECT 1 FROM "case" WHERE id='R34-UNREVIEWED') AND eisc_verify_audit_chain()
                """),"Identity receipt missing or implicit admission occurred.");
            Console.WriteLine("M5_R34B3B2_SOURCE_AND_REPLAY_PASS");
            var holdId=Id();
            await client.ReviewReferralIdentityAsync(evidence,holdId,3,path,Copy(),(_,_)=>hold);
            await Reject<InvalidOperationException>(()=>repository.AdmitReferralAsync(identity,new ReferralAdmissionCommand(evidence,"R34-OPERATOR-HELD","0")));
            await Denied("42501",()=>client.ReviewReferralIdentityAsync(evidence,Id(),4,path,Copy(),(_,_)=>
            {
                Execute(admin,"UPDATE referral_identity_scope SET revoked_at=clock_timestamp() WHERE id='R34-ID-SCOPE'").GetAwaiter().GetResult();
                return approve;
            }));
            Check(await True(admin,$"""
                SELECT (SELECT count(*) FROM referral_identity_review WHERE evidence_id='{evidence}')=4
                    AND EXISTS (SELECT 1 FROM referral_identity_review WHERE request_id='{holdId}' AND decision='hold')
                    AND NOT EXISTS (SELECT 1 FROM "case" WHERE id='R34-UNREVIEWED')
                """),"Revoked scope recorded a decision or admitted held referral.");
            Console.WriteLine("M5_R34B3B2_HOLD_AND_REVOCATION_PASS");
            await Execute(admin,$"""
                INSERT INTO referral_identity_scope(agency_id,id,evidence_id,reviewer_id,starts_at,ends_at)
                VALUES('AGY-A','R34-ID-RESOLUTION','{evidence}','R34-REVIEWER',clock_timestamp()-interval '1 minute',clock_timestamp()+interval '1 hour');
                """);
            await client.ReviewReferralIdentityAsync(evidence,Id(),4,path,Copy(),(_,_)=>approve);
            var admitted=await repository.AdmitReferralAsync(identity,new ReferralAdmissionCommand(evidence,"R34-OPERATOR-ADMIT","0"));
            Check(admitted.CaseId=="R34-UNREVIEWED" && admitted.ReferralDate==new DateOnly(2026,9,6) && await True(admin,$"""
                SELECT EXISTS (SELECT 1 FROM referral_admission_receipt WHERE evidence_id='{evidence}' AND identity_review_version=5)
                    AND (SELECT count(*) FROM task WHERE case_id='R34-UNREVIEWED')=4 AND eisc_verify_audit_chain()
                """),"Explicit admission did not retain identity review or original deadline tasks.");
            await Denied("42501",()=>client.ReviewReferralIdentityAsync(evidence,Id(),5,absent,Copy(),Unexpected));
            Console.WriteLine("M5_R34B3B2_EXPLICIT_ADMISSION_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(directory,true); }
        }
        Console.WriteLine("M5_R34B3B2_IDENTITY_OPERATOR_PASS");
    }
}
