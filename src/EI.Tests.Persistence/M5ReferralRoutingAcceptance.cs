using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5ReferralRoutingAsync(NpgsqlConnection admin,string password)
    {
        // Distinct synthetic cases, not an approved production transition rule.
        await Execute(admin,"""
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,
                effective_from,effective_to,rule_json,version,created_by,created_at)
            VALUES('AGY-A','R34-ROUTE-POLICY','SYNTHETIC','transition','SYNTHETIC-NOT-AUTHORITATIVE','routing fixture',
                '2026-08-01','2026-08-31',
                '{"late_referral_days_before_birthday":90,"cpse_eligibility_bands":[{"birth_start":"2023-08-01","birth_end":"2023-11-30","eligibility_start":"2026-09-01","eligibility_end":"2027-08-31"}]}',
                1,'TEST',clock_timestamp());
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
            SELECT 'AGY-A',id||'-CHILD','child',true,'Synthetic routing '||id,birth,'TEST',clock_timestamp()
            FROM (VALUES ('R34-LATE','2023-11-17'::date),('R34-CUTOFF','2023-11-18'::date),
                ('R34-AGE','2023-08-20'::date),('R34-NOPOLICY','2023-11-17'::date)) AS p(id,birth);
            INSERT INTO "case"(agency_id,id,child_id,referral_date,assigned_coordinator_id,status,created_by,created_at)
            SELECT 'AGY-A',id,id||'-CHILD',referral,'OSC-001','open','TEST',clock_timestamp()
            FROM (VALUES ('R34-LATE','2026-08-20'::date),('R34-CUTOFF','2026-08-20'::date),
                ('R34-AGE','2026-08-20'::date),('R34-NOPOLICY','2026-07-20'::date)) AS c(id,referral);
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            SELECT 'AGY-A',id||'-'||scope,id,'OSC-001','coordinator',scope,
                clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp()
            FROM (VALUES ('R34-LATE'),('R34-CUTOFF'),('R34-AGE'),('R34-NOPOLICY')) AS c(id)
            CROSS JOIN (VALUES ('events'),('intake')) AS s(scope);
            INSERT INTO task(agency_id,id,case_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
            VALUES('AGY-A','R34-LATE-CONTACT','R34-LATE','initial_contact','OSC-001',
                '2026-08-21T20:00:00Z','Synthetic original deadline','open','TEST',clock_timestamp());
            """);
        var repo=new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
        var primary=new RepositoryIdentity(Agency,"OSC-001","coordination");
        async Task<ReferralRoutingProjection?> Read(string caseId)=>
            (await repo.ReadCoordinatorCaseAsync(primary,caseId)).ReferralRouting;
        var late=await Read("R34-LATE");
        var cutoff=await Read("R34-CUTOFF");
        Check(late is {Status:"late_referral_review_required",PolicyVersion:1} &&
            late.LateReferralCutoff==new DateOnly(2026,8,19) &&
            late.OriginalReferralDate==new DateOnly(2026,8,20) &&
            cutoff is {Status:"ordinary_referral"} && cutoff.LateReferralCutoff==new DateOnly(2026,8,20) &&
            (await Read("R34-AGE"))?.Status=="age_boundary_review_required" &&
            (await Read("R34-NOPOLICY"))?.Status=="policy_review_required",
            "Incorrect policy-backed original referral route.");
        Console.WriteLine("M5_R34D5_ORIGINAL_POLICY_AND_CUTOFF_PASS");

        const string snapshot="""
            SELECT jsonb_build_object(
                'cases',(SELECT jsonb_agg(to_jsonb(c) ORDER BY id) FROM "case" c WHERE id IN('R34-LATE','R34-CUTOFF','R34-AGE','R34-NOPOLICY')),
                'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM task t WHERE case_id='R34-LATE'),
                'events',(SELECT count(*) FROM event WHERE case_id='R34-LATE'),
                'revenue',(SELECT count(*) FROM revenue_line))::text
            """;
        var before=await Scalar(admin,snapshot);
        await Execute(admin,"""
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,
                rule_json,version,created_by,created_at)
            SELECT agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,
                jsonb_set(rule_json,'{late_referral_days_before_birthday}','60'),2,'TEST',clock_timestamp()
            FROM policy_rule WHERE id='R34-ROUTE-POLICY' AND version=1;
            """);
        Check(await Read("R34-LATE")==late,"Later policy silently reclassified original late referral.");
        await Execute(admin,"""
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,section,effective_from,effective_to,
                rule_json,version,created_by,created_at)
            SELECT agency_id,'R34-SPLIT-POLICY',jurisdiction,activity,source_doc_id,section,'2026-06-01','2026-06-30',
                rule_json||'{"late_referral_days_before_birthday":45,"late_eligibility_days_before_birthday":90}',1,'TEST',clock_timestamp()
            FROM policy_rule WHERE id='R34-ROUTE-POLICY' AND version=1;
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
            SELECT 'AGY-A','R34-SPLIT-CHILD-'||n,'child',true,'Synthetic split routing '||n,(date '2026-06-10'+n-interval '3 years')::date,'TEST',clock_timestamp()
            FROM (VALUES (60),(100)) v(n);
            INSERT INTO "case"(agency_id,id,child_id,referral_date,assigned_coordinator_id,status,created_by,created_at)
            SELECT 'AGY-A','R34-SPLIT-'||n,'R34-SPLIT-CHILD-'||n,'2026-06-10','OSC-001','open','TEST',clock_timestamp()
            FROM (VALUES (60),(100)) v(n);
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            SELECT 'AGY-A','R34-SPLIT-'||n||scope,'R34-SPLIT-'||n,'OSC-001','coordinator',scope,clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp()
            FROM (VALUES (60),(100)) v(n) CROSS JOIN (VALUES ('events'),('intake')) s(scope);
            """);
        Check((await Read("R34-SPLIT-60"))?.Status=="late_eligibility_review_required" &&
            (await Read("R34-SPLIT-100"))?.Status=="ordinary_referral","Late eligibility was not separated from late referral.");
        var queue=await repo.ReadWorkQueueAsync(primary);
        Check(queue.Attention.Single(a=>a.CaseId=="R34-LATE" && a.Kind=="late_referral_review_required")
            is {DueOn:null,Priority:"review",RecordedOwnerId:"OSC-001"} &&
            !queue.Attention.Any(a=>a.CaseId=="R34-CUTOFF") &&
            queue.Attention.Any(a=>a.CaseId=="R34-NOPOLICY" && a.Kind=="policy_review_required"),
            "Operational routing failed to distinguish review from an ordinary deadline.");
        await Reject<UnauthorizedAccessException>(()=>repo.ReadCoordinatorCaseAsync(
            new RepositoryIdentity(Agency,"R34-COVERAGE-TARGET","coordination"),"R34-LATE"));
        await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-LATE-intake'");
        try
        {
            Check(await Read("R34-LATE") is null &&
                !(await repo.ReadWorkQueueAsync(primary)).Attention.Any(a=>a.CaseId=="R34-LATE"),
                "Revoked intake scope disclosed routing.");
        }
        finally
        {
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-LATE-intake'");
        }
        Check(Equals(before,await Scalar(admin,snapshot)) &&
            await True(admin,"SELECT eisc_verify_audit_chain()"),
            "Routing altered original work or audit integrity.");
        Console.WriteLine("M5_R34D5_SCOPED_ATTENTION_AND_NO_CLOCK_MUTATION_PASS");
    }
}
