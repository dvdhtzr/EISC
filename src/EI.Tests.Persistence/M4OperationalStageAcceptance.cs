using System.Net;
using System.Text.Json;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task<JsonElement>
        ReadOperationalDecisionAsync(
            HttpClient client,
            string stage)
    {
        using var response = await client.GetAsync(
            "/cases/DEMO-001/workflow/" + stage);

        var body = await response.Content.ReadAsStringAsync();

        Check(
            response.StatusCode == HttpStatusCode.OK,
            $"{stage}: HTTP {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        Check(
            document.RootElement
                .GetProperty("stage").GetString() == stage,
            "Stage response identity mismatch.");

        return document.RootElement
            .GetProperty("decision")
            .Clone();
    }

    private static async Task VerifyOperationalStagesAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        var stages = new[]
        {
            "intake",
            "evaluation",
            "staffing",
            "transition"
        };

        foreach (var stage in stages)
        {
            using var noScope = await coordinator.GetAsync(
                "/cases/DEMO-001/workflow/" + stage);

            Check(
                noScope.StatusCode == HttpStatusCode.Forbidden,
                "Event/document scope granted stage access.");
        }

        // Explicit fictional coordinator assignments and
        // synthetic policies are qualification inputs only.
        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            SELECT
                'AGY-A',
                'M4-STAGE-' || scope,
                'DEMO-001','OSC-001',
                'coordinator',scope,
                clock_timestamp(),'M3-REVIEWER',
                'TEST',clock_timestamp()
            FROM unnest(ARRAY[
                'intake','evaluation',
                'staffing','transition'
            ]) AS scopes(scope);

            INSERT INTO policy_rule (
                agency_id,id,jurisdiction,activity,
                source_doc_id,section,effective_from,
                rule_json,version,created_by,created_at)
            SELECT
                'AGY-A',
                'M4-SYNTHETIC-' || activity,
                'SYNTHETIC',activity,
                'SYNTHETIC-NOT-AUTHORITATIVE',
                'M4 acceptance',
                '2026-01-01'::date,
                jsonb_build_object(
                    'calendar_days',days,
                    'anchor_is_day_one',true),
                1,'TEST',clock_timestamp()
            FROM (
                VALUES
                    ('initial_contact',2),
                    ('initial_appointment',7),
                    ('mde_packet',30)
            ) AS terms(activity,days);

            INSERT INTO policy_rule (
                agency_id,id,jurisdiction,activity,
                source_doc_id,section,effective_from,
                rule_json,version,created_by,created_at)
            VALUES (
                'AGY-A',
                'M4-SYNTHETIC-TRANSITION',
                'SYNTHETIC','transition',
                'SYNTHETIC-NOT-AUTHORITATIVE',
                'M4 acceptance',
                '2026-01-01',
                '{
                    "late_referral_days_before_birthday":90,
                    "cpse_eligibility_bands":[{
                        "birth_start":"2024-01-01",
                        "birth_end":"2024-06-30",
                        "eligibility_start":"2027-01-01",
                        "eligibility_end":"2027-08-31"
                    }]
                }'::jsonb,
                1,'TEST',clock_timestamp());

            INSERT INTO task (
                agency_id,id,case_id,kind,owner_id,
                due_at,deadline_basis,status,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-CPSE-NOTIFICATION',
                'DEMO-001','cpse_notification',
                'OSC-001','2026-12-04T21:00:00Z',
                'synthetic_transition','open',
                'TEST',clock_timestamp()),
            (
                'AGY-A','M4-FAMILY-PLANNING',
                'DEMO-001','transition_family_planning',
                'OSC-001','2026-12-04T21:00:00Z',
                'synthetic_transition','open',
                'TEST',clock_timestamp());
            """);

        foreach (var stage in stages)
        {
            using var noCert = await anonymous.GetAsync(
                "/cases/DEMO-001/workflow/" + stage);

            using var wrongRole = await biller.GetAsync(
                "/cases/DEMO-001/workflow/" + stage);

            using var wrongCase = await coordinator.GetAsync(
                "/cases/M3-CASE/workflow/" + stage);

            Check(
                noCert.StatusCode ==
                    HttpStatusCode.Unauthorized &&
                wrongRole.StatusCode ==
                    HttpStatusCode.Forbidden &&
                wrongCase.StatusCode ==
                    HttpStatusCode.Forbidden,
                $"{stage}: unauthorized stage access.");
        }

        var taskBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(t) ORDER BY t.id
            )::text FROM task t
            """);

        var serviceBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text FROM service s
            """);

        var financialBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(r) ORDER BY r.line_id,r.revision
            )::text FROM revenue_revision r
            """);

        var auditBefore = await Count(admin, """
            SELECT count(*) FROM audit_event
            WHERE action = 'evaluate_operational_stage'
            """);

        var intake = await ReadOperationalDecisionAsync(
            coordinator, "intake");

        Check(
            intake.GetProperty("referralDate").GetString() ==
                "2026-09-01" &&
            intake.GetProperty("day45").GetString() ==
                "2026-10-15",
            "T01 referral clock changed.");

        var deadlines = intake.GetProperty("deadlines")
            .EnumerateArray()
            .ToDictionary(
                d => d.GetProperty("activity").GetString()!,
                d => d.GetProperty("due").GetString());

        Check(
            deadlines["initial_contact"] == "2026-09-02" &&
            deadlines["initial_appointment"] == "2026-09-07" &&
            deadlines["mde_packet"] == "2026-09-30",
            "Referral policy deadlines incorrect.");

        Console.WriteLine("M4_T01_MAF_HTTP_PASS");

        var evaluation = await ReadOperationalDecisionAsync(
            coordinator, "evaluation");

        Check(
            evaluation.GetProperty("blocked").GetBoolean() &&
            evaluation.GetProperty("reason").GetString() ==
                "missing_signed_health_evidence" &&
            evaluation.GetProperty("followupOwnerId")
                .GetString() == "OSC-001",
            "T03 missing signed health evidence not blocked.");

        var staffing = await ReadOperationalDecisionAsync(
            coordinator, "staffing");

        var services = staffing.GetProperty("services")
            .EnumerateArray()
            .ToDictionary(
                s => s.GetProperty("serviceId").GetString()!);

        var speech = services["SVC-SPCH-001"];
        var instruction = services["SVC-SI-001"];

        Check(
            !speech.GetProperty("firstVisitConfirmed")
                .GetBoolean() &&
            speech.GetProperty("needsFirstVisitReview")
                .GetBoolean() &&
            speech.GetProperty("tasks")
                .EnumerateArray()
                .Any(t =>
                    t.GetProperty("id").GetString() ==
                        "TASK-SPCH-FIRST" &&
                    t.GetProperty("status").GetString() ==
                        "open") &&
            instruction.GetProperty("firstVisitConfirmed")
                .GetBoolean(),
            "T02 service-specific first-visit invariant failed.");

        Console.WriteLine("M4_T02_MAF_HTTP_PASS");

        var transition = await ReadOperationalDecisionAsync(
            coordinator, "transition");

        var schedule = transition.GetProperty("schedule");

        Check(
            schedule.GetProperty("federalWindow")
                .GetProperty("start").GetString() ==
                    "2026-06-04" &&
            schedule.GetProperty("federalWindow")
                .GetProperty("end").GetString() ==
                    "2026-12-04" &&
            schedule.GetProperty("newYorkGuidanceDate")
                .GetString() == "2026-11-04",
            "Transition calendar windows incorrect.");

        var notification =
            transition.GetProperty("notification");

        Check(
            !notification.GetProperty("notificationAllowed")
                .GetBoolean() &&
            notification.GetProperty("reason").GetString() ==
                "opt_out_evidence_pending",
            "Unverified opt-out did not safely block notification.");

        // Positive evidence controls are separately registered
        // by the disposable privileged qualification fixture.
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin,
            store,
            "M4-SIGNED-HEALTH-BLOB",
            new
            {
                synthetic = true,
                caseId = CaseId,
                documentType = "fictional_signed_health_evidence"
            });

        await Execute(admin, """
            INSERT INTO case_stage_evidence (
                agency_id,id,case_id,kind,blob_id,
                event_id,reviewer_id,created_by,created_at)
            VALUES (
                'AGY-A','M4-HEALTH-VERIFIED',
                'DEMO-001','signed_health_evidence',
                'M4-SIGNED-HEALTH-BLOB',
                NULL,'M3-REVIEWER','M3-REVIEWER',
                clock_timestamp()),
            (
                'AGY-A','M4-OPTOUT-VERIFIED',
                'DEMO-001','written_opt_out',
                'BLOB-OPTOUT',
                'CPSE-OPTOUT',
                'M3-REVIEWER','M3-REVIEWER',
                clock_timestamp());
            """);

        var verifiedEvaluation =
            await ReadOperationalDecisionAsync(
                coordinator, "evaluation");

        Check(
            !verifiedEvaluation.GetProperty("blocked")
                .GetBoolean(),
            "Registered signed health evidence not recognized.");

        Console.WriteLine("M4_T03_MAF_HTTP_PASS");

        var verifiedTransition =
            await ReadOperationalDecisionAsync(
                coordinator, "transition");

        var verifiedDecision =
            verifiedTransition.GetProperty("notification");

        Check(
            !verifiedDecision
                .GetProperty("notificationAllowed")
                .GetBoolean() &&
            verifiedDecision.GetProperty("reason").GetString() ==
                "written_opt_out" &&
            verifiedDecision.GetProperty("blockedWork")
                .EnumerateArray()
                .Any(t =>
                    t.GetProperty("id").GetString() ==
                        "M4-CPSE-NOTIFICATION") &&
            verifiedDecision.GetProperty("continuingWork")
                .EnumerateArray()
                .Any(t =>
                    t.GetProperty("id").GetString() ==
                        "M4-FAMILY-PLANNING"),
            "T07 opt-out or continuing-work invariant failed.");

        Console.WriteLine("M4_T07_MAF_HTTP_PASS");

        Check(
            Equals(taskBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(t) ORDER BY t.id
                )::text FROM task t
                """)) &&
            Equals(serviceBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text FROM service s
                """)) &&
            Equals(financialBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(r)
                    ORDER BY r.line_id,r.revision
                )::text FROM revenue_revision r
                """)),
            "Read-only decision workflow altered business state.");

        Check(
            await Count(admin, """
                SELECT count(*) FROM audit_event
                WHERE action = 'evaluate_operational_stage'
                """) == auditBefore + 6,
            "Operational stage audit count incorrect.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'case_stage_evidence','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe',
                    'case_stage_evidence','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe',
                    'case_stage_evidence','DELETE')
            """),
            "Runtime can fabricate operational evidence.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Operational stage workflow damaged audit chain.");

        Console.WriteLine(
            "M4_OPERATIONAL_STAGE_ISOLATION_PASS");

        await VerifySpecializedTasksAsync(
            admin, coordinator, biller, anonymous);
    }
}