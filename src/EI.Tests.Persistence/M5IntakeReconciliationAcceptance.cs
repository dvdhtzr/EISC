using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Domain;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5IntakeReconciliationAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity,AppendEventRequest template,string task,string original,string corrected)
    {
        const string caseId="R34-UNREVIEWED", login="eisc_r34_reconciliation_probe";
        var before=await Scalar(admin,$"SELECT to_jsonb(t)::text FROM task t WHERE id='{task}'");
        var receipt=await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'");
        var events=await Count(admin,"SELECT count(*) FROM event");
        var revenue=await Count(admin,"SELECT count(*) FROM revenue_line");
        var billing=await Count(admin,"SELECT count(*) FROM billing_line");
        var stageEvidence=await Count(admin,"SELECT count(*) FROM case_stage_evidence");
        var dir=Path.Combine(Path.GetTempPath(),"eisc-reconciliation-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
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
            var rejected=Path.Combine(dir,"rejected.pdf");
            var verified=Path.Combine(dir,"verified.pdf");
            await File.WriteAllBytesAsync(rejected,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC RECONCILIATION REJECTED\n%%EOF\n"));
            await File.WriteAllBytesAsync(verified,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC RECONCILIATION VERIFIED\n%%EOF\n"));
            string Id()=>Guid.NewGuid().ToString("N");
            string Copy()=>Path.Combine(dir,Id()+".pdf");
            (string,string) Approve(string _,string __)=>("verified","Synthetic corrected evidence verified");
            async Task Denied(string code,Func<Task> action)
            {
                try { await action(); throw new InvalidOperationException("Expected denial "+code); }
                catch(PostgresException ex) when(ex.SqlState==code) { }
            }
            Task<string> Review(string eventId,string id,int version,string file,
                Func<string,string,(string,string)> review)=>client.ReviewIntakeMilestoneAsync(caseId,task,eventId,id,version,file,Copy(),review,reconciliation:true);
            var absent=Path.Combine(dir,"absent.pdf");
            await Denied("42501",()=>runtime.ReviewIntakeMilestoneAsync(caseId,task,corrected,Id(),0,absent,Copy(),Approve,reconciliation:true));
            await Denied("42501",()=>Review(original,Id(),0,absent,Approve));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync("R34-GOOD",task,corrected,Id(),0,absent,Copy(),Approve,reconciliation:true));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync(caseId,task,corrected,Id(),0,absent,Copy(),Approve));
            Console.WriteLine("M5_R34C2B3B_EXACT_RECONCILIATION_ADMISSION_PASS");
            await Review(corrected,Id(),0,rejected,(_,_)=>("rejected","Synthetic corrected evidence disputed"));
            var projection=(await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            Check(projection.Status=="reconciliation_rejected" && projection.ReadyEventIds.Length==0,"Rejected corrected evidence was not held.");
            await ObserveIntakeBrowserAsync("intake-reconciliation-rejected");
            await Denied("23514",()=>Review(corrected,Id(),1,rejected,Approve));
            await Denied("23514",()=>Review(corrected,Id(),0,verified,Approve));
            var id=Id();
            var reviewed=await Review(corrected,id,1,verified,Approve);
            var reviewReplay=await Review(corrected,id,1,verified,Approve);
            Check(reviewed==id && reviewReplay==id,
                "Reconciliation replay failed.");
            await Denied("23505",()=>Review(corrected,id,1,verified,(_,_)=>("verified","Conflicting independent finding")));
            projection=(await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            Check(projection.Status=="reconciled_historical" && projection.ReadyEventIds.Length==0 &&
                Equals(before,await Scalar(admin,$"SELECT to_jsonb(t)::text FROM task t WHERE id='{task}'")) &&
                Equals(receipt,await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'")) &&
                await Count(admin,"SELECT count(*) FROM event")==events && await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                await Count(admin,"SELECT count(*) FROM billing_line")==billing && await Count(admin,"SELECT count(*) FROM case_stage_evidence")==stageEvidence,
                "Reconciliation changed historical task, closure or financial evidence.");
            Console.WriteLine("M5_R34C2B3B_REJECTED_HOLD_AND_IMMUTABLE_REPLAY_PASS");
            await ObserveIntakeBrowserAsync("intake-reconciliation-verified");
            await Reject<InvalidOperationException>(()=>repository.AppendAsync(identity,template with { PreviousEventId=corrected,
                Facts=template.Facts.Where(f=>f.Id!="intake_initial_contact").ToArray() },
                "R34-RECONCILIATION-REMOVE-MARKER",corrected));
            var later=await repository.AppendAsync(identity,template with { PreviousEventId=corrected,
                Papone=template.Papone! with { Outcome="Synthetic further disputed narrative" } },
                "R34-RECONCILIATION-LATER-CORRECTION",corrected);
            projection=(await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            Check(projection.Status=="reconciliation_required","New correction did not invalidate current reconciliation.");
            await ObserveIntakeBrowserAsync("intake-reconciliation-successor");
            await Denied("42501",()=>Review(corrected,Id(),2,absent,Approve));
            await Denied("23514",()=>Review(later.Event.Id,Id(),0,rejected,Approve));
            await Review(later.Event.Id,Id(),0,rejected,(_,_)=>("rejected","Synthetic later source remains disputed"));
            projection=(await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            Check(projection.Status=="reconciliation_rejected" && projection.ReadyEventIds.Length==0,
                "Invalid corrected report not held.");
            Console.WriteLine("M5_R34C2B3B_SUCCESSOR_INVALIDATION_PASS");
            await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'");
            await Denied("42501",()=>Review(later.Event.Id,Id(),1,absent,Approve));
            Check(await True(admin,$"""
                SELECT count(*)=3 AND bool_and(closure_receipt_id=(SELECT id FROM task_close_receipt WHERE task_id='{task}'))
                    AND NOT has_table_privilege('eisc_runtime','intake_milestone_reconciliation','SELECT')
                    AND NOT has_table_privilege('eisc_packet_operator','intake_milestone_reconciliation','INSERT')
                    AND eisc_verify_audit_chain()
                FROM intake_milestone_reconciliation WHERE task_id='{task}'
                """) && Equals(before,await Scalar(admin,$"SELECT to_jsonb(t)::text FROM task t WHERE id='{task}'")) &&
                Equals(receipt,await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'")),
                "Reconciliation authorization or audit history failed.");
            Console.WriteLine("M5_R34C2B3B_REVOKED_OPERATOR_AND_AUDIT_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(dir,true); }
        }
    }
}
