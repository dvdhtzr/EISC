using System.Text.Json;
using EI.Data;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5PermanentReassignmentAsync(NpgsqlConnection admin,NpgsqlConnection op,
        NpgsqlConnection runtime,string password,string operatorConnection)
    {
        const string c="R34-HANDOVER",old="R34-HANDOVER-OLD",target="R34-HANDOVER-NEW";
        await Execute(admin,"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
            VALUES('AGY-A','R34-HANDOVER-CHILD','child',true,'Synthetic handover child','2025-03-12','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-OLD-PERSON','staff',true,'Synthetic outgoing coordinator',NULL,'TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-NEW-PERSON','staff',true,'Synthetic incoming coordinator',NULL,'TEST',clock_timestamp());
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES('AGY-A','R34-HANDOVER-OLD','R34-HANDOVER-OLD-PERSON','r34-handover-old',ARRAY['coordinator'],
                'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-NEW','R34-HANDOVER-NEW-PERSON','r34-handover-new',ARRAY['coordinator'],
                'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp());
            INSERT INTO "case"(agency_id,id,child_id,referral_date,assigned_coordinator_id,status,created_by,created_at)
            VALUES('AGY-A','R34-HANDOVER','R34-HANDOVER-CHILD','2026-09-10','R34-HANDOVER-OLD','open','TEST',clock_timestamp());
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start","end",approver_id,created_by,created_at)
            VALUES('AGY-A','R34-HANDOVER-APPROVAL','R34-HANDOVER','R34-REVIEWER','supervisor','coordination_assignment',
                clock_timestamp(),NULL,'R34-REVIEWER','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-EVENTS','R34-HANDOVER','R34-HANDOVER-OLD','coordinator','events',
                clock_timestamp(),NULL,'R34-REVIEWER','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-INTAKE','R34-HANDOVER','R34-HANDOVER-OLD','coordinator','intake',
                clock_timestamp(),clock_timestamp()+interval '5 days','R34-REVIEWER','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-EVAL','R34-HANDOVER','R34-HANDOVER-OLD','coordinator','evaluation',
                clock_timestamp(),NULL,'R34-REVIEWER','TEST',clock_timestamp());
            INSERT INTO task(agency_id,id,case_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
            VALUES('AGY-A','R34-HANDOVER-CONTACT','R34-HANDOVER','initial_contact','R34-HANDOVER-OLD',
                  '2026-09-11T20:00:00Z','Synthetic original contact deadline','open','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-PACKET','R34-HANDOVER','mde_packet','R34-HANDOVER-OLD',
                  '2026-10-09T20:00:00Z','Synthetic original packet deadline','open','TEST',clock_timestamp()),
              ('AGY-A','R34-HANDOVER-OTHER','R34-HANDOVER','coordinator_followup','OSC-001',
                  '2026-10-01T20:00:00Z','Synthetic nonprimary task','open','TEST',clock_timestamp());
            """);
        async Task Deny(string state,Func<Task> action)
        {
            try { await action(); }
            catch(PostgresException ex) when(ex.SqlState==state) { return; }
            throw new InvalidOperationException("Expected permanent reassignment denial: "+state);
        }
        string[] sources=["R34-HANDOVER-EVAL","R34-HANDOVER-EVENTS","R34-HANDOVER-INTAKE"];
        string[] tasks=["R34-HANDOVER-CONTACT","R34-HANDOVER-PACKET"];
        async Task Propose(string id,int version)
        {
            await using var cmd=new NpgsqlCommand("""
                SELECT eisc_submit_coverage_proposal(@case,@id,@version,@old,@target,
                    'permanent_reassignment',NULL,@sources,@tasks,'Synthetic permanent handover')::text
                """,op);
            cmd.Parameters.AddWithValue("case",c);
            cmd.Parameters.AddWithValue("id",id);
            cmd.Parameters.AddWithValue("version",version);
            cmd.Parameters.AddWithValue("old",old);
            cmd.Parameters.AddWithValue("target",target);
            cmd.Parameters.AddWithValue("sources",sources);
            cmd.Parameters.AddWithValue("tasks",tasks);
            _=await cmd.ExecuteScalarAsync();
        }
        async Task<string> Activate(NpgsqlConnection conn,string id,string caseId=c)=>
            (string)(await Scalar(conn,"SELECT eisc_activate_permanent_reassignment(@case,@id)::text",
                ("case",caseId),("id",id)))!;
        const string snapshot="""
            SELECT jsonb_build_object('case',(SELECT to_jsonb(c) FROM "case" c WHERE id='R34-HANDOVER'),
                'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id) FROM task t WHERE case_id='R34-HANDOVER'),
                'assignments',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM assignment a WHERE case_id='R34-HANDOVER'))::text
            """;
        var before=await Scalar(admin,snapshot);
        var first=Guid.NewGuid().ToString("N");
        await Propose(first,0);
        await Deny("42501",()=>Activate(runtime,first));
        await Deny("42501",()=>Activate(admin,first));
        await Deny("42501",()=>Activate(op,first,"R34-GOOD"));
        using(var output=new StringWriter())
        using(var input=new StringReader(c+"\n"+first+"\nCANCEL"))
            Check(await CoordinatorCoverageOperator.RunAsync("coverage-reassign",input,output,
                ()=>throw new InvalidOperationException("Cancelled reassignment opened connection."))==2,
                "Cancelled handover accepted.");
        await Execute(admin,"UPDATE user_account SET disabled_at=clock_timestamp() WHERE id='R34-HANDOVER-NEW'");
        try { await Deny("23514",()=>Activate(op,first)); }
        finally { await Execute(admin,"UPDATE user_account SET disabled_at=NULL WHERE id='R34-HANDOVER-NEW'"); }
        Check(Equals(before,await Scalar(admin,snapshot)),"Rejected reassignment changed work.");
        var second=Guid.NewGuid().ToString("N");
        await Propose(second,1);
        await Deny("23514",()=>Activate(op,first));
        await Deny("42501",()=>Execute(op,"SELECT * FROM coordinator_permanent_reassignment"));
        await Deny("42501",()=>Execute(runtime,"UPDATE task SET owner_id='R34-HANDOVER-NEW' WHERE false"));
        Check(await Count(admin,"SELECT count(*) FROM coordinator_permanent_reassignment")==0,
            "Reassignment was implicitly created.");
        Console.WriteLine("M5_R34D4_REASSIGNMENT_ADMISSION_AND_STALE_HOLD_PASS");

        var historical=DateTimeOffset.UtcNow;
        var originalTasks=await Scalar(admin,"""
            SELECT jsonb_agg(to_jsonb(t)-'owner_id' ORDER BY id)::text FROM task t WHERE case_id='R34-HANDOVER'
            """);
        var originalEnd=await Scalar(admin,"SELECT \"end\" FROM assignment WHERE id='R34-HANDOVER-INTAKE'");
        string receipt;
        using(var output=new StringWriter())
        using(var input=new StringReader(c+"\n"+second+"\nACTIVATE REASSIGNMENT "+second))
        {
            Check(await CoordinatorCoverageOperator.RunAsync("coverage-reassign",input,output,()=>operatorConnection)==0,
                "Confirmed permanent handover failed.");
            receipt=(string)(await Scalar(admin,"SELECT result_json::text FROM coordinator_permanent_reassignment WHERE proposal_id=@id",("id",second)))!;
            Check(output.ToString().Contains(receipt,StringComparison.Ordinal),"Exact handover receipt not returned.");
        }
        using(var doc=JsonDocument.Parse(receipt))
        {
            var r=doc.RootElement;
            Check(r.GetProperty("status").GetString()=="permanent_reassignment_activated" &&
                r.GetProperty("previousPrimaryId").GetString()==old && r.GetProperty("targetId").GetString()==target &&
                r.GetProperty("assignments").GetArrayLength()==3 && r.GetProperty("tasks").GetArrayLength()==2,
                "Incomplete permanent receipt.");
        }
        Check(await True(admin,"""
            SELECT (SELECT assigned_coordinator_id='R34-HANDOVER-NEW' AND referral_date='2026-09-10' FROM "case" WHERE id='R34-HANDOVER')
                AND (SELECT count(*)=3 FROM assignment WHERE case_id='R34-HANDOVER' AND agency_user_id='R34-HANDOVER-OLD' AND "end"<=clock_timestamp())
                AND (SELECT count(*)=3 FROM assignment WHERE case_id='R34-HANDOVER' AND agency_user_id='R34-HANDOVER-NEW' AND "start"<=clock_timestamp())
                AND (SELECT count(*)=2 FROM task WHERE case_id='R34-HANDOVER' AND owner_id='R34-HANDOVER-NEW')
                AND (SELECT owner_id='OSC-001' FROM task WHERE id='R34-HANDOVER-OTHER')
            """) && Equals(originalTasks,await Scalar(admin,"""
                SELECT jsonb_agg(to_jsonb(t)-'owner_id' ORDER BY id)::text FROM task t WHERE case_id='R34-HANDOVER'
                """)) && Equals(originalEnd,await Scalar(admin,"""
                SELECT "end" FROM assignment WHERE case_id='R34-HANDOVER' AND agency_user_id='R34-HANDOVER-NEW' AND scope='intake'
                """)),"Handover changed deadline, original referral, unrelated work or finite authority.");
        var repo=new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
        var oldIdentity=new RepositoryIdentity(Agency,old,"coordination");
        var newIdentity=new RepositoryIdentity(Agency,target,"coordination");
        await Reject<UnauthorizedAccessException>(()=>repo.ReadCaseHistoryAsync(oldIdentity,c,DateTimeOffset.UtcNow));
        var now=await repo.ReadCaseHistoryAsync(newIdentity,c,DateTimeOffset.UtcNow);
        var then=await repo.ReadCaseHistoryAsync(newIdentity,c,historical);
        Check(now.Tasks.Length==2 && now.Tasks.All(t=>t.OwnerId==target) &&
            then.Tasks.Length==2 && then.Tasks.All(t=>t.OwnerId==old),
            "Current or historical task ownership projection wrong.");
        Console.WriteLine("M5_R34D4_ATOMIC_TRANSFER_CLOCK_AND_HISTORY_PASS");

        var settled=await Scalar(admin,snapshot);
        Check(await Activate(op,second)==receipt && Equals(settled,await Scalar(admin,snapshot)),
            "Reassignment replay mutated work.");
        await Deny("55000",()=>Execute(admin,"UPDATE coordinator_permanent_reassignment SET result_json=result_json"));
        await Deny("55000",()=>Execute(admin,"DELETE FROM coordinator_permanent_reassignment"));
        await Deny("55000",()=>Execute(admin,"TRUNCATE coordinator_permanent_reassignment"));
        await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-HANDOVER-APPROVAL'");
        await Deny("42501",()=>Activate(op,second));
        Check(await Count(admin,"SELECT count(*) FROM coordinator_permanent_reassignment")==1 &&
            await True(admin,"SELECT eisc_verify_audit_chain()"),"Reassignment receipt or audit history lost.");
        Console.WriteLine("M5_R34D4_IMMUTABLE_REPLAY_AND_REVOKED_OPERATOR_PASS");
    }
}
