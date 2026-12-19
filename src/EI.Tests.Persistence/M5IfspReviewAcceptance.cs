using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5IfspReviewsAsync(
        NpgsqlConnection admin, string password)
    {
        const string actor = "OSC-001";
        var login = "eisc_r36_" + Guid.NewGuid().ToString("N")[..12];
        var secret = Guid.NewGuid().ToString("N");
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE
                NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            """);
        try
        {
            await using var currentPlanCommand = new NpgsqlCommand("""
                SELECT id, version
                FROM plan
                WHERE case_id='DEMO-001'
                ORDER BY version DESC
                LIMIT 1
                """, admin);
            await using var currentPlanReader =
                await currentPlanCommand.ExecuteReaderAsync();
            Check(await currentPlanReader.ReadAsync(),
                "Current IFSP plan prerequisite was not established.");
            var currentPlanId = currentPlanReader.GetString(0);
            var currentPlanVersion = currentPlanReader.GetInt32(1);
            await currentPlanReader.DisposeAsync();

            var client = new IfspReviewClient(Connection(login,secret));
            var amendmentId = "R36-AMEND-1";
            var amendment = await client.RecordAmendmentAsync(
                actor,"DEMO-001",amendmentId,currentPlanId,currentPlanVersion,
                "parent_request","pending","Parent requested frequency review",
                "Provide written rights notice and return conference option",
                null,null,null,null,"R36-AMEND-REQUEST-1");
            Check(amendment==amendmentId,"Amendment receipt was not returned.");
            Check(await Scalar(admin,"SELECT count(*) FROM ifsp_amendment WHERE id='R36-AMEND-1'") is 1L,
                "Amendment was not persisted exactly once.");

            var replay = await client.RecordAmendmentAsync(
                actor,"DEMO-001",amendmentId,currentPlanId,currentPlanVersion,
                "parent_request","pending","Parent requested frequency review",
                "Provide written rights notice and return conference option",
                null,null,null,null,"R36-AMEND-REQUEST-1");
            Check(replay==amendmentId,"Exact amendment replay changed identity.");
            await Reject<PostgresException>(() => client.RecordAmendmentAsync(
                actor,"DEMO-001",amendmentId,currentPlanId,currentPlanVersion,
                "parent_request","denied","Conflicting replay",
                "Rights follow-up remains required",null,null,null,null,
                "R36-AMEND-REQUEST-1"));
            Console.WriteLine("M5_R36_AMENDMENT_REPLAY_AND_CONFLICT_PASS");

            var held = await client.RecordReviewAsync(
                actor,"DEMO-001","R36-REVIEW-1",currentPlanId,currentPlanVersion,
                "six_month",new DateOnly(2026,10,1),"held",
                "Required evidence is incomplete",null,null,null,
                "R36-REVIEW-REQUEST-1");
            Check(held=="R36-REVIEW-1","Held review receipt was not returned.");
            var completed = await client.RecordReviewAsync(
                actor,"DEMO-001","R36-REVIEW-2",currentPlanId,currentPlanVersion,
                "six_month",new DateOnly(2026,10,1),"completed",null,
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                actor,DateTimeOffset.UtcNow,"R36-REVIEW-REQUEST-2");
            Check(completed=="R36-REVIEW-2","Completion receipt was not returned.");
            Check(await Scalar(admin,"SELECT count(*) FROM recurring_review WHERE case_id='DEMO-001'") is 2L,
                "Review history was rewritten instead of appended.");
            await Reject<PostgresException>(() => client.RecordReviewAsync(
                actor,"DEMO-001","R36-REVIEW-3",currentPlanId,currentPlanVersion,
                "six_month",new DateOnly(2026,10,1),"completed",null,
                null,actor,DateTimeOffset.UtcNow,"R36-REVIEW-REQUEST-2"));
            Console.WriteLine("M5_R36_RECURRING_REVIEW_HOLD_COMPLETION_PASS");

            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_packet_operator','ifsp_amendment','INSERT')
                   AND NOT has_table_privilege('eisc_packet_operator','recurring_review','INSERT')
                   AND eisc_verify_audit_chain()
                """),"R3.6 operator table boundary or audit chain failed.");
            Console.WriteLine("M5_R36_IFSP_AMENDMENTS_AND_RECURRING_REVIEWS_PASS");
        }
        finally
        {
            await Execute(admin,$"DROP ROLE IF EXISTS {login};");
        }
    }
}
