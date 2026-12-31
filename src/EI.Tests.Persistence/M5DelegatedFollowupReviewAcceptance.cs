using System.Text;
using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5DelegatedFollowupReviewAsync(NpgsqlConnection admin,string password,
        ScopedEventRepository repo,RepositoryIdentity primary,string caseId,string task,string reportId,
        AppendEventRequest template,string original,string current,
        string primaryPassword,byte[] primarySecret,byte[] browserKey)
    {
        const string login="eisc_r34_followup_review_probe", reviewer="R34-D2C4-REVIEWER";
        var secret=LocalCredentialCrypto.NewToken();
        var dir=Path.Combine(Path.GetTempPath(),"eisc-delegated-review-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        await Execute(admin,$"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES('AGY-A','R34-D2C4-REVIEWER-PERSON','staff',true,'Synthetic independent followup reviewer','TEST',clock_timestamp());
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES('AGY-A','{reviewer}','R34-D2C4-REVIEWER-PERSON','r34-d2c4-reviewer',ARRAY['supervisor'],
                'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp());
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','{reviewer}');
            """);
        try
        {
            using var store=new LocalBlobStore(new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),RequiredEnvironment("EISC_M2_BLOB_SECRET"));
            var client=new PacketDocumentClient(Connection(login,secret),store);
            var runtime=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            string Id()=>Guid.NewGuid().ToString("N");
            string Copy()=>Path.Combine(dir,Id()+".pdf");
            var rejected=Path.Combine(dir,"rejected.pdf");
            var verified=Path.Combine(dir,"verified.pdf");
            var reconciled=Path.Combine(dir,"reconciled.pdf");
            var absent=Path.Combine(dir,"absent.pdf");
            await File.WriteAllBytesAsync(rejected,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC DELEGATED FOLLOWUP REJECTED\n%%EOF\n"));
            await File.WriteAllBytesAsync(verified,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC DELEGATED FOLLOWUP VERIFIED\n%%EOF\n"));
            await File.WriteAllBytesAsync(reconciled,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC DELEGATED FOLLOWUP RECONCILED\n%%EOF\n"));
            (string,string) Approve(string _,string __)=>("verified","Synthetic independent primary followup verified");
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch(PostgresException ex) when(ex.SqlState==state) { return; }
                throw new InvalidOperationException("Expected delegated followup review denial: "+state);
            }
            Task<string> Review(string eventId,string id,int version,string file,Func<string,string,(string,string)> decision,
                bool reconciliation=false)=>client.ReviewIntakeMilestoneAsync(caseId,task,eventId,id,version,file,Copy(),decision,reconciliation:reconciliation);
            Task<TaskCloseResult> Close(string eventId,string key)=>repo.CloseFollowupAsync(primary,new TaskCloseCommand(caseId,task,eventId,key,"1"));
            string taskSql=$"SELECT to_jsonb(t)::text FROM task t WHERE id='{task}'";
            string immutableTaskSql=$"SELECT (to_jsonb(t)-ARRAY['status','closing_evidence_event_id'])::text FROM task t WHERE id='{task}'";
            string linkSql=$"SELECT to_jsonb(f)::text FROM coordinator_delegated_followup f WHERE report_id='{reportId}'";
            var taskBefore=await Scalar(admin,taskSql);
            var immutableTask=await Scalar(admin,immutableTaskSql);
            var linkBefore=await Scalar(admin,linkSql);
            var revenue=await Count(admin,"SELECT count(*) FROM revenue_line");
            var billing=await Count(admin,"SELECT count(*) FROM billing_line");

            await Denied("42501",()=>Review(current,Id(),0,absent,Approve));
            await Execute(admin,$"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','R34-D2C4-REVIEW-SCOPE','{caseId}','{reviewer}','supervisor','documents_review',
                    clock_timestamp(),'{reviewer}','TEST',clock_timestamp());
                """);
            await Denied("42501",()=>runtime.ReviewIntakeMilestoneAsync(caseId,task,current,Id(),0,absent,Copy(),Approve));
            await Denied("42501",()=>Review(original,Id(),0,absent,Approve));
            await Denied("42501",()=>Review(reportId,Id(),0,absent,Approve));
            await Denied("42501",()=>client.ReviewIntakeMilestoneAsync("R34-AMBIG",task,current,Id(),0,absent,Copy(),Approve));
            await Reject<InvalidOperationException>(()=>Close(current,Id()));
            Console.WriteLine("M5_R34D2C4A_INDEPENDENT_REVIEW_ADMISSION_PASS");

            await Review(current,Id(),0,rejected,(_,_)=>
                ("rejected","Synthetic incomplete primary followup evidence"));
            await Reject<InvalidOperationException>(()=>Close(current,Id()));
            await Denied("23514",()=>Review(current,Id(),1,rejected,Approve));
            var reviewId=Id();
            var reviewed=await Review(current,reviewId,1,verified,Approve);
            var reviewReplay=await Review(current,reviewId,1,verified,Approve);
            Check(reviewed==reviewId && reviewReplay==reviewId,"Exact independent review replay failed.");
            Check(Equals(taskBefore,await Scalar(admin,taskSql)) && Equals(linkBefore,await Scalar(admin,linkSql)),
                "Independent review implicitly changed the task or original link.");
            Console.WriteLine("M5_R34D2C4A_REJECTED_HOLD_AND_REVIEW_REPLAY_PASS");

            await Reject<InvalidOperationException>(()=>Close(original,Id()));
            var closeId=Id();
            var closed=await Close(current,closeId);
            Check(closed.Status=="closed" && closed.Version==2 && closed==await Close(current,closeId),
                "Explicit reviewed closure or exact replay failed.");
            Check(Equals(immutableTask,await Scalar(admin,immutableTaskSql)) &&
                await True(admin,$"""
                    SELECT EXISTS(SELECT 1 FROM task_close_receipt r JOIN intake_milestone_review v
                        ON v.agency_id=r.agency_id AND v.stage_evidence_id=r.stage_evidence_id
                        WHERE r.task_id='{task}' AND r.event_id='{current}' AND v.id='{reviewId}'
                          AND v.reviewer_id='{reviewer}')
                    """),"Closure did not preserve original task facts and exact independent receipt.");
            Console.WriteLine("M5_R34D2C4A_EXPLICIT_CLOSURE_ORIGINAL_CLOCK_PASS");

            var closedTask=await Scalar(admin,taskSql);
            var receipt=await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'");
            var later=await repo.AppendAsync(primary,template with {PreviousEventId=current,
                Papone=template.Papone! with {Outcome="Synthetic clarification after reviewed closure"}},Id(),current);
            var held=(await repo.ReadCoordinatorCaseAsync(primary,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            Check(held.Status=="reconciliation_required" && held.ReadyEventIds.Length==0,"Corrected closed evidence did not hold.");
            await Denied("42501",()=>Review(current,Id(),0,absent,Approve,true));
            await Reject<InvalidOperationException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(
                primary,caseId,reportId,later.Event.Id,Id()));
            var reconciliationId=Id();
            var reconciledId=await Review(later.Event.Id,reconciliationId,0,reconciled,Approve,true);
            var reconciledReplay=await Review(later.Event.Id,reconciliationId,0,reconciled,Approve,true);
            Check(reconciledId==reconciliationId && reconciledReplay==reconciliationId,
                "Explicit historical reconciliation or replay failed.");
            var projection=(await repo.ReadCoordinatorCaseAsync(primary,caseId)).IntakeCompletion!.Single(x=>x.TaskId==task);
            using var delegated=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primary,caseId,reportId));
            Check(projection.Status=="reconciled_historical" && projection.ReadyEventIds.Length==0 &&
                delegated.RootElement.GetProperty("status").GetString()=="superseded_evidence_hold" &&
                Equals(linkBefore,await Scalar(admin,linkSql)) && Equals(closedTask,await Scalar(admin,taskSql)) &&
                Equals(receipt,await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'")) &&
                await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                await Count(admin,"SELECT count(*) FROM billing_line")==billing &&
                await True(admin,"SELECT eisc_verify_audit_chain()"),
                "Historical reconciliation modified immutable provenance, closure, financial evidence or audit.");
            await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'");
            await Denied("42501",()=>Review(later.Event.Id,reconciliationId,0,absent,Approve,true));
            Console.WriteLine("M5_R34D2C4A_HISTORICAL_RECONCILIATION_AND_PROVENANCE_HOLD_PASS");
            // The existing independent decision is necessary, but does not acknowledge the delegated provenance.
            var recipient=new RepositoryIdentity(Agency,"R34-COVERAGE-TARGET","coordination");
            await Reject<UnauthorizedAccessException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(
                recipient,caseId,reportId,later.Event.Id,reconciliationId));
            await Reject<UnauthorizedAccessException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(
                primary,"R34-AMBIG",reportId,later.Event.Id,reconciliationId));
            await Reject<InvalidOperationException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(
                primary,caseId,reportId,current,reconciliationId));
            await Reject<InvalidOperationException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(
                primary,caseId,reportId,later.Event.Id,Id()));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_followup_reconciliation")==0 &&
                await True(admin,"""
                    SELECT NOT has_table_privilege('eisc_runtime','coordinator_delegated_followup_reconciliation','SELECT')
                    AND NOT has_table_privilege('eisc_runtime','coordinator_delegated_followup_reconciliation','INSERT')
                    AND NOT has_function_privilege('eisc_packet_operator','eisc_delegated_followup_reconciliation(text,text,text,text,text)','EXECUTE')
                    AND NOT has_function_privilege('eisc_coverage_operator','eisc_delegated_followup_reconciliation(text,text,text,text,text)','EXECUTE')
                    """),"Direct access or inexact provenance reconciliation was permitted.");
            Console.WriteLine("M5_R34D2C4B_EXACT_INDEPENDENT_RECEIPT_ADMISSION_PASS");

            await VerifyM5DelegatedFollowupBrowserMutationAsync(admin,password,primaryPassword,primarySecret,browserKey,
                caseId,reportId,later.Event.Id,reconciliationId);
            var provenance=await repo.ReconcileDelegatedPrimaryFollowupAsync(primary,caseId,reportId,later.Event.Id,reconciliationId);
            Check(await repo.ReconcileDelegatedPrimaryFollowupAsync(primary,caseId,reportId,later.Event.Id,reconciliationId)==provenance,
                "Exact provenance acknowledgement replay failed.");
            using(var read=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primary,caseId,reportId)))
                Check(read.RootElement.GetProperty("status").GetString()=="primary_followup_reconciled" &&
                    read.RootElement.GetProperty("link").GetProperty("eventId").GetString()==original &&
                    read.RootElement.GetProperty("reconciliation").GetProperty("eventId").GetString()==later.Event.Id &&
                    read.RootElement.GetProperty("reconciliation").GetProperty("reviewId").GetString()==reconciliationId,
                    "Exact acknowledged lineage was not projected alongside the immutable original.");
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_delegated_followup_reconciliation"));
            await Denied("55000",()=>Execute(admin,"UPDATE coordinator_delegated_followup_reconciliation SET event_id=event_id"));
            await Denied("55000",()=>Execute(admin,"TRUNCATE coordinator_delegated_followup_reconciliation"));
            var provenanceRow=await Scalar(admin,$"SELECT to_jsonb(x)::text FROM coordinator_delegated_followup_reconciliation x WHERE report_id='{reportId}'");
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_followup_reconciliation")==1 &&
                Equals(linkBefore,await Scalar(admin,linkSql)) && Equals(closedTask,await Scalar(admin,taskSql)) &&
                Equals(receipt,await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'")),
                "Provenance acknowledgement modified historical link, task or closure.");
            Console.WriteLine("M5_R34D2C4B_IMMUTABLE_ACKNOWLEDGEMENT_AND_REPLAY_PASS");

            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-EVENTS'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedPrimaryFollowupAsync(primary,caseId,reportId));
            await Reject<UnauthorizedAccessException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(primary,caseId,reportId,later.Event.Id,reconciliationId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'");
            Console.WriteLine("M5_R34D2C4B_LIVE_SCOPE_AND_REPLAY_DENIAL_PASS");

            var successor=await repo.AppendAsync(primary,template with {PreviousEventId=later.Event.Id,
                Papone=template.Papone! with {Outcome="Synthetic further primary correction after provenance acknowledgement"}},Id(),later.Event.Id);
            await Reject<InvalidOperationException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(primary,caseId,reportId,later.Event.Id,reconciliationId));
            await Reject<InvalidOperationException>(()=>repo.ReconcileDelegatedPrimaryFollowupAsync(primary,caseId,reportId,successor.Event.Id,reconciliationId));
            using(var read=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primary,caseId,reportId)))
                Check(read.RootElement.GetProperty("status").GetString()=="superseded_evidence_hold",
                    "Later correction did not invalidate acknowledged provenance.");
            Check(Equals(provenanceRow,await Scalar(admin,$"SELECT to_jsonb(x)::text FROM coordinator_delegated_followup_reconciliation x WHERE report_id='{reportId}'")) &&
                Equals(linkBefore,await Scalar(admin,linkSql)) && Equals(closedTask,await Scalar(admin,taskSql)) &&
                Equals(receipt,await Scalar(admin,$"SELECT to_jsonb(r)::text FROM task_close_receipt r WHERE task_id='{task}'")) &&
                await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                await Count(admin,"SELECT count(*) FROM billing_line")==billing &&
                await True(admin,$"""
                    SELECT count(*)=1 FROM audit_event WHERE action='delegated_provenance_reconciled' AND target_id='{reportId}'
                    """) && await True(admin,"SELECT eisc_verify_audit_chain()"),
                "Successor invalidation changed historical provenance, closure, finance or audit.");
            Console.WriteLine("M5_R34D2C4B_SUCCESSOR_INVALIDATION_AND_AUDIT_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(dir,true); }
        }
    }
}
