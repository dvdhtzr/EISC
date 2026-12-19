using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5ReferralClockAsync(NpgsqlConnection admin,string password,bool includeException=false,bool includeExceptionReview=false)
    {
        // Isolated fictional actors and independent source registration only.
        await Execute(admin,"""
            UPDATE user_account SET disabled_at=NULL,argon2_hash='DISPOSABLE-TEST-ONLY',
                totp_secret='DISPOSABLE-TEST-ONLY' WHERE id='OSC-001';
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
            VALUES ('AGY-A','R34-REVIEWER-PERSON','staff',true,'Synthetic reviewer',NULL,'TEST',clock_timestamp()),
                   ('AGY-A','R34-CHILD','child',true,'Synthetic new child','2024-05-15','TEST',clock_timestamp()),
                   ('AGY-A','R34-AMBIGUOUS','child',true,' maya example ','2024-03-04','TEST',clock_timestamp()),
                   ('AGY-A','R34-MISSING','child',true,'Synthetic incomplete child',NULL,'TEST',clock_timestamp()),
                   ('AGY-A','R34-NUMBER','child',true,'Synthetic number conflict','2024-01-01','TEST',clock_timestamp()),
                   ('AGY-A','R34-UNREVIEWED','child',true,'Synthetic unreviewed child','2024-01-01','TEST',clock_timestamp());
            UPDATE "case" SET ei_number='SYNTHETIC-DEMO-001' WHERE id='DEMO-001';
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES ('AGY-A','R34-REVIEWER','R34-REVIEWER-PERSON','r34-reviewer',ARRAY['supervisor'],
                'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp());
            """);
        using var store = new LocalBlobStore(new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),RequiredEnvironment("EISC_M2_BLOB_SECRET"));
        await store.ProvisionBucketsAsync();
        foreach (var (id,child,day) in new[] {
            ("R34-GOOD","R34-CHILD","2026-09-05"),
            ("R34-SECOND","R34-CHILD","2026-09-06"),
            ("R34-DUPLICATE","CHD-001","2026-09-06"),
            ("R34-AMBIG","R34-AMBIGUOUS","2026-09-06"),
            ("R34-INCOMPLETE","R34-MISSING","2026-09-06"),
            ("R34-NUMBER","R34-NUMBER","2026-09-06"),
            ("R34-UNREVIEWED","R34-UNREVIEWED","2026-09-06") })
        {
            await RegisterRevenueBlob(admin,store,id+"-BLOB",new { id,child,referralDate=day });
            await Execute(admin,$"""
                INSERT INTO referral_admission_evidence(agency_id,id,case_id,child_id,
                    coordinator_id,reviewer_id,referral_date,blob_id,created_by,created_at)
                VALUES ('AGY-A','{id}-EVIDENCE','{id}','{child}','OSC-001','R34-REVIEWER',
                    '{day}','{id}-BLOB','R34-REVIEWER',clock_timestamp());
                """);
        }
        await Execute(admin,"""
            INSERT INTO referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                decision,reviewed_name,reviewed_birth_date,ei_number,finding)
            SELECT e.agency_id,e.id,1,e.reviewer_id,e.blob_id,'verified',p.display_name,p.birth_date,
                CASE WHEN e.child_id IN ('CHD-001','R34-NUMBER') THEN 'SYNTHETIC-DEMO-001'
                    WHEN e.child_id='R34-CHILD' THEN 'SYNTHETIC-R34-GOOD' ELSE 'SYNTHETIC-R34-AMBIG' END,
                'Synthetic independent identity review'
            FROM referral_admission_evidence e JOIN person p ON p.agency_id=e.agency_id AND p.id=e.child_id
            WHERE e.id<>'R34-UNREVIEWED-EVIDENCE' AND p.birth_date IS NOT NULL;
            """);
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
        var identity = new RepositoryIdentity(Agency,"OSC-001","coordination");
        Task<ReferralAdmissionResult> Admit(string id,string key) => repository.AdmitReferralAsync(
            identity,new ReferralAdmissionCommand(id+"-EVIDENCE",key,"0"));
        var cases=await Count(admin,"SELECT count(*) FROM \"case\"");
        var assignments=await Count(admin,"SELECT count(*) FROM assignment");
        var tasks=await Count(admin,"SELECT count(*) FROM task");
        async Task Unchanged()
        {
            Check(await Count(admin,"SELECT count(*) FROM \"case\"")==cases &&
                await Count(admin,"SELECT count(*) FROM assignment")==assignments &&
                await Count(admin,"SELECT count(*) FROM task")==tasks &&
                await Count(admin,"SELECT count(*) FROM referral_admission_receipt")==0,
                "Rejected referral created business state.");
        }
        await Reject<InvalidOperationException>(()=>Admit("R34-GOOD","R34-KEY"));
        await Unchanged();
        Console.WriteLine("M5_R34A_MISSING_POLICY_ATOMIC_HOLD_PASS");
        await Execute(admin,"""
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,
                effective_from,rule_json,version,created_by,created_at)
            SELECT 'AGY-A','R34-'||activity,'SYNTHETIC',activity,'SYNTHETIC-NOT-AUTHORITATIVE','fixture',
                '2026-01-01'::date,jsonb_build_object('calendar_days',days,'anchor_is_day_one',true),
                1,'TEST',clock_timestamp()
            FROM (VALUES ('initial_contact',2),('initial_appointment',7),('mde_packet',30)) AS p(activity,days);
            """);
        foreach (var id in new[] {"R34-DUPLICATE","R34-AMBIG","R34-INCOMPLETE","R34-NUMBER","R34-UNREVIEWED"})
            await Reject<InvalidOperationException>(()=>Admit(id,id));
        await Unchanged();
        Check(await Count(admin,"SELECT count(*) FROM referral_admission_evidence")==7,
            "Identity hold discarded source evidence.");
        // Exercise the independent database guard as the restricted runtime.
        await using (var runtime = new NpgsqlConnection(Connection("eisc_m2_probe",password)))
        {
            await runtime.OpenAsync();
            await Execute(runtime,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            try
            {
                await Execute(runtime,"""
                    INSERT INTO "case"(agency_id,id,child_id,referral_date,
                        assigned_coordinator_id,status,created_by,created_at)
                    VALUES ('AGY-A','R34-DIRECT-DUPLICATE','CHD-001','2026-09-07',
                        'OSC-001','open','OSC-001',clock_timestamp());
                    """);
                throw new InvalidOperationException("Direct runtime insertion bypassed identity hold.");
            }
            catch (PostgresException ex) when (ex.SqlState=="23514" &&
                ex.MessageText=="Referral identity requires independent resolution") { }
        }
        await Unchanged();
        Console.WriteLine("M5_R34A_IDENTITY_HOLD_PASS");
        var results=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Admit("R34-GOOD","R34-KEY")));
        Check(results.All(r=>r.CaseId=="R34-GOOD" && r.KnownAt==results[0].KnownAt),"Replay mismatch.");
        Check(await Count(admin,"SELECT count(*) FROM \"case\"")==cases+1 &&
            await Count(admin,"SELECT count(*) FROM assignment")==assignments+3 &&
            await Count(admin,"SELECT count(*) FROM task")==tasks+4 &&
            await Count(admin,"SELECT count(*) FROM referral_admission_receipt")==1,
            "Admission did not commit exactly one case, three assignments and four tasks.");
        Check(await True(admin,"""
            SELECT count(*)=4 AND bool_and(t.created_at=c.created_at AND t.owner_id='OSC-001'
                AND t.status='open' AND (t.due_at AT TIME ZONE 'America/New_York')::date=CASE t.kind
                    WHEN 'initial_contact' THEN '2026-09-06'::date
                    WHEN 'initial_appointment' THEN '2026-09-11'::date
                    WHEN 'mde_packet' THEN '2026-10-04'::date
                    WHEN 'referral_day_45' THEN '2026-10-19'::date END
                AND t.deadline_basis LIKE '%:anchor:2026-09-05:due:%')
            FROM task t JOIN "case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
            WHERE c.id='R34-GOOD'
            """),"Original task deadlines incorrect.");
        await Reject<InvalidOperationException>(()=>Admit("R34-SECOND","R34-SECOND"));
        await Reject<InvalidOperationException>(()=>Admit("R34-GOOD","R34-OTHER-KEY"));
        await Reject<InvalidOperationException>(()=>Admit("R34-SECOND","R34-KEY"));
        Console.WriteLine("M5_R34A_ATOMIC_ORIGINAL_CLOCK_PASS");
        // Later policy knowledge cannot silently rebase an admitted clock.
        await Execute(admin,"""
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,
                effective_from,rule_json,version,created_by,created_at)
            SELECT agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,
                jsonb_build_object('calendar_days',31,'anchor_is_day_one',true),2,'TEST',clock_timestamp()
            FROM policy_rule WHERE id='R34-mde_packet' AND version=1;
            """);
        var read=await repository.ReadOperationalStageAsync(identity,"intake",new StageReadCommand("R34-GOOD"));
        var packet=read.Decision.GetProperty("deadlines").EnumerateArray().Single(d=>
            d.GetProperty("activity").GetString()=="mde_packet");
        Check(packet.GetProperty("due").GetString()=="2026-10-04" &&
            packet.GetProperty("policyVersion").GetInt32()==1,"Projection rebased the original clock.");
        var schedule=await repository.ScheduleStageTasksAsync(identity,"start_referral_clock",
            new StageTaskCommand("R34-GOOD","R34-SCHEDULE","0"));
        Check(schedule.Tasks.Length==4 && schedule.Tasks.Single(t=>t.Kind=="mde_packet").DueLocalDate==new DateOnly(2026,10,4) &&
            await Count(admin,"SELECT count(*) FROM task")==tasks+4,"Legacy scheduling duplicated or rebased tasks.");
        var queue=await repository.ReadWorkQueueAsync(identity);
        Check(queue.Tasks.Count(t=>t.CaseId=="R34-GOOD")==4,"Admitted clock missing from coordinator queue.");
        var health=await repository.ScheduleStageTasksAsync(identity,"assign_health_followup",
            new StageTaskCommand("R34-GOOD","R34-HEALTH","0"));
        Check(health.Tasks.Single().DueLocalDate==new DateOnly(2026,10,4),
            "Health follow-up rebased the original packet deadline.");
        await Execute(admin,"""
            UPDATE assignment SET "end"=clock_timestamp() WHERE case_id='R34-GOOD' AND scope='events';
            """);
        await Reject<UnauthorizedAccessException>(()=>Admit("R34-GOOD","R34-KEY"));
        await Reject<UnauthorizedAccessException>(()=>repository.ReadOperationalStageAsync(identity,"intake",new StageReadCommand("R34-GOOD")));
        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"Referral audit chain invalid.");
        Console.WriteLine("M5_R34A_FROZEN_CLOCK_AND_REVOKED_ACCESS_PASS");
        Console.WriteLine("M5_R34A_REFERRAL_CLOCK_PASS");
        Check(await True(admin,"""
            SELECT ei_number='SYNTHETIC-R34-GOOD' FROM "case" WHERE id='R34-GOOD'
            """),"Verified official number was not admitted.");
        Check(await True(admin,"""
            SELECT NOT has_table_privilege('eisc_m2_probe','referral_identity_review','INSERT')
                AND NOT has_table_privilege('eisc_m2_probe','referral_identity_review','UPDATE')
                AND NOT has_table_privilege('eisc_m2_probe','referral_identity_review','DELETE')
            """),"Runtime can fabricate identity review.");
        // Retain the earlier ambiguous review and distinguish the exact known peer.
        await Execute(admin,"""
            INSERT INTO referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                decision,reviewed_name,reviewed_birth_date,ei_number,distinct_peers,finding)
            SELECT agency_id,evidence_id,2,reviewer_id,blob_id,'verified',reviewed_name,reviewed_birth_date,
                ei_number,jsonb_build_object('CHD-001','SYNTHETIC-DEMO-001'),'Synthetic distinct official identities'
            FROM referral_identity_review WHERE evidence_id='R34-AMBIG-EVIDENCE' AND version=1;
            """);
        var resolved=await Admit("R34-AMBIG","R34-RESOLVED");
        Check(resolved.CaseId=="R34-AMBIG" && await True(admin,"""
            SELECT (SELECT ei_number='SYNTHETIC-R34-AMBIG' FROM "case" WHERE id='R34-AMBIG')
               AND (SELECT count(*)=2 FROM referral_identity_review WHERE evidence_id='R34-AMBIG-EVIDENCE')
               AND (SELECT identity_review_version=2 FROM referral_admission_receipt WHERE evidence_id='R34-AMBIG-EVIDENCE')
               AND (SELECT count(*)=4 FROM task WHERE case_id='R34-AMBIG')
               AND (SELECT referral_date='2026-09-06'::date FROM "case" WHERE id='R34-AMBIG')
            """),"Resolved distinct identity did not retain its original referral clock.");
        Console.WriteLine("M5_R34B1_DISTINCT_IDENTITY_RESOLUTION_PASS");
        await Execute(admin,"""
            INSERT INTO referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                decision,reviewed_name,reviewed_birth_date,ei_number,finding)
            SELECT e.agency_id,e.id,1,e.reviewer_id,e.blob_id,'verified',p.display_name,p.birth_date,
                'SYNTHETIC-R34-UNREVIEWED','Synthetic original review'
            FROM referral_admission_evidence e JOIN person p ON p.agency_id=e.agency_id AND p.id=e.child_id
            WHERE e.id='R34-UNREVIEWED-EVIDENCE';
            INSERT INTO referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                decision,reviewed_name,reviewed_birth_date,finding)
            SELECT agency_id,evidence_id,2,reviewer_id,blob_id,'hold',reviewed_name,reviewed_birth_date,
                'Synthetic conflict discovered after review'
            FROM referral_identity_review WHERE evidence_id='R34-UNREVIEWED-EVIDENCE' AND version=1;
            """);
        await Reject<InvalidOperationException>(()=>Admit("R34-UNREVIEWED","R34-HELD"));
        Check(await True(admin,"""
            SELECT NOT EXISTS (SELECT 1 FROM "case" WHERE id='R34-UNREVIEWED')
              AND (SELECT count(*)=2 FROM referral_identity_review WHERE evidence_id='R34-UNREVIEWED-EVIDENCE')
            """),"Latest hold did not supersede earlier approval.");
        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"Identity resolution audit chain invalid.");
        Console.WriteLine("M5_R34B1_OFFICIAL_IDENTITY_AND_HOLD_PASS");
        await VerifyM5DecisionAuthorityAsync(admin,password,store,repository,identity);
        await VerifyM5DecisionAuthorityOperatorAsync(admin,password,store,repository,identity);
        await VerifyM5ReferralIdentityOperatorAsync(admin,password,store,repository,identity);
        await VerifyM5IntakeActivityAsync(admin,password,store,repository,identity);
        if (includeException) await VerifyM5ReferralExceptionAsync(admin,password,store,repository,identity,includeExceptionReview);
    }
}
