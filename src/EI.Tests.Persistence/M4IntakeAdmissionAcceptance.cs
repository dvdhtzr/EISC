using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyIntakeAdmissionAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin, store, "M4-REFERRAL-ADMISSION-BLOB",
            new
            {
                synthetic = true,
                caseId = "M4-ADMITTED-CASE",
                childId = "M4-ADMITTED-CHILD",
                coordinator = "OSC-001",
                referralDate = "2026-09-05"
            });

        // Privileged fictional referral registration.
        // The case and assignments are NOT pre-created.
        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,birth_date,created_by,created_at)
            VALUES (
                'AGY-A','M4-ADMITTED-CHILD','child',true,
                'Synthetic Admitted Child','2024-05-15',
                'TEST',clock_timestamp());

            INSERT INTO referral_admission_evidence (
                agency_id,id,case_id,child_id,
                coordinator_id,reviewer_id,referral_date,
                blob_id,created_by,created_at)
            VALUES (
                'AGY-A','M4-APPROVED-REFERRAL',
                'M4-ADMITTED-CASE','M4-ADMITTED-CHILD',
                'OSC-001','M3-REVIEWER','2026-09-05',
                'M4-REFERRAL-ADMISSION-BLOB',
                'M3-REVIEWER',clock_timestamp());
            INSERT INTO referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                decision,reviewed_name,reviewed_birth_date,ei_number,finding)
            VALUES ('AGY-A','M4-APPROVED-REFERRAL',1,'M3-REVIEWER','M4-REFERRAL-ADMISSION-BLOB',
                'verified','Synthetic Admitted Child','2024-05-15','SYNTHETIC-M4-001','Synthetic verified identity');
            """);

        var before = await Count(
            admin, "SELECT count(*) FROM \"case\"");

        var assignmentsBefore = await Count(
            admin, "SELECT count(*) FROM assignment");

        var paymentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        const string path = "/cases/referrals";
        const string key = "M4-REFERRAL-ADMISSION";

        var body = new ReferralAdmissionBody(
            "M4-APPROVED-REFERRAL");

        var probes = new[]
        {
            (
                Result: await ApiPostAsync(
                    anonymous, path, body, key, "0"),
                Expected: 401
            ),
            (
                Result: await ApiPostAsync(
                    biller, path, body, key, "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, null, "0"),
                Expected: 400
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, null),
                Expected: 428
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, "1"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path,
                    new ReferralAdmissionBody(
                        "M4-UNVERIFIED-REFERRAL"),
                    key, "0"),
                Expected: 403
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"Intake expected {probe.Expected}; " +
                $"received {(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(
            await Count(admin,
                "SELECT count(*) FROM \"case\"") == before &&
            await Count(admin,
                "SELECT count(*) FROM assignment")
                == assignmentsBefore &&
            await Count(admin,
                "SELECT count(*) FROM referral_admission_receipt")
                == 0,
            "Rejected referral created business state.");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => ApiPostAsync(
                    coordinator, path, body, key, "0")));

        Check(
            responses.All(r => r.Status == HttpStatusCode.OK),
            "Referral admission failed: " +
            string.Join(
                " | ",
                responses.Select(r =>
                    $"{(int)r.Status}:{r.Body}")));

        Check(
            responses.Select(r => r.Body)
                .Distinct(StringComparer.Ordinal)
                .Count() == 1,
            "Referral admission replay changed response.");

        using var result = JsonDocument.Parse(
            responses[0].Body);

        Check(
            result.RootElement.GetProperty("caseId")
                .GetString() == "M4-ADMITTED-CASE" &&
            result.RootElement.GetProperty("coordinatorId")
                .GetString() == "OSC-001" &&
            result.RootElement.GetProperty("referralDate")
                .GetString() == "2026-09-05",
            "Admitted referral identity mismatch.");

        var duplicate = await ApiPostAsync(
            coordinator, path, body,
            key + "-OTHER", "0");

        Check(
            duplicate.Status == HttpStatusCode.Conflict,
            "Different key admitted the referral again.");

        Check(
            await Count(admin,
                "SELECT count(*) FROM \"case\"") == before + 1 &&
            await Count(admin,
                "SELECT count(*) FROM assignment")
                == assignmentsBefore + 3 &&
            await Count(admin,
                "SELECT count(*) FROM referral_admission_receipt")
                == 1,
            "Referral admission duplicated case or assignments.");

        Check(await True(admin, """
            SELECT array_agg(scope ORDER BY scope) =
                ARRAY['evaluation','events','intake']
            FROM assignment
            WHERE case_id = 'M4-ADMITTED-CASE'
              AND agency_user_id = 'OSC-001'
              AND approver_id = 'M3-REVIEWER'
            """),
            "Initial assignment scopes incorrect.");

        using var noStaffing = await coordinator.GetAsync(
            "/cases/M4-ADMITTED-CASE/workflow/staffing");

        Check(
            noStaffing.StatusCode == HttpStatusCode.Forbidden,
            "Initial intake granted staffing authorization.");

        Check(await True(admin, """
            SELECT count(*)=4 FROM task t JOIN "case" c
              ON c.agency_id=t.agency_id AND c.id=t.case_id
            WHERE c.id='M4-ADMITTED-CASE' AND t.created_at=c.created_at
              AND t.status='open' AND t.owner_id='OSC-001'
            """), "Referral clock was not committed atomically with admission.");

        var schedule = await ApiPostAsync(
            coordinator,
            "/cases/M4-ADMITTED-CASE/workflow/intake/tasks",
            new { },
            "M4-ADMITTED-REFERRAL-CLOCK",
            "0");

        Check(
            schedule.Status == HttpStatusCode.OK,
            "Newly admitted case cannot start referral clock: " +
            schedule.Body);

        using var clock = JsonDocument.Parse(schedule.Body);

        Check(
            clock.RootElement.GetProperty("tasks")
                .GetArrayLength() == 4 &&
            clock.RootElement.GetProperty("tasks")
                .EnumerateArray()
                .Single(t =>
                    t.GetProperty("kind").GetString() ==
                        "referral_day_45")
                .GetProperty("dueLocalDate").GetString() ==
                    "2026-10-19",
            "Admitted referral clock incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 4
            FROM task
            WHERE case_id = 'M4-ADMITTED-CASE'
              AND owner_id = 'OSC-001'
              AND status = 'open'
            """),
            "Admitted referral tasks were not persisted.");

        var replay = await ApiPostAsync(
            coordinator, path, body, key, "0");

        Check(
            replay.Status == HttpStatusCode.OK &&
            replay.Body == responses[0].Body,
            "Referral receipt changed after scheduling.");

        // Verify the runtime cannot fabricate referral
        // evidence or bypass the database admission guard.
        await using var runtime = new NpgsqlConnection(
            Connection(
                "eisc_m2_probe",
                RequiredEnvironment("EISC_M2_DB_PASSWORD")));

        await runtime.OpenAsync();

        await Execute(runtime, """
            SELECT set_config('eisc.agency_id','AGY-A',false)
            """);

        try
        {
            await Execute(runtime, """
                INSERT INTO "case" (
                    agency_id,id,child_id,referral_date,
                    assigned_coordinator_id,status,
                    created_by,created_at)
                VALUES (
                    'AGY-A','M4-UNAPPROVED-CASE',
                    'M4-ADMITTED-CHILD','2026-09-06',
                    'OSC-001','open',
                    'OSC-001',clock_timestamp())
                """);

            throw new InvalidOperationException(
                "Database admitted an unapproved case.");
        }
        catch (PostgresException ex)
            when (ex.SqlState == "23514")
        {
            // Required independent database rejection.
        }

        try
        {
            await Execute(runtime, """
                INSERT INTO assignment (
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,
                    created_by,created_at)
                VALUES (
                    'AGY-A','M4-UNAPPROVED-ASSIGNMENT',
                    'M4-ADMITTED-CASE','OSC-001',
                    'coordinator','plans',
                    clock_timestamp(),'M3-REVIEWER',
                    'OSC-001',clock_timestamp())
                """);

            throw new InvalidOperationException(
                "Database granted an unauthorized assignment.");
        }
        catch (PostgresException ex)
            when (ex.SqlState == "23514")
        {
            // Required independent database rejection.
        }

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'referral_admission_evidence','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','case','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','assignment','UPDATE')
            """),
            "Runtime has excessive admission privileges.");

        Check(
            Equals(paymentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)),
            "Intake modified financial history.");

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM audit_event
            WHERE action = 'admit_verified_referral'
            """),
            "Referral admission duplicated audit effects.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Intake admission damaged the audit chain.");

        Console.WriteLine(
            "M4_REFERRAL_ADMISSION_PASS");

        Console.WriteLine(
            "M4_INITIAL_ASSIGNMENT_GUARD_PASS");

        Console.WriteLine(
            "M4_ADMISSION_TO_REFERRAL_CLOCK_PASS");

        await VerifyReviewTransitionAsync(
            admin, coordinator, biller, anonymous);
    }
}