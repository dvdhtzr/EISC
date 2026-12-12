using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifySiblingAllocationAsync(
        NpgsqlConnection admin,
        string password)
    {
        const string siblingCase = "M3-SIBLING-CASE";
        const string siblingService = "M3-SIBLING-SERVICE";
        const string firstEvent = "M3-SHARED-FIRST";
        const string secondEvent = "M3-SHARED-SECOND";
        const string sharedBlob = "M3-SHARED-EVIDENCE";
        const string firstLine = "M3-SHARED-LINE-FIRST";
        const string secondLine = "M3-SHARED-LINE-SECOND";

        var day = new DateOnly(2026, 10, 30);

        var start = DateTimeOffset.Parse(
            "2026-10-30T13:00:00Z");

        var end = start.AddMinutes(18);

        // Separate fictional children and services, the same
        // coordinator, and exactly one shared elapsed interval.
        await RevenueSql(
            admin,
            """
            INSERT INTO person
                (agency_id,id,kind,verified_identity,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-CHILD','child',true,
                 'TEST','2026-09-01T00:00:00Z');

            INSERT INTO "case"
                (agency_id,id,child_id,referral_date,
                 assigned_coordinator_id,status,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-CASE',
                 'M3-SIBLING-CHILD',
                 '2026-09-01','M3-COORD','open',
                 'TEST','2026-09-01T00:00:00Z');

            INSERT INTO assignment
                (agency_id,id,case_id,agency_user_id,
                 role,scope,"start",approver_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-ASSIGNMENT',
                 'M3-SIBLING-CASE',
                 'M3-BILLER','biller','billing',
                 '2026-09-01T00:00:00Z',
                 'M3-REVIEWER','TEST',
                 '2026-09-01T00:00:00Z');

            INSERT INTO plan
                (agency_id,id,case_id,version,signed_at,
                 effective_from,document_blob_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-PLAN',
                 'M3-SIBLING-CASE',1,
                 '2026-10-12T12:00:00Z','2026-10-12',
                 'BLOB-PLAN','TEST',
                 '2026-10-12T12:00:00Z');

            INSERT INTO service
                (agency_id,id,case_id,plan_id,plan_version,
                 discipline,frequency,duration_minutes,
                 mode,location,status,created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-SERVICE',
                 'M3-SIBLING-CASE','M3-SIBLING-PLAN',1,
                 'service_coordination','as authorized',15,
                 'coordination','agency','in_progress',
                 'TEST','2026-10-12T12:00:00Z');

            INSERT INTO "authorization"
                (agency_id,id,service_id,start_date,end_date,
                 balance_units,version,created_by,created_at)
            VALUES
                ('AGY-A','M3-SIBLING-AUTH',
                 'M3-SIBLING-SERVICE',
                 '2026-10-12','2027-01-31',40,1,
                 'TEST','2026-10-12T12:00:00Z');

            UPDATE service
            SET authorization_id = 'M3-SIBLING-AUTH',
                authorization_version = 1
            WHERE id = 'M3-SIBLING-SERVICE';

            INSERT INTO event
                (agency_id,id,case_id,kind,author_id,
                 participant_id,channel,start_ts,end_ts,
                 confirmed_facts,bt_effective_at,
                 st_known_at,created_by,created_at)
            VALUES
                ('AGY-A',@first,'M3-CASE',
                 'service_coordination','M3-COORD',
                 'PRN-001','live_phone',@start,@end,
                 '[]',@start,@end,'TEST',@end),
                ('AGY-A',@second,'M3-SIBLING-CASE',
                 'service_coordination','M3-COORD',
                 'PRN-001','live_phone',@start,@end,
                 '[]',@start,@end,'TEST',@end);
            """,
            ("first", firstEvent),
            ("second", secondEvent),
            ("start", start),
            ("end", end));

        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        await RegisterRevenueBlob(
            admin,
            store,
            sharedBlob,
            new
            {
                groupId = "M3-SHARED-GROUP",
                start,
                end,
                members = new[]
                {
                    new { eventId = firstEvent,
                          numerator = 1, denominator = 2 },
                    new { eventId = secondEvent,
                          numerator = 1, denominator = 2 }
                }
            });

        // Both observed intervals are verified, but only one
        // allocation record is initially registered.
        await RevenueSql(
            admin,
            """
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            VALUES
                ('AGY-A','M3-SHARED-FIRST-INTERVAL',
                 'M3-CASE','M3-SERVICE',@first,
                 @blob,'interval',
                 jsonb_build_object(
                     'start',@start,'end',@end),
                 @end,clock_timestamp(),'M3-REVIEWER'),
                ('AGY-A','M3-SHARED-SECOND-INTERVAL',
                 'M3-SIBLING-CASE','M3-SIBLING-SERVICE',
                 @second,@blob,'interval',
                 jsonb_build_object(
                     'start',@start,'end',@end),
                 @end,clock_timestamp(),'M3-REVIEWER'),
                ('AGY-A','M3-SHARED-FIRST-ALLOCATION',
                 'M3-CASE','M3-SERVICE',@first,
                 @blob,'allocation',
                 '{"groupId":"M3-SHARED-GROUP",
                   "numerator":1,"denominator":2}',
                 @end,clock_timestamp(),'M3-REVIEWER');
            """,
            ("first", firstEvent),
            ("second", secondEvent),
            ("blob", sharedBlob),
            ("start", start),
            ("end", end));

        var repository = new ScopedRevenueRepository(
            Connection("eisc_m2_probe", password),
            Agency);

        var identity = new RepositoryIdentity(
            Agency, RevenueActor, "billing");

        var incomplete = await repository.ExecuteAsync(
            identity,
            RevenueCreate(
                firstLine,
                day,
                "M3-SHARED-CREATE-FIRST"));

        Check(
            incomplete.Line.ComputedMinutes == 18m &&
            incomplete.Line.Units is null &&
            incomplete.Line.Amount is null,
            "Incomplete shared allocation became billable.");

        var held = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                incomplete.Line,
                "validate",
                "M3-SHARED-VALIDATE-INCOMPLETE"));

        Check(
            held.Line.State == "Held" &&
            held.Line.HoldReasons.Contains(
                "calculation_held_or_invalid"),
            "Incomplete allocation did not produce a hold.");

        // Register the missing member through the privileged
        // synthetic evidence-ingestion boundary.
        await RevenueSql(
            admin,
            """
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            VALUES
                ('AGY-A','M3-SHARED-SECOND-ALLOCATION',
                 'M3-SIBLING-CASE','M3-SIBLING-SERVICE',
                 @event,@blob,'allocation',
                 '{"groupId":"M3-SHARED-GROUP",
                   "numerator":1,"denominator":2}',
                 @end,clock_timestamp(),'M3-REVIEWER')
            """,
            ("event", secondEvent),
            ("blob", sharedBlob),
            ("end", end));

        var refreshed = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                held.Line,
                "refresh",
                "M3-SHARED-REFRESH-FIRST"));

        var sibling = await repository.ExecuteAsync(
            identity,
            RevenueCreate(
                secondLine,
                day,
                "M3-SHARED-CREATE-SECOND") with
            {
                CaseId = siblingCase,
                ServiceId = siblingService
            });

        Check(
            refreshed.Line.ComputedMinutes == 18m &&
            sibling.Line.ComputedMinutes == 18m &&
            refreshed.Line.CountedMinutes == 9m &&
            sibling.Line.CountedMinutes == 9m &&
            refreshed.Line.CountedMinutes +
                sibling.Line.CountedMinutes == 18m &&
            refreshed.Line.Units == 1 &&
            sibling.Line.Units == 1 &&
            refreshed.Line.Amount == 19.09m &&
            sibling.Line.Amount == 19.09m,
            "Shared allocation exceeded or lost elapsed minutes.");

        var previous = await repository.ReadAsync(
            identity,
            RevenueCase,
            RevenueService,
            firstLine,
            revision: held.Line.Revision);

        Check(
            previous.State == "Held" &&
            previous.Amount is null,
            "Resolving shared allocation rewrote a held revision.");

        Check(await True(admin,
            """
            SELECT NOT EXISTS (
                SELECT 1
                FROM revenue_unit_consumption
                WHERE line_id IN (
                    'M3-SHARED-LINE-FIRST',
                    'M3-SHARED-LINE-SECOND')
            ) AND NOT EXISTS (
                SELECT 1
                FROM revenue_payment
                WHERE line_id IN (
                    'M3-SHARED-LINE-FIRST',
                    'M3-SHARED-LINE-SECOND')
            )
            """),
            "Calculating shared activity created a financial posting.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Shared allocation broke the audit chain.");

        Console.WriteLine(
            "M3_SHARED_SIBLING_ALLOCATION_PASS");
    }
}
