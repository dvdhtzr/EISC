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
    private static async Task VerifyM5CombinedIntakeAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity,AppendEventRequest template)
    {
        const string caseId="R34-AMBIG", login="eisc_r34_combined_probe";
        await Execute(admin,"""
            INSERT INTO event(agency_id,id,case_id,kind,author_id,participant_id,channel,
                confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
            VALUES ('AGY-A','R34-COMBINED-PARTICIPANT','R34-AMBIG','contact','OSC-001',
                'R34-CAREGIVER','written_update','[]',clock_timestamp(),clock_timestamp(),'TEST',clock_timestamp());
            """);
        var report=await repository.AppendAsync(identity,template with { CaseId=caseId,
            Facts=[..template.Facts,new ConfirmedFact("intake_initial_appointment","Family requested phone appointment","osc")] },
            "R34-COMBINED-REPORT","new");
        var eventId=report.Event.Id;
        var snapshot=await repository.ReadCoordinatorCaseAsync(identity,caseId);
        var contact=snapshot.History.Tasks.Single(t=>t.Kind=="initial_contact").Id;
        var appointment=snapshot.History.Tasks.Single(t=>t.Kind=="initial_appointment").Id;
        var ordinary=snapshot.History.Tasks.Single(t=>t.Kind=="mde_packet").Id;
        Check(snapshot.IntakeActivity!.Count(a=>a.EventId==eventId)==2,"Combined report did not project both milestones.");
        var original=await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t)-ARRAY['status','closing_evidence_event_id'] ORDER BY t.id)::text FROM task t WHERE case_id='R34-AMBIG'");
        var events=await Count(admin,"SELECT count(*) FROM event");
        var revenue=await Count(admin,"SELECT count(*) FROM revenue_line");
        var billing=await Count(admin,"SELECT count(*) FROM billing_line");
        Task<TaskCloseResult> Close(string task,string key)=>repository.CloseFollowupAsync(identity,new TaskCloseCommand(caseId,task,eventId,key,"1"));
        await Reject<InvalidOperationException>(()=>Close(contact,"R34-COMBINED-NOREVIEW"));
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-combined-"+Guid.NewGuid().ToString("N"));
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
            var source=Path.Combine(directory,"combined.pdf");
            await File.WriteAllBytesAsync(source,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC TWO MILESTONES\n%%EOF\n"));
            Task<string> Review(string task)=>client.ReviewIntakeMilestoneAsync(caseId,task,eventId,
                Guid.NewGuid().ToString("N"),0,source,Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf"),
                (_,_)=>("verified","Synthetic independent milestone review"));
            await Review(contact);
            var contactKey=IntakeBrowserCheckpoint is { } contactBrowser
                ? await contactBrowser("intake-combined-contact") ?? throw new InvalidOperationException("Browser contact receipt missing.")
                : "R34-COMBINED-CONTACT";
            var first=await Close(contact,contactKey);
            await Reject<InvalidOperationException>(()=>Close(appointment,"R34-COMBINED-MISSING-SECOND-REVIEW"));
            snapshot=await repository.ReadCoordinatorCaseAsync(identity,caseId);
            Check(snapshot.IntakeCompletion!.Single(x=>x.TaskId==appointment).Status=="review_required",
                "One milestone approval implicitly approved another.");
            Console.WriteLine("M5_R34C2B3A_SEPARATE_MILESTONE_REVIEW_PASS");
            await Review(appointment);
            snapshot=await repository.ReadCoordinatorCaseAsync(identity,caseId);
            Check(snapshot.IntakeCompletion!.Single(x=>x.TaskId==appointment).ReadyEventIds.Contains(eventId),
                "First milestone closure consumed the second milestone slot.");
            var appointmentKey=IntakeBrowserCheckpoint is { } appointmentBrowser
                ? await appointmentBrowser("intake-combined-appointment") ?? throw new InvalidOperationException("Browser appointment receipt missing.")
                : "R34-COMBINED-APPOINTMENT";
            var second=await Close(appointment,appointmentKey);
            Check(first==await Close(contact,contactKey) && second==await Close(appointment,appointmentKey),
                "Combined closure replay failed.");
            Check(Equals(original,await Scalar(admin,"SELECT jsonb_agg(to_jsonb(t)-ARRAY['status','closing_evidence_event_id'] ORDER BY t.id)::text FROM task t WHERE case_id='R34-AMBIG'")) &&
                await Count(admin,"SELECT count(*) FROM event")==events && await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                await Count(admin,"SELECT count(*) FROM billing_line")==billing &&
                await True(admin,$"""
                    SELECT count(*)=2 AND count(DISTINCT r.stage_evidence_id)=2 AND bool_and(t.status='closed')
                    FROM task_close_receipt r JOIN task t ON t.agency_id=r.agency_id AND t.id=r.task_id
                    WHERE r.case_id='{caseId}' AND r.event_id='{eventId}' AND t.kind IN ('initial_contact','initial_appointment')
                    """),"Combined closure duplicated activity or changed original deadlines.");
            Console.WriteLine("M5_R34C2B3A_SINGLE_EVENT_TWO_CLOSURES_PASS");
            await using var probe=new NpgsqlConnection(Connection("eisc_m2_probe",password));
            await probe.OpenAsync();
            await Execute(probe,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            // The packet task needs its own review; any other task meets the consumed event.
            await Execute(admin,$"""
                INSERT INTO task(agency_id,id,case_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
                VALUES ('AGY-A','R34-COMBINED-FOLLOWUP','{caseId}','coordinator_followup','OSC-001',
                    clock_timestamp(),'Synthetic incompatible task','open','TEST',clock_timestamp());
                """);
            foreach (var (task,message) in new[] {
                (ordinary,"Exact independent intake review required"),
                ("R34-COMBINED-FOLLOWUP","Completion event slot already consumed") })
            {
                try
                {
                    await Execute(probe,$"""
                        INSERT INTO task_close_receipt(agency_id,id,case_id,task_id,event_id,actor_id,request_hash,result_json,created_by,created_at)
                        VALUES ('AGY-A',repeat('c',64),'{caseId}','{task}','{eventId}','OSC-001',repeat('d',64),jsonb_build_object(),'OSC-001',clock_timestamp());
                        """);
                    throw new InvalidOperationException("Shared event accepted for incompatible task.");
                }
                catch(PostgresException e) when(e.SqlState=="23514" && e.MessageText==message) { }
            }
            Check(await True(admin,$"""
                SELECT NOT has_table_privilege('eisc_runtime','task_close_event_claim','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','task_close_event_claim','UPDATE')
                    AND EXISTS (SELECT 1 FROM task_close_event_claim WHERE event_id='{eventId}'
                        AND ordinary_receipt_id IS NULL AND contact_receipt_id IS NOT NULL AND appointment_receipt_id IS NOT NULL)
                    AND EXISTS (SELECT 1 FROM task WHERE id='{ordinary}' AND status='open')
                    AND eisc_verify_audit_chain()
                """),"Independent event claim or audit guard failed.");
            Console.WriteLine("M5_R34C2B3A_INCOMPATIBLE_REUSE_HOLD_PASS");
            if (IntakeBrowserCheckpoint is not null)
            {
                await ObserveIntakeBrowserAsync("intake-combined-correction");
                var after=await repository.ReadCoordinatorCaseAsync(identity,caseId);
                Check(after.IntakeCompletion!.Where(x=>x.TaskId==contact || x.TaskId==appointment)
                    .All(x=>x.Status=="reconciliation_required" && x.ReadyEventIds.Length==0) &&
                    await Count(admin,"SELECT count(*) FROM event")==events+1 &&
                    await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                    await Count(admin,"SELECT count(*) FROM billing_line")==billing &&
                    await True(admin,$"""
                        SELECT count(*)=2 AND bool_and(t.status='closed' AND t.closing_evidence_event_id='{eventId}')
                        FROM task t JOIN task_close_receipt r ON r.agency_id=t.agency_id AND r.task_id=t.id
                        WHERE t.case_id='{caseId}' AND t.kind IN ('initial_contact','initial_appointment')
                        """),"Browser correction changed retained closure or financial evidence.");
                Console.WriteLine("M5_R34_BROWSER_CORRECTION_HISTORY_PASS");
            }
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(directory,true); }
        }
    }
}
