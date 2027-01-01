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
    // Closes an admitted case using only the independent operator and the
    // coordinator's own actions. Nothing here inserts evidence as administrator.
    private static async Task VerifyM5StageEvidenceReviewAsync(NpgsqlConnection admin,string password,
        LocalBlobStore store,ScopedEventRepository repository,RepositoryIdentity identity)
    {
        const string caseId="R34-UNREVIEWED", service="R34-SE-SERVICE", login="eisc_r34_stage_probe";
        await VerifyCaseAccessAdministrationAsync(admin,repository,caseId);
        // The plan and the first-visit task are provisioned separately from this step.
        await Execute(admin,$$"""
            INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
            VALUES ('AGY-A','R34-SE-PLAN','{{caseId}}',1,'2026-10-12T12:00:00Z','2026-10-12','{{caseId}}-BLOB','TEST',clock_timestamp());
            INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,status,created_by,created_at)
            SELECT 'AGY-A',id,'{{caseId}}','R34-SE-PLAN',1,discipline,'weekly',30,'home','home','in_progress','TEST',clock_timestamp()
            FROM (VALUES ('{{service}}','speech'),('R34-SE-COORDINATION','service_coordination')) v(id,discipline);
            INSERT INTO task(agency_id,id,case_id,service_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
            VALUES ('AGY-A','R34-SE-VISIT-TASK','{{caseId}}','{{service}}','confirm_first_visit','OSC-001',
                clock_timestamp(),'synthetic','open','TEST',clock_timestamp());
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,version,created_by,created_at)
            SELECT 'AGY-A','R34-SE-TRANSITION','SYNTHETIC','transition','SYNTHETIC-NOT-AUTHORITATIVE','fixture','2026-09-01',
                '{"late_referral_days_before_birthday":45,"cpse_eligibility_bands":[{"birth_start":"2024-01-01","birth_end":"2024-06-30",
                  "eligibility_start":"2027-01-01","eligibility_end":"2027-08-31"}]}',1,'TEST',clock_timestamp()
            WHERE NOT EXISTS (SELECT 1 FROM policy_rule WHERE activity='transition');
            """);
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-stage-"+Guid.NewGuid().ToString("N"));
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
            var at=new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1).AddHours(16),TimeSpan.Zero);
            string Id()=>Guid.NewGuid().ToString("N");
            async Task<string> Document(string label)
            {
                var path=Path.Combine(directory,label+".pdf");
                await File.WriteAllBytesAsync(path,Encoding.UTF8.GetBytes($"%PDF-1.4\n% SYNTHETIC STAGE {label}\n%%EOF\n"));
                return path;
            }
            StageEvidenceDecision Verified(DateTimeOffset? start=null,DateTimeOffset? end=null)=>
                new("verified","Synthetic independently verified evidence",start ?? at,end);
            async Task<string> Review(string kind,string label,StageEvidenceDecision decision,int version=0,
                string? serviceId=null,string? id=null,string target=caseId,PacketDocumentClient? by=null)
            {
                id??=Id();
                Check(await (by ?? client).ReviewStageEvidenceAsync(target,kind,serviceId,id,version,await Document(label),
                    Path.Combine(directory,Id()+".pdf"),(_,_)=>decision)==id,"Unexpected stage evidence receipt.");
                return PacketDocumentClient.StageEvidenceId(id);
            }
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch (PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected stage evidence rejection: "+state);
            }
            Task<TaskCloseResult> CloseTask(string task,string evidence,string key)=>repository.CloseFollowupAsync(identity,
                new TaskCloseCommand(caseId,task,evidence,key,"1"));
            Task<CompletionResult> Complete(string operation,string evidence)=>repository.CompleteCaseActionAsync(identity,
                new CompletionCommand(caseId,operation,evidence,"R34-SE-"+operation+evidence,"0"));

            // The closing screen must agree with what each completion accepts.
            async Task Screen(string operation,bool recorded,string[] blockers,string[]? evidence=null,string target=caseId)
            {
                var step=(await repository.ReadCaseClosingAsync(identity,target)).Steps.Single(s=>s.Operation==operation);
                Check((step.RecordedAt is not null)==recorded && step.Blockers.ToHashSet().SetEquals(blockers)
                    && step.Evidence.Select(e=>e.EvidenceId).ToHashSet().SetEquals(evidence ?? []),
                    $"Closing screen mismatch: {target} {operation}: {step.RecordedAt} [{string.Join(',',step.Blockers)}] {step.Evidence.Length}");
            }

            // Only the bound, assigned, independent supervisor may register evidence.
            await Denied("42501",()=>Review("verified_ei_closure","runtime",Verified(),
                by:new PacketDocumentClient(Connection("eisc_m2_probe",password),store)));
            await Denied("42501",()=>Review("verified_ei_closure","owner",Verified(),
                by:new PacketDocumentClient(Connection("postgres",password),store)));
            await Denied("42501",()=>Review("verified_ei_closure","other-case",Verified(),target:"R34-GOOD"));
            await Denied("22023",()=>Review("verified_packet_transfer","unsupported",Verified()));
            await Denied("22023",()=>Review("verified_first_visit","no-service",Verified(at,at.AddMinutes(30))));
            await Denied("42501",()=>Review("verified_first_visit","coordination",Verified(at,at.AddMinutes(30)),serviceId:"R34-SE-COORDINATION"));
            await Execute(admin,$"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','R34-SE-CONFLICT','{caseId}','R34-REVIEWER','coordinator','transition',clock_timestamp(),'OSC-001','TEST',clock_timestamp());
                """);
            await Denied("42501",()=>Review("verified_ei_closure","conflict",Verified()));
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-SE-CONFLICT'");
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_packet_operator','stage_evidence_review','INSERT')
                    AND NOT has_table_privilege('eisc_packet_operator','case_stage_evidence','INSERT')
                    AND NOT has_table_privilege('eisc_packet_operator','event','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','stage_evidence_review','SELECT')
                    AND NOT has_table_privilege('eisc_runtime','case_stage_evidence','INSERT')
                    AND NOT has_function_privilege('eisc_runtime','eisc_stage_evidence_source(text,text,text)','EXECUTE')
                    AND NOT has_function_privilege('eisc_packet_operator','eisc_stage_evidence_target(text,text,text)','EXECUTE')
                    AND (SELECT count(*)=0 FROM stage_evidence_review)
                """),"Unexpected stage evidence privileges.");
            Console.WriteLine("M5_STAGE_EVIDENCE_OPERATOR_ADMISSION_PASS");

            // Signed health evidence follow-up, created by the shipped evaluation action.
            var health=(await repository.ScheduleStageTasksAsync(identity,"assign_health_followup",
                new StageTaskCommand(caseId,"R34-SE-HEALTH","0"))).Tasks.Single().Id;
            var healthEvidence=await Review("signed_health_evidence","health",Verified());
            await Denied("23514",()=>Review("signed_health_evidence","health-other",Verified(),1));
            Check((await CloseTask(health,healthEvidence,"R34-SE-CLOSE-HEALTH")).Status=="closed","Health task not closed.");

            // First visit: exact interval, rejection, correction before use, then closure.
            Task<string> Visit(string label,StageEvidenceDecision decision,int version,string? id=null)=>
                Review("verified_first_visit",label,decision,version,service,id);
            await Denied("22023",()=>Visit("visit",Verified(at),0));
            await Denied("23514",()=>Visit("visit",Verified(at,at.AddMinutes(-1)),0));
            await Denied("23514",()=>Visit("visit",Verified(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1)),0));
            await Denied("23514",()=>Visit("visit",Verified(new(2026,10,1,16,0,0,TimeSpan.Zero),new(2026,10,1,17,0,0,TimeSpan.Zero)),0));
            await Visit("visit-rejected",new("rejected","Synthetic unsigned visit record"),0);
            await Denied("23514",()=>Visit("visit-rejected",Verified(at,at.AddMinutes(30)),1));
            await Denied("23514",()=>Visit("visit",Verified(at,at.AddMinutes(30)),0));
            var mistaken=await Visit("visit",Verified(at,at.AddMinutes(20)),1);
            var visitId=Id();
            var visit=await Visit("visit",Verified(at,at.AddMinutes(30)),2,visitId);
            Check(await Visit("visit",Verified(at,at.AddMinutes(30)),2,visitId)==visit,"Exact registration replay failed.");
            await Denied("23505",()=>Visit("visit",Verified(at,at.AddMinutes(40)),2,visitId));
            await Reject<InvalidOperationException>(()=>CloseTask("R34-SE-VISIT-TASK",mistaken,"R34-SE-CLOSE-MISTAKEN"));
            Check((await CloseTask("R34-SE-VISIT-TASK",visit,"R34-SE-CLOSE-VISIT")).Status=="closed","First visit task not closed.");
            await Denied("23514",()=>Visit("visit-late",Verified(at,at.AddMinutes(45)),3));
            Console.WriteLine("M5_STAGE_EVIDENCE_TASKS_CLOSABLE_PASS");

            // A family's written opt-out blocks notification and cannot be replaced here.
            Task<ReviewTransitionResult> Plan(string target)=>repository.ExecuteReviewTransitionAsync(identity,
                new ReviewTransitionCommand(target,"plan_transition",null,null,"R34-SE-PLAN-"+target,"0"));
            await Review("written_opt_out","opt-out",Verified(),target:"R34-AMBIG");
            await Denied("23514",()=>Review("written_opt_out","opt-out-again",Verified(),1,target:"R34-AMBIG"));
            Check(await Plan("R34-AMBIG") is { State:"planned_notification_blocked", Notification.Reason:"written_opt_out" },
                "Verified opt-out did not block notification.");
            await Screen("record_cpse_notification",false,["written_opt_out"],target:"R34-AMBIG");
            Check(await repository.ReadCaseClosingAsync(identity,"R34-AMBIG") is { OptOutVerified:true } optedOut
                && !optedOut.Steps.Single(s=>s.Operation=="close_ei").Blockers.Contains("notification_required"),
                "Verified opt-out still required notification.");
            Console.WriteLine("M5_STAGE_EVIDENCE_OPT_OUT_PASS");

            // Notification, approval, and only then the coordinator's closure. The parent's notice is a fixture: it
            // was given long enough ago for the district to be told.
            await Execute(admin,$"""
                INSERT INTO transition_notice(agency_id,id,case_id,given_on,method,note,entered_by,created_at)
                SELECT agency_id,md5(id||'notice'),id,current_date-40,'in_person','Synthetic notice before the district is told',assigned_coordinator_id,now()
                FROM "case" WHERE id='{caseId}';
                -- The closing reason and the official exit, as the closing page needs them.
                INSERT INTO case_closing_fact(agency_id,id,case_id,kind,occurred_on,source,reason,requested_on,reference,entered_by,created_at)
                SELECT c.agency_id,md5(c.id||k.kind),c.id,k.kind,current_date-1,'Synthetic fixture',CASE WHEN k.kind='reason' THEN 'transition_to_preschool' END,
                    CASE WHEN k.kind='reason' THEN current_date END,CASE WHEN k.kind='official_exit' THEN 'STATE-EXIT' END,c.assigned_coordinator_id,now()
                FROM "case" c,(VALUES ('reason'),('official_exit')) k(kind) WHERE c.id='{caseId}';
                """);
            await Screen("plan_transition",false,[]);
            await Screen("record_cpse_notification",false,["transition_plan_required","notification_evidence_required"]);
            await Plan(caseId);
            await Screen("plan_transition",true,[]);
            var closure=await Review("verified_ei_closure","closure",Verified());
            await Reject<InvalidOperationException>(()=>Complete("close_ei",closure));
            var notification=await Review("verified_cpse_notification","notification",Verified());
            await Reject<InvalidOperationException>(()=>Complete("close_ei",notification));
            await Screen("record_cpse_notification",false,[],[notification]);
            await Screen("close_ei",false,["notification_required","open_tasks"],[closure]);
            await Complete("record_cpse_notification",notification);
            Check(await True(admin,$"SELECT status='open' FROM \"case\" WHERE id='{caseId}'"),"Registration alone closed the case.");
            await Screen("record_cpse_notification",true,[]);
            await Screen("close_ei",false,["open_tasks"],[closure]);
            // The coordinator's own remaining follow-up still holds closure until it is finished.
            await Reject<InvalidOperationException>(()=>Complete("close_ei",closure));
            foreach (var open in (await repository.ReadCoordinatorCaseAsync(identity,caseId)).History.Tasks
                .Where(t=>t.Status=="open" && t.Kind=="coordinator_followup"))
            {
                var done=await repository.AppendAsync(identity,new AppendEventRequest(caseId,"coordinator_followup_completed",
                    null,"written_update",null,null,[new ConfirmedFact(open.Id,"Synthetic follow-up finished","osc")],null,at,null),
                    "R34-SE-DONE-"+open.Id,"new");
                await CloseTask(open.Id,done.Event.Id,"R34-SE-CLOSE-"+open.Id);
            }
            await Screen("close_ei",false,[],[closure]);
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE scope='transition' AND case_id='"+caseId+"'");
            await Reject<UnauthorizedAccessException>(()=>repository.ReadCaseClosingAsync(identity,caseId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE scope='transition' AND case_id='"+caseId+"'");
            Check((await Complete("close_ei",closure)).State=="closed" && await True(admin,$"""
                SELECT status='closed' AND NOT EXISTS (SELECT 1 FROM task WHERE case_id='{caseId}' AND status='open')
                    AND (SELECT count(*)=6 AND bool_and(e.reviewer_id='R34-REVIEWER' AND e.event_id=e.id)
                        FROM stage_evidence_review r LEFT JOIN case_stage_evidence e
                            ON e.agency_id=r.agency_id AND e.id=r.stage_evidence_id
                        WHERE r.case_id='{caseId}')
                    AND eisc_verify_audit_chain()
                FROM "case" WHERE id='{caseId}'
                """),"Admitted case could not be closed from registered evidence.");
            await Screen("close_ei",true,[]);
            await Denied("42501",()=>Review("verified_ei_closure","after-closure",Verified(),1));
            Console.WriteLine("M5_ADMITTED_CASE_CLOSED_END_TO_END_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(directory,true); }
        }
    }
}
