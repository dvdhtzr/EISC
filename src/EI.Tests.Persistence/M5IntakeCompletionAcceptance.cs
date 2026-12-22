using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5IntakeCompletionAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity,string prior,string contact,string appointment,string attempt)
    {
        const string caseId="R34-UNREVIEWED";
        var contactTask=(string)(await Scalar(admin,"SELECT id FROM task WHERE case_id='R34-UNREVIEWED' AND kind='initial_contact'"))!;
        var appointmentTask=(string)(await Scalar(admin,"SELECT id FROM task WHERE case_id='R34-UNREVIEWED' AND kind='initial_appointment'"))!;
        Task<TaskCloseResult> Close(string task,string evidence,string key)=>repository.CloseFollowupAsync(identity,
            new TaskCloseCommand(caseId,task,evidence,key,"1"));
        await Reject<InvalidOperationException>(()=>Close(contactTask,contact,"R34-C2-NOREVIEW"));
        await Reject<InvalidOperationException>(()=>Close(contactTask,prior,"R34-C2-SUPERSEDED"));
        await Execute(admin,"""
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES ('AGY-A','R34-C2-REVIEW','R34-UNREVIEWED','R34-REVIEWER','supervisor','documents_review',
                clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
            """);
        await RegisterRevenueBlob(admin,store,"R34-C2-REVIEW-BLOB",new { syntheticIntakeReview=true });
        async Task Review(string id,string kind,string evidence)=>await Execute(admin,$"""
            INSERT INTO case_stage_evidence(agency_id,id,case_id,kind,blob_id,event_id,reviewer_id,created_by,created_at)
            VALUES ('AGY-A','{id}','R34-UNREVIEWED','{kind}','R34-C2-REVIEW-BLOB','{evidence}',
                'R34-REVIEWER','R34-REVIEWER',clock_timestamp());
            """);
        await Review("R34-C2-ATTEMPT","verified_initial_contact",attempt);
        await Review("R34-C2-OLD","verified_initial_contact",prior);
        await Review("R34-C2-APPOINTMENT","verified_initial_appointment",appointment);
        await Reject<InvalidOperationException>(()=>Close(contactTask,attempt,"R34-C2-ATTEMPT"));
        await Reject<InvalidOperationException>(()=>Close(contactTask,appointment,"R34-C2-WRONG-KIND"));
        await Reject<InvalidOperationException>(()=>Close(contactTask,prior,"R34-C2-OLD"));
        await using (var probe=new NpgsqlConnection(Connection("eisc_m2_probe",password)))
        {
            await probe.OpenAsync();
            await Execute(probe,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            try
            {
                await Execute(probe,$"""
                    INSERT INTO task_close_receipt(agency_id,id,case_id,task_id,event_id,actor_id,request_hash,
                        result_json,stage_evidence_id,created_by,created_at)
                    VALUES ('AGY-A',repeat('a',64),'R34-UNREVIEWED','{contactTask}','{attempt}','OSC-001',repeat('b',64),
                        jsonb_build_object(),'R34-C2-ATTEMPT','OSC-001',clock_timestamp());
                    """);
                throw new InvalidOperationException("Runtime forged intake closure receipt.");
            }
            catch(PostgresException e) when(e.SqlState=="23514") { }
        }
        Check(await True(admin,"SELECT count(*)=2 FROM task WHERE case_id='R34-UNREVIEWED' AND kind IN ('initial_contact','initial_appointment') AND status='open'"),
            "Rejected evidence altered intake tasks.");
        Console.WriteLine("M5_R34C2A_REVIEW_AND_RECEIPT_HOLD_PASS");
        var held = (await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!;
        Check(held.Single(x=>x.TaskId==contactTask).Status=="review_required" &&
            held.Single(x=>x.TaskId==appointmentTask).ReadyEventIds.SequenceEqual(new[]{appointment}),
            "Unverified or superseded evidence offered for completion.");
        await VerifyM5IntakeOperatorAsync(admin,password,store,contactTask,appointmentTask,prior,contact,attempt);
        var ready = (await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!;
        Check(ready.Single(x=>x.TaskId==contactTask).ReadyEventIds.SequenceEqual(new[]{contact}) &&
            ready.Single(x=>x.TaskId==contactTask).Status=="ready",
            "Exact reviewed evidence not offered.");
        Console.WriteLine("M5_R34C2B1_SCOPED_COMPLETION_CANDIDATES_PASS");
        var before=await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t)-ARRAY['status','closing_evidence_event_id'] ORDER BY id)::text FROM task t WHERE case_id='R34-UNREVIEWED'");
        var one=await Close(contactTask,contact,"R34-C2-CONTACT");
        var retry=await Close(contactTask,contact,"R34-C2-CONTACT");
        var two=await Close(appointmentTask,appointment,"R34-C2-APPOINTMENT");
        Check(one==retry && one.Status=="closed" && two.Status=="closed" && one.Version==2 && two.Version==2,
            "Intake closure or exact replay failed.");
        Check(Equals(before,await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t)-ARRAY['status','closing_evidence_event_id'] ORDER BY id)::text FROM task t WHERE case_id='R34-UNREVIEWED'")),
            "Closure modified deadline or other task facts.");
        Check(await True(admin,"""
            SELECT count(*)=2 AND bool_and(CASE WHEN t.kind='initial_contact' THEN v.bt_effective_at>t.due_at
                ELSE v.bt_effective_at<=t.due_at END)
            FROM task t JOIN task_close_receipt r ON r.agency_id=t.agency_id AND r.task_id=t.id
            JOIN event v ON v.agency_id=r.agency_id AND v.id=r.event_id
            WHERE t.case_id='R34-UNREVIEWED' AND t.kind IN ('initial_contact','initial_appointment') AND t.status='closed'
                AND r.stage_evidence_id IS NOT NULL AND t.closing_evidence_event_id=v.id
            """),"Original due date and occurrence-based timing were not retained.");
        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"Intake completion audit invalid.");
        Console.WriteLine("M5_R34C2A_REVIEWED_COMPLETION_ORIGINAL_CLOCK_PASS");
        var closed = (await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!;
        Check(closed.Count(x=>x.TaskId==contactTask || x.TaskId==appointmentTask)==2 &&
            closed.Where(x=>x.TaskId==contactTask || x.TaskId==appointmentTask)
                .All(x=>x.Status=="closed_historical" && x.ReadyEventIds.Length==0),
            "Closed task offered for another closure.");
        await VerifyM5ReferralMilestonesAsync(admin,password,store,repository,identity);
    }
}
