using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5TransitionClosureAsync(
        NpgsqlConnection admin, string password)
    {
        var login = "eisc_r37_" + Guid.NewGuid().ToString("N")[..12];
        var secret = Guid.NewGuid().ToString("N");
        await Execute(admin, $"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE
                NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            """);
        try
        {
            var client = new IfspReviewClient(Connection(login, secret));
            const string actor = "OSC-001";
            const string transition = "R37-TRANSITION-1";
            const string calculation = "{\"childBirthDate\":\"2023-01-01\",\"ageThreeOn\":\"2026-01-01\",\"potentialPreschoolEligibility\":\"requires_human_review\",\"basis\":\"explicit_family_and_district_evidence\"}";

            Check(await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-ELIGIBILITY",transition,
                "eligibility_calculation","recorded",calculation,"R37-ELIGIBILITY-REQUEST") == "R37-ELIGIBILITY",
                "Age-three calculation receipt was not returned.");
            Check(await Scalar(admin,"SELECT count(*) FROM transition_closure_evidence WHERE id='R37-ELIGIBILITY'") is 1L,
                "Transition evidence was not persisted exactly once.");
            Check(await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-ELIGIBILITY",transition,
                "eligibility_calculation","recorded",calculation,"R37-ELIGIBILITY-REQUEST") == "R37-ELIGIBILITY",
                "Exact transition evidence replay changed identity.");
            await Reject<PostgresException>(() => client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-ELIGIBILITY",transition,
                "eligibility_calculation","recorded","{\"conflict\":true}","R37-ELIGIBILITY-REQUEST"));
            Console.WriteLine("M5_R37_CALCULATION_REPLAY_AND_HUMAN_REVIEW_HOLD_PASS");

            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-OBJECTION",transition,
                "written_objection","objected","{\"receivedOn\":\"2025-12-01\",\"blocks\":\"notification_only\",\"otherTransitionTasks\":\"not_blocked\"}","R37-OBJECTION-REQUEST");
            await Reject<PostgresException>(() => client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-AUTHORITY-BAD",transition,
                "packet_transfer_authority","recorded","{\"packetId\":\"P\"}","R37-AUTHORITY-BAD-REQUEST"));
            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-AUTHORITY",transition,
                "packet_transfer_authority","recorded","{\"authorizedBy\":\"OSC-001\",\"packetId\":\"P-R37\",\"packetVersion\":3,\"authorizedOn\":\"2026-12-18\"}","R37-AUTHORITY-REQUEST");
            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-RECEIPT",transition,
                "packet_transfer_receipt","unknown","{\"transferId\":\"T-R37\",\"packetId\":\"P-R37\",\"packetVersion\":3,\"receiptHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}","R37-RECEIPT-REQUEST");
            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-RECEIPT-RECONCILED",transition,
                "packet_transfer_receipt","reconciled","{\"transferId\":\"T-R37\",\"packetId\":\"P-R37\",\"packetVersion\":3,\"receiptHash\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}","R37-RECEIPT-RECONCILED-REQUEST");
            Console.WriteLine("M5_R37_OBJECTION_AND_TRANSFER_RECEIPT_BOUNDARY_PASS");

            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-CLOSURE",transition,
                "closure_readiness","completed","{\"clinicalResponsibility\":\"EI clinical follow-up remains with named human team\",\"financialResponsibility\":\"Open financial reconciliation remains before closure\"}","R37-CLOSURE-REQUEST");
            Check(await True(admin,"SELECT NOT has_table_privilege('eisc_packet_operator','transition_closure_evidence','INSERT') AND eisc_verify_audit_chain()"),
                "Transition table boundary or audit chain failed.");
            Console.WriteLine("M5_R37_TRANSITION_AND_CLOSURE_FOUNDATION_PASS");

            // The third-birthday limit alone is two months late for this child.
            await client.RecordTransitionEvidenceAsync(actor,"DEMO-001","R37-LATE-WINDOW","R37-TRANSITION-LATE",
                "notification_window","recorded","{\"windowStart\":\"2026-06-04\",\"windowEnd\":\"2026-12-04\"}","R37-LATE-WINDOW-REQUEST");
            Check((await client.ReadTransitionReadinessAsync(actor,"DEMO-001","R37-TRANSITION-LATE"))
                .Contains("notification_window_hold",StringComparison.Ordinal),"Birthday-only deadline was accepted.");

            const string readyTransition = "R37-TRANSITION-READY";
            async Task Evidence(string id, string kind, string status, string json) =>
                await client.RecordTransitionEvidenceAsync(actor,"DEMO-001",id,
                    readyTransition,kind,status,json,id+"-REQUEST");

            await Evidence("R37-READY-ELIGIBILITY","eligibility_calculation","recorded",
                "{\"ageThreeOn\":\"2027-03-04\",\"potentialPreschoolEligibility\":\"reviewed\",\"continuationRequired\":false}");
            await Evidence("R37-READY-NOTIFICATION","notification_window","recorded",
                "{\"windowStart\":\"2026-06-04\",\"windowEnd\":\"2026-10-04\"}");
            await Evidence("R37-READY-CONFERENCE","conference_window","recorded",
                "{\"windowStart\":\"2026-06-04\",\"windowEnd\":\"2026-10-04\"}");
            await Evidence("R37-READY-AUTHORITY","packet_transfer_authority","recorded",
                "{\"authorizedBy\":\"OSC-001\",\"packetId\":\"P-READY\",\"packetVersion\":4}");
            await Evidence("R37-READY-RECEIPT","packet_transfer_receipt","reconciled",
                "{\"transferId\":\"T-READY\",\"packetId\":\"P-READY\",\"packetVersion\":4,\"receiptHash\":\"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\"}");
            await Evidence("R37-READY-RESPONSE","district_response","recorded","{\"responded\":true}");
            await Evidence("R37-READY-ELIGIBLE","district_eligibility","recorded","{\"eligible\":true}");
            await Evidence("R37-READY-ELECTION","district_election","recorded","{\"elected\":true}");
            await Evidence("R37-READY-PLACEMENT","district_placement","recorded","{\"placement\":\"PRESCHOOL-1\"}");
            await Evidence("R37-READY-START","preschool_start","recorded","{\"startedOn\":\"2026-09-01\"}");
            await Evidence("R37-READY-EXIT","ei_exit","completed","{\"official\":true}");
            await Evidence("R37-READY-RESPONSIBILITY","responsibility","completed",
                "{\"clinicalResponsibility\":\"EI clinical follow-up remains with named human team\",\"financialResponsibility\":\"No unresolved financial work\",\"financialOpen\":false}");
            var readiness = await client.ReadTransitionReadinessAsync(actor,"DEMO-001",readyTransition);
            Check(readiness.Contains("\"ready\": true",StringComparison.Ordinal),
                "Complete R3.7 transition evidence did not become ready.");
            Check(readiness.Contains("\"noAutomaticEffect\": true",StringComparison.Ordinal),
                "Readiness projection did not preserve the no-automatic-effect boundary.");
            Console.WriteLine("M5_R37_TRANSITION_READINESS_AND_CLOSURE_GUARDS_PASS");

            await Execute(admin,"""
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                SELECT 'AGY-A','R37-CHILD-'||n,'child',true,'Synthetic transition child '||n,birth,'TEST',clock_timestamp()
                FROM (VALUES (44,'2023-09-20'::date),(45,'2023-09-20'),(89,'2023-09-20'),(90,'2023-09-20'),
                    (400,'2024-01-01'),(401,'2024-06-30'),(402,'2024-07-01')) v(n,birth);
                INSERT INTO "case"(agency_id,id,child_id,referral_date,status,created_by,created_at)
                SELECT 'AGY-A','R37-CASE-'||n,'R37-CHILD-'||n,(p.birth_date+interval '3 years')::date-n,'open','TEST',clock_timestamp()
                FROM (VALUES (44),(45),(89),(90),(400),(401),(402)) v(n)
                JOIN person p ON p.agency_id='AGY-A' AND p.id='R37-CHILD-'||n;
                """);
            async Task<System.Text.Json.JsonElement> Route(string caseId,string? transitionId=null) =>
                System.Text.Json.JsonDocument.Parse(await client.ReadTransitionReadinessAsync(actor,caseId,transitionId ?? "")).RootElement;
            foreach (var (n,lateReferral,lateEligibility) in new[] {
                (44,true,false),(45,false,true),(89,false,true),(90,false,false) })
            {
                var route=await Route("R37-CASE-"+n);
                Check(route.GetProperty("lateReferral").GetBoolean()==lateReferral &&
                    route.GetProperty("lateEligibility").GetBoolean()==lateEligibility,$"Wrong late pathway at {n} days.");
            }
            foreach (var (n,due) in new[] { (400,"2026-10-03"),(401,"2026-10-04"),(402,"2027-04-02") })
                Check((await Route("R37-CASE-"+n)).GetProperty("notificationDeadline").GetString()==due,
                    $"Wrong notification deadline for case {n}.");
            async Task<string> Holds(int n,string evidence)
            {
                await client.RecordTransitionEvidenceAsync(actor,"R37-CASE-"+n,"R37-PATH-"+n,"R37-T-"+n,
                    "eligibility_calculation","recorded",evidence,"R37-PATH-REQUEST-"+n);
                return (await Route("R37-CASE-"+n,"R37-T-"+n)).GetProperty("holds").GetRawText();
            }
            Check((await Holds(44,"{}")).Contains("late_referral_pathway_review",StringComparison.Ordinal) &&
                (await Holds(45,"{}")).Contains("late_eligibility_pathway_hold",StringComparison.Ordinal) &&
                !(await Holds(89,"{\"lateEligibilityPathway\":\"Reviewed by transition lead\"}")).Contains("late_eligibility",StringComparison.Ordinal) &&
                (await Holds(90,"{\"eligibilityDeterminedOn\":\"2026-07-20\"}")).Contains("late_eligibility_pathway_hold",StringComparison.Ordinal) &&
                !(await Holds(400,"{\"eligibilityDeterminedOn\":\"not-a-date\"}")).Contains("late_",StringComparison.Ordinal),
                "Late referral and late eligibility were not separated.");
            Console.WriteLine("M5_R37_EARLIER_DEADLINE_AND_LATE_PATHWAYS_PASS");
            Console.WriteLine("M5_R37_TRANSITION_AND_CLOSURE_PASS");
        }
        finally
        {
            await Execute(admin,$"DROP ROLE IF EXISTS {login};");
        }
    }
}
