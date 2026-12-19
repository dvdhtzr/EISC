using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5SupervisionAsync(NpgsqlConnection admin,string password,string loginPassword,byte[] secret,
        string origin)
    {
        const string actor="R34-REVIEWER";
        await Execute(admin,"""
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES('AGY-A','R34-ATTENTION-AMBIG','R34-AMBIG','R34-REVIEWER','supervisor','coordination_assignment',
                clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp()),
              ('AGY-A','R34-ATTENTION-OTHER','DEMO-001','R34-REVIEWER','supervisor','documents_review',
                clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
            """);
        var repo=new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
        var identity=new RepositoryIdentity(Agency,actor,"audit");
        var original=await Scalar(admin,"SELECT assigned_coordinator_id FROM \"case\" WHERE id='R34-AMBIG'");
        Check(Equals(original,"OSC-001"),"Synthetic case primary missing.");
        var before=await Scalar(admin,"""
            SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE t.case_id IN('R34-GOOD','R34-AMBIG')
            """);
        try
        {
            await Execute(admin,"UPDATE \"case\" SET assigned_coordinator_id=NULL WHERE id='R34-AMBIG'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadSupervisionQueueAsync(
                new RepositoryIdentity(Agency,"OSC-001","audit")));
            var read=await repo.ReadSupervisionQueueAsync(identity);
            Check(read.Cases.Select(c=>c.CaseId).SequenceEqual(new[]{"R34-AMBIG","R34-GOOD"}) &&
                read.Cases.Single(c=>c.CaseId=="R34-AMBIG").AssignmentStatus=="unassigned" &&
                read.Cases.Single(c=>c.CaseId=="R34-GOOD").Tasks.Any(t=>t.Overdue) &&
                read.Cases.SelectMany(c=>c.Tasks).All(t=>t.Kind is "initial_contact" or
                    "initial_appointment" or "referral_day_45" or "coordinator_followup"),
                "Supervision queue leaked or omitted the scoped coordination work.");
            await Execute(admin,"UPDATE \"case\" SET assigned_coordinator_id='R34-REVIEWER' WHERE id='R34-AMBIG'");
            try
            {
                var stalled=await repo.ReadSupervisionQueueAsync(identity);
                var c=stalled.Cases.Single(x=>x.CaseId=="R34-AMBIG");
                Check(c.AssignmentStatus=="blocked" && c.Tasks.All(t=>t.Blocked),
                    "Unavailable primary authority did not surface blocked work.");
            }
            finally
            {
                await Execute(admin,"UPDATE \"case\" SET assigned_coordinator_id=NULL WHERE id='R34-AMBIG'");
            }
            Console.WriteLine("M5_R34D3_SUPERVISION_SCOPED_ATTENTION_PASS");
            var revoked=false;
            if(Environment.GetEnvironmentVariable("EISC_M5_BROWSER_EXCHANGE") is not null)
            {
                await VerifyM5BrowserJourneyAsync("supervision",origin,"r34-reviewer",
                    loginPassword,secret,async action=>{
                        Check(action=="revoke-supervision-scope" && !revoked,"Unexpected supervision checkpoint.");
                        await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-ATTENTION-AMBIG'");
                        revoked=true;
                    });
                Check(revoked,"Supervision browser did not exercise revocation.");
            }
            else
                await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-ATTENTION-AMBIG'");
            var after=await repo.ReadSupervisionQueueAsync(identity);
            Check(after.Cases.Select(c=>c.CaseId).SequenceEqual(new[]{"R34-GOOD"}) &&
                Equals(before,await Scalar(admin,"""
                    SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE t.case_id IN('R34-GOOD','R34-AMBIG')
                    """)) && await True(admin,"SELECT eisc_verify_audit_chain()"),
                "Revoked supervision scope leaked or read changed work.");
            Console.WriteLine("M5_R34D3_SUPERVISION_REVOCATION_AND_NO_MUTATION_PASS");
        }
        finally
        {
            await Execute(admin,"UPDATE \"case\" SET assigned_coordinator_id='OSC-001' WHERE id='R34-AMBIG'");
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id IN('R34-ATTENTION-AMBIG','R34-ATTENTION-OTHER') AND \"end\" IS NULL");
        }
    }
}
