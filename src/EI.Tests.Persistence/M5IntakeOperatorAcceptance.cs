using System.Text;
using EI.Blobs;
using EI.Data.Authentication;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5IntakeOperatorAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        string task,string appointmentTask,string prior,string contact,string attempt)
    {
        const string caseId="R34-UNREVIEWED", login="eisc_r34_intake_probe";
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-intake-"+Guid.NewGuid().ToString("N"));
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
            var runtime=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            var owner=new PacketDocumentClient(Connection("postgres",password),store);
            var rejected=Path.Combine(directory,"rejected.pdf");
            var verified=Path.Combine(directory,"verified.pdf");
            var absent=Path.Combine(directory,"missing.pdf");
            await File.WriteAllBytesAsync(rejected,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC INCOMPLETE INTAKE EVIDENCE\n%%EOF\n"));
            await File.WriteAllBytesAsync(verified,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC INDEPENDENT INTAKE EVIDENCE\n%%EOF\n"));
            string Copy()=>Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf");
            string Id()=>Guid.NewGuid().ToString("N");
            (string,string) Unexpected(string _,string __)=>throw new InvalidOperationException("Unauthorized inspection.");
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch (PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected intake review rejection: "+state);
            }
            await Denied("42501",()=>runtime.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>owner.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync("R34-GOOD",task,contact,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync(caseId,task,prior,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync(caseId,task,attempt,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync(caseId,appointmentTask,contact,Id(),0,absent,Copy(),Unexpected));
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_packet_operator','intake_milestone_review','INSERT')
                    AND NOT has_table_privilege('eisc_packet_operator','intake_milestone_review','SELECT')
                    AND NOT has_table_privilege('eisc_packet_operator','case_stage_evidence','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','intake_milestone_review','INSERT')
                    AND NOT has_function_privilege('eisc_runtime','eisc_intake_review_source(text,text,text)','EXECUTE')
                """),"Unexpected intake review privileges.");
            Console.WriteLine("M5_R34C2B2_OPERATOR_ADMISSION_PASS");

            var before=await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-UNREVIEWED'");
            var badCopy=Copy();
            await Reject<InvalidDataException>(()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),0,verified,badCopy,(_,_)=>{
                File.AppendAllText(badCopy,"changed"); return ("verified","Synthetic modified protected copy"); }));
            var rejectId=Id();
            var reject=await client.ReviewIntakeMilestoneAsync(caseId,task,contact,rejectId,0,rejected,Copy(),(_,_)=>("rejected","Synthetic incomplete intake evidence"));
            Check(reject==rejectId && await True(admin,$"""
                SELECT EXISTS (SELECT 1 FROM intake_milestone_review WHERE id='{rejectId}' AND decision='rejected' AND stage_evidence_id IS NULL)
                    AND NOT EXISTS (SELECT 1 FROM case_stage_evidence WHERE case_id='{caseId}' AND event_id='{contact}' AND kind='verified_initial_contact')
                """),"Rejection created completion evidence.");
            await Denied("23514",()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),1,rejected,Copy(),(_,_)=>("verified","Synthetic reuse of rejected evidence")));
            Console.WriteLine("M5_R34C2B2_REJECTED_EVIDENCE_HOLD_PASS");

            var id=Id();
            (string,string) Approve(string _,string __)=>("verified","Synthetic independently verified intake report");
            await Denied("23514",()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),0,verified,Copy(),Approve));
            var receipt=await client.ReviewIntakeMilestoneAsync(caseId,task,contact,id,1,verified,Copy(),Approve);
            var replay=await client.ReviewIntakeMilestoneAsync(caseId,task,contact,id,1,verified,Copy(),Approve);
            Check(receipt==id && replay==id,"Exact review replay did not return original receipt.");
            await Denied("23505",()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,id,1,verified,Copy(),(_,_)=>("verified","Conflicting synthetic review finding")));
            await Denied("23514",()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,Id(),2,verified,Copy(),Approve));
            Check(Equals(before,await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-UNREVIEWED'")) &&
                await True(admin,$"""
                    SELECT (SELECT count(*) FROM intake_milestone_review WHERE task_id='{task}' AND event_id='{contact}')=2
                    AND EXISTS (SELECT 1 FROM intake_milestone_review r JOIN case_stage_evidence e
                        ON e.agency_id=r.agency_id AND e.id=r.stage_evidence_id
                        WHERE r.id='{id}' AND r.version=2 AND e.event_id='{contact}' AND e.kind='verified_initial_contact'
                        AND e.reviewer_id='R34-REVIEWER' AND e.blob_id=r.blob_id)
                    AND NOT EXISTS (SELECT 1 FROM task_close_receipt WHERE task_id='{task}')
                    AND eisc_verify_audit_chain()
                    """),"Review history, audit, or separate task closure boundary invalid.");
            Console.WriteLine("M5_R34C2B2_EXACT_REVIEW_AND_REPLAY_PASS");
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync(caseId,task,contact,id,1,verified,Copy(),(_,_)=>{
                Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'").GetAwaiter().GetResult();
                return Approve("","");
            }));
            Check(await True(admin,$"SELECT count(*)=2 FROM intake_milestone_review WHERE task_id='{task}' AND event_id='{contact}'"),
                "Revoked operator changed review history.");
            Console.WriteLine("M5_R34C2B2_REVOKED_OPERATOR_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(directory,true); }
        }
    }
}
