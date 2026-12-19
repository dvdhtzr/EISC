using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Ingest;
using EI.Rules;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5StaffingFinalAsync(
        NpgsqlConnection admin,string password)
    {
        const string testCase="R32-FINAL-CASE";
        const string service="R32-FINAL-SVC";
        const string coordinator="R32-FINAL-OSC";
        const string reviewerId="R32-FINAL-REVIEW";
        const string family="R32-FINAL-PARENT";
        const string authorization="R32-FINAL-AUTH";

        var now=DateTimeOffset.UtcNow;
        var zone=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var today=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now,zone).DateTime);

        var authorityStart=today.AddDays(-30);
        var appointmentDate=today.AddDays(-1);

        string Day(DateOnly value) =>
            value.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);

        DateTimeOffset At(DateOnly date,int hour)
        {
            var local=date.ToDateTime(new TimeOnly(hour,0));
            return new DateTimeOffset(
                local,zone.GetUtcOffset(local)).ToUniversalTime();
        }

        // Historical reported occurrences are synthetic.
        // Known time remains assigned by the actual database.
        var reported=At(appointmentDate.AddDays(-1),8);
        var startA=At(appointmentDate,9);
        var startB=At(appointmentDate,10);

        var slotA=new WeeklyStaffingSlot(
            appointmentDate.DayOfWeek,
            new TimeOnly(9,0),new TimeOnly(9,30));

        var slotB=new WeeklyStaffingSlot(
            appointmentDate.DayOfWeek,
            new TimeOnly(10,0),new TimeOnly(10,30));

        var startDate=Day(authorityStart);
        var endDate=Day(today.AddDays(60));

        var directory=Path.Combine(
            Path.GetTempPath(),
            "eisc-r32-final-"+Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);

        var key=RandomNumberGenerator.GetBytes(32);

        async Task Provision(string actor,string role)
        {
            var secret=LocalCredentialCrypto.NewTotpSecret();

            try
            {
                await LocalAccountProvisioner.ProvisionAsync(
                    Connection("postgres",password),
                    Agency,actor,actor.ToLowerInvariant(),role,
                    LocalCredentialCrypto.NewToken(),secret,key);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        try
        {
            await Provision(coordinator,"coordinator");
            await Provision(reviewerId,"supervisor");
            await Provision("R32-FINAL-SECOND","supervisor");

            // Administrative fixture construction only.
            // All staffing and review mutations below use
            // the production deterministic tools.
            await Execute(admin,$"""
                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    display_name,created_by,created_at)
                VALUES
                    ('AGY-A','R32-FINAL-CHILD','child',true,
                     'Synthetic replacement child','TEST',clock_timestamp()),
                    ('AGY-A','R32-FINAL-PARENT','parent',true,
                     'Synthetic family participant','TEST',clock_timestamp());

                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    display_name,created_by,created_at)
                SELECT 'AGY-A','R32-PROVIDER-'||n,'staff',true,
                    'Synthetic provider '||n,'TEST',clock_timestamp()
                FROM generate_series(1,5) AS n;

                INSERT INTO "case"(
                    agency_id,id,child_id,referral_date,
                    assigned_coordinator_id,status,created_by,created_at)
                VALUES(
                    'AGY-A','{testCase}','R32-FINAL-CHILD',
                    '{startDate}','{coordinator}','open',
                    'TEST',clock_timestamp());

                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,created_by,created_at)
                SELECT 'AGY-A','R32-FINAL-OSC-'||scope,
                    '{testCase}','{coordinator}','coordinator',scope,
                    clock_timestamp(),'{reviewerId}','TEST',clock_timestamp()
                FROM unnest(ARRAY['events','staffing']) AS scope;

                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,created_by,created_at)
                SELECT 'AGY-A','R32-FINAL-REVIEW-'||scope,
                    '{testCase}','{reviewerId}','supervisor',scope,
                    clock_timestamp(),'{coordinator}','TEST',clock_timestamp()
                FROM unnest(ARRAY['documents_review','consents']) AS scope;

                INSERT INTO plan(
                    agency_id,id,case_id,version,signed_at,
                    effective_from,document_blob_id,created_by,created_at)
                VALUES(
                    'AGY-A','R32-FINAL-PLAN','{testCase}',1,
                    '{startDate}'::date,'{startDate}',
                    'BLOB-PLAN','TEST',clock_timestamp());

                INSERT INTO service(
                    agency_id,id,case_id,plan_id,plan_version,
                    discipline,frequency,duration_minutes,
                    mode,location,status,created_by,created_at)
                VALUES(
                    'AGY-A','{service}','{testCase}','R32-FINAL-PLAN',1,
                    'speech','2x weekly',30,'home','home','waiting',
                    'TEST',clock_timestamp());

                INSERT INTO "authorization"(
                    agency_id,id,service_id,start_date,end_date,
                    balance_units,version,created_by,created_at)
                VALUES(
                    'AGY-A','{authorization}','{service}',
                    '{startDate}','{endDate}',100,1,
                    'TEST',clock_timestamp());

                UPDATE service
                SET authorization_id='{authorization}',
                    authorization_version=1
                WHERE agency_id='AGY-A' AND id='{service}';

                INSERT INTO event(
                    agency_id,id,case_id,kind,author_id,
                    participant_id,channel,confirmed_facts,
                    bt_effective_at,st_known_at,created_by,created_at)
                VALUES(
                    'AGY-A','R32-FAMILY-LINK','{testCase}',
                    'contact','{coordinator}','{family}',
                    'written_update','[]',clock_timestamp(),
                    clock_timestamp(),'TEST',clock_timestamp());

                INSERT INTO task(
                    agency_id,id,case_id,service_id,kind,owner_id,
                    due_at,deadline_basis,status,created_by,created_at)
                VALUES(
                    'AGY-A','R32-ORIGINAL-FIRST','{testCase}',
                    '{service}','confirm_first_visit','{coordinator}',
                    '{startDate}'::date+interval '14 days',
                    'Synthetic original commitment','open',
                    'TEST',clock_timestamp());
                """);

            var originalDue=await Scalar(admin,"""
                SELECT due_at FROM task
                WHERE agency_id='AGY-A'
                  AND id='R32-ORIGINAL-FIRST'
                """);

            var repository=new ScopedEventRepository(
                Connection("eisc_m2_probe",password),Agency);

            var identity=new RepositoryIdentity(
                Agency,coordinator,"coordination");

            async Task<JsonElement> ReadService()
            {
                var result=await repository.ReadOperationalStageAsync(
                    identity,"staffing",new StageReadCommand(testCase));

                return result.Decision.GetProperty("services")
                    .EnumerateArray().Single(item=>
                        item.GetProperty("serviceId").GetString()==service);
            }

            async Task<JsonElement> Disruption(string target)
            {
                var value=await ReadService();

                return value.GetProperty("delivery")
                    .GetProperty("replacement")
                    .GetProperty("disruptions")
                    .EnumerateArray().Single(item=>
                        item.GetProperty("sourceEventId").GetString()==target);
            }

            async Task RequireResolved(
                string target,bool expected,string? status=null)
            {
                var item=await Disruption(target);

                Check(item.GetProperty("resolved").GetBoolean()==expected,
                    "Unexpected linked replacement disposition.");

                if (status is not null)
                    Check(item.GetProperty("status").GetString()==status,
                        "Unexpected replacement status.");
            }

            var initial=await ReadService();

            Check(initial.GetProperty("planning")
                .GetProperty("canPrepareStaffing").GetBoolean(),
                "Synthetic current authority not established.");

            var reviewerPassword=Guid.NewGuid().ToString("N");

            await Execute(admin,$"""
                CREATE ROLE eisc_r32_final_reviewer LOGIN
                    NOSUPERUSER NOCREATEDB NOCREATEROLE
                    NOREPLICATION NOBYPASSRLS
                    PASSWORD '{reviewerPassword}';

                GRANT eisc_packet_operator TO eisc_r32_final_reviewer;

                INSERT INTO mde_packet_principal(
                    login_name,agency_id,actor_id)
                VALUES(
                    'eisc_r32_final_reviewer','AGY-A','{reviewerId}');
                """);

            using var store=new LocalBlobStore(
                new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),
                RequiredEnvironment("EISC_M2_BLOB_SECRET"));

            await store.ProvisionBucketsAsync();

            var reviewClient=new PacketDocumentClient(
                Connection("eisc_r32_final_reviewer",reviewerPassword),
                store);

            async Task<string> Review(
                string target,string kind,
                int version=0,string decision="verified")
            {
                var id=Guid.NewGuid().ToString("N");
                var source=Path.Combine(directory,id+".pdf");
                var inspection=Path.Combine(directory,id+"-copy.pdf");

                await File.WriteAllBytesAsync(source,
                    Encoding.UTF8.GetBytes(
                        "%PDF-1.4\n% Synthetic evidence "+id+
                        "\n%%EOF\n"));

                var result=await reviewClient.ReviewStaffingReportAsync(
                    testCase,service,target,kind,id,version,
                    source,inspection,(report,hash)=>
                    {
                        Check(report.Contains(target,
                            StringComparison.Ordinal) && hash.Length==64,
                            "Exact source review binding missing.");

                        return (decision,
                            "Synthetic independent source classification.");
                    });

                Check(result==id,"Unexpected review receipt identity.");

                return result;
            }

            async Task Denied(
                string target,string kind,string sqlState)
            {
                var missing=Path.Combine(directory,"not-present.pdf");

                try
                {
                    await reviewClient.ReviewStaffingReportAsync(
                        testCase,service,target,kind,
                        Guid.NewGuid().ToString("N"),0,missing,
                        Path.Combine(directory,"unauthorized-copy.pdf"),
                        (_,_)=>throw new InvalidOperationException(
                            "Unauthorized source inspection."));
                }
                catch (PostgresException error)
                    when (error.SqlState==sqlState)
                {
                    return;
                }

                throw new InvalidOperationException(
                    "Expected review admission rejection.");
            }

            // =====================================
            // R3.2G: real replacement transactions
            // =====================================

            await repository.RecordStaffingPreferenceAsync(
                identity,new StaffingPreferenceCommand(
                    testCase,service,"R32-FINAL-PREFERENCES",0,
                    new StaffingPreferenceBody(
                        family,"Synthetic family constraints",
                        reported,["home"],["home"],
                        [slotA,slotB],"en",true)));

            var revision=0;
            var deliveryVersion=0;

            async Task<StaffingActionResult> Report(
                StaffingReportBody body)
            {
                var value=await repository.RecordStaffingReportAsync(
                    identity,new StaffingReportCommand(
                        testCase,service,Guid.NewGuid().ToString("N"),
                        revision,body));

                Check(value.Revision==revision+1,
                    "Unexpected staffing report version.");

                revision=value.Revision;
                return value;
            }

            async Task Search(string operation)
            {
                await Report(new StaffingReportBody(
                    operation,null,"Synthetic search report",
                    reported,null,null,null));
            }

            async Task<int> Offer(int provider,WeeklyStaffingSlot slot)
            {
                var providerId="R32-PROVIDER-"+provider;

                var offer=await Report(new StaffingReportBody(
                    "record_offer",providerId,
                    "Synthetic reported compatible capacity",
                    reported,new StaffingOfferBody(
                        authorization,1,providerId,
                        "home","home",["en"],[slot],
                        appointmentDate,now.AddDays(5)),
                    null,null));

                await Report(new StaffingReportBody(
                    "record_family_choice",family,
                    "Synthetic family selects exact offer",
                    reported,null,offer.Revision,"accept"));

                return offer.Revision;
            }

            async Task<StaffingDeliveryResult> Delivery(
                string operation,int offer,string participant,
                DateTimeOffset occurrence,
                DateTimeOffset? appointment=null,string? replaces=null)
            {
                var result=await repository.RecordStaffingDeliveryAsync(
                    identity,new StaffingDeliveryCommand(
                        testCase,service,Guid.NewGuid().ToString("N"),
                        deliveryVersion,new StaffingDeliveryBody(
                            operation,offer,participant,
                            "Synthetic delivery continuity report",
                            occurrence,appointment,replaces)));

                Check(result.Version==deliveryVersion+1,
                    "Unexpected delivery report version.");

                deliveryVersion=result.Version;
                return result;
            }

            async Task Commit(int offer,int provider)
            {
                await Delivery("provider_commitment",offer,
                    "R32-PROVIDER-"+provider,reported);
            }

            async Task Plan(int offer,int provider,DateTimeOffset visit)
            {
                await Delivery("plan_start",offer,
                    "R32-PROVIDER-"+provider,reported,visit);
            }

            await Search("open_search");

            var originalA=await Offer(1,slotA);
            var originalB=await Offer(2,slotB);

            await Commit(originalA,1);
            await Commit(originalB,2);

            var lostA=await Delivery(
                "provider_departure",originalA,
                "R32-PROVIDER-1",reported);

            var lostB=await Delivery(
                "provider_departure",originalB,
                "R32-PROVIDER-2",reported);

            await RequireResolved(lostA.SourceEventId,false);
            await RequireResolved(lostB.SourceEventId,false);

            await Search("open_replacement_search");

            var replacementA=await Offer(3,slotA);

            await Commit(replacementA,3);
            await Plan(replacementA,3,startA);

            // An invented disruption link must be rejected.
            await Reject<InvalidOperationException>(()=>
                Delivery("reported_start",replacementA,family,
                    startA.AddMinutes(30),null,"invented-disruption"));

            var actualA=await Delivery(
                "reported_start",replacementA,family,
                startA.AddMinutes(30),null,lostA.SourceEventId);

            Check(actualA.ReplacesDisruptionEventId==lostA.SourceEventId,
                "Exact replacement link not retained.");

            await RequireResolved(lostA.SourceEventId,false);

            await Review(actualA.SourceEventId,"delivery");

            // One reviewed slot cannot establish full coverage.
            await RequireResolved(lostA.SourceEventId,false);
            await RequireResolved(lostB.SourceEventId,false);

            Console.WriteLine("M5_R32G_PARTIAL_REPLACEMENT_PASS");

            var replacementB=await Offer(4,slotB);

            await Commit(replacementB,4);
            await Plan(replacementB,4,startB);

            var actualB=await Delivery(
                "reported_start",replacementB,family,
                startB.AddMinutes(30),null,lostB.SourceEventId);

            await RequireResolved(lostB.SourceEventId,false);

            await Review(actualB.SourceEventId,"delivery");

            await RequireResolved(
                lostA.SourceEventId,true,"linked_replacement_reviewed");

            await RequireResolved(
                lostB.SourceEventId,true,"linked_replacement_reviewed");

            Check(!(await ReadService())
                .GetProperty("delivery")
                .GetProperty("replacement")
                .GetProperty("required").GetBoolean(),
                "Full reviewed coverage did not resolve both disruptions.");

            Console.WriteLine("M5_R32G_CONCURRENT_REPLACEMENT_PASS");

            // A newly reported competing slot cannot be counted
            // as additional independent available capacity.
            var competing=await Offer(5,slotA);

            await Commit(competing,5);
            await Plan(competing,5,startA);

            var actualCompeting=await Delivery(
                "reported_start",competing,family,startA.AddMinutes(30));

            await Review(actualCompeting.SourceEventId,"delivery");

            var competingProjection=await ReadService();

            Check(competingProjection.GetProperty("reports")
                .GetProperty("coverage")
                .GetProperty("competingSlots").GetBoolean(),
                "Competing reviewed capacity was not detected.");

            await RequireResolved(lostA.SourceEventId,false);
            await RequireResolved(lostB.SourceEventId,false);

            Check(!competingProjection.GetProperty("firstVisitConfirmed")
                .GetBoolean(),
                "Staffing report incorrectly established formal first visit.");

            Console.WriteLine("M5_R32G_LINKED_REPLACEMENT_PASS");

            // =====================================
            // R3.2H: independent exception review
            // =====================================

            var ordinary=new StaffingTimingAnchors(
                authorityStart,authorityStart,authorityStart,
                null,null,"ordinary");

            var timing1=await repository.RecordStaffingTimingAsync(
                identity,new StaffingTimingCommand(
                    testCase,service,"R32-TIMING-ORDINARY",0,
                    new StaffingTimingBody(
                        ordinary,"SYNTHETIC-ORDINARY",
                        "Synthetic original timing anchors",now)));

            var kinds=new[]{
                "parent_signature","written_consent",
                "projected_initiation","device_applicability"
            };

            foreach (var kind in kinds)
                await Review(timing1.SourceEventId,kind);

            var originalReview=(await ReadService())
                .GetProperty("timingReports")
                .GetProperty("originalReview");

            Check(originalReview.GetProperty("status").GetString()
                    =="ordinary_evidence_reviewed",
                "Original ordinary review not established.");

            var originalDate=originalReview
                .GetProperty("evidenceReviewedOrdinaryDate").GetString();

            Check(originalDate==Day(authorityStart.AddDays(14)),
                "Unexpected original ordinary deadline.");

            // Ordinary timing cannot be reviewed as an exception.
            await Denied(timing1.SourceEventId,
                "exception_disposition","23514");

            var timing2=await repository.RecordStaffingTimingAsync(
                identity,new StaffingTimingCommand(
                    testCase,service,"R32-TIMING-EXCEPTION",1,
                    new StaffingTimingBody(
                        ordinary with { DeviceApplicability="device" },
                        "SYNTHETIC-DEVICE",
                        "Synthetic exception report requiring review",now)));

            foreach (var kind in kinds)
                await Review(timing2.SourceEventId,kind);

            async Task RequireException(string disposition)
            {
                var timing=(await ReadService())
                    .GetProperty("timingReports");

                var current=timing.GetProperty("currentReview");

                Check(current.GetProperty("status").GetString()
                        =="exception_policy_review_required" &&
                    current.GetProperty("exceptionDisposition")
                        .GetString()==disposition &&
                    current.GetProperty("evidenceReviewedOrdinaryDate")
                        .ValueKind==JsonValueKind.Null,
                    "Exception review improperly established a deadline.");

                Check(timing.GetProperty("originalReview")
                    .GetProperty("evidenceReviewedOrdinaryDate")
                    .GetString()==originalDate,
                    "Original timing review changed.");
            }

            await RequireException("exception_disposition_pending");

            await Review(timing2.SourceEventId,
                "exception_disposition",0,"rejected");

            await RequireException("exception_not_established");

            await Review(timing2.SourceEventId,
                "exception_disposition",1,"verified");

            await RequireException(
                "exception_document_reviewed_policy_unestablished");

            async Task<QueueAttention> TimingAttention()
            {
                var queue=await repository.ReadWorkQueueAsync(identity);

                return queue.Attention.Single(item=>
                    item.CaseId==testCase &&
                    item.ServiceId==service &&
                    item.Kind is "timing_policy_review"
                        or "timing_evidence_review");
            }

            var routing=await TimingAttention();

            Check(routing.ReviewOwnerId==reviewerId &&
                routing.ReviewRoutingStatus=="eligible_supervisor_identified",
                "Unique eligible supervisor not identified.");

            await Execute(admin,$"""
                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,created_by,created_at)
                SELECT 'AGY-A','R32-SECOND-'||scope,
                    '{testCase}','R32-FINAL-SECOND','supervisor',scope,
                    clock_timestamp(),'{coordinator}','TEST',clock_timestamp()
                FROM unnest(ARRAY['documents_review','consents']) AS scope;
                """);

            routing=await TimingAttention();

            Check(routing.ReviewOwnerId is null &&
                routing.ReviewRoutingStatus=="supervisor_selection_required",
                "Multiple reviewers arbitrarily resolved.");

            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A'
                  AND id IN ('R32-SECOND-documents_review',
                             'R32-SECOND-consents');
                """);

            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A'
                  AND id='R32-FINAL-REVIEW-consents';
                """);

            await Denied(timing2.SourceEventId,
                "exception_disposition","42501");

            var revoked=(await ReadService())
                .GetProperty("timingReports");

            Check(revoked.GetProperty("currentReview")
                    .GetProperty("status").GetString()
                    =="independent_review_pending",
                "Revoked consent scope retained timing verification.");

            routing=await TimingAttention();

            Check(routing.ReviewOwnerId is null &&
                routing.ReviewRoutingStatus=="supervisor_scope_missing",
                "Reviewer without consent scope remained eligible.");

            // End document review scope as well.
            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A'
                  AND id='R32-FINAL-REVIEW-documents_review';
                """);

            await Denied(actualA.SourceEventId,"delivery","42501");

            var evidence=(await ReadService())
                .GetProperty("delivery").GetProperty("evidence");

            Check(evidence.EnumerateArray().Any(item=>
                item.GetProperty("targetEventId").GetString()
                    ==actualA.SourceEventId &&
                item.GetProperty("status").GetString()=="review_required"),
                "Revoked document scope retained current delivery review.");

            Check(Equals(originalDue,await Scalar(admin,"""
                SELECT due_at FROM task
                WHERE agency_id='AGY-A' AND id='R32-ORIGINAL-FIRST'
                  AND status='open'
                """)),"Review changed original open task.");

            Console.WriteLine("M5_R32H_EXCEPTION_AUTHORITY_PASS");

            // =====================================
            // R3.2I: real queue scale measurements
            // =====================================

            // 100 assigned cases, one inaccessible control,
            // and one event-only control. Two services per case.
            await Execute(admin,$"""
                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    display_name,created_by,created_at)
                SELECT 'AGY-A','R32-SCALE-CHILD-'||n,'child',true,
                    'Synthetic scale child '||n,'TEST',clock_timestamp()
                FROM generate_series(1,102) AS n;

                INSERT INTO "case"(
                    agency_id,id,child_id,referral_date,
                    assigned_coordinator_id,status,created_by,created_at)
                SELECT 'AGY-A','R32-SCALE-'||n,'R32-SCALE-CHILD-'||n,
                    '{startDate}','{coordinator}','open',
                    'TEST',clock_timestamp()
                FROM generate_series(1,102) AS n;

                INSERT INTO plan(
                    agency_id,id,case_id,version,signed_at,
                    effective_from,document_blob_id,created_by,created_at)
                SELECT 'AGY-A','R32-SCALE-PLAN-'||n,
                    'R32-SCALE-'||n,1,'{startDate}'::date,
                    '{startDate}','BLOB-PLAN','TEST',clock_timestamp()
                FROM generate_series(1,102) AS n;

                INSERT INTO service(
                    agency_id,id,case_id,plan_id,plan_version,
                    discipline,frequency,duration_minutes,mode,location,
                    status,created_by,created_at)
                SELECT 'AGY-A','R32-SCALE-SVC-'||n||'-'||s,
                    'R32-SCALE-'||n,'R32-SCALE-PLAN-'||n,1,
                    'speech','2x weekly',30,'home','home',
                    'waiting','TEST',clock_timestamp()
                FROM generate_series(1,102) AS n
                CROSS JOIN generate_series(1,2) AS s;

                INSERT INTO "authorization"(
                    agency_id,id,service_id,start_date,end_date,
                    balance_units,version,created_by,created_at)
                SELECT agency_id,'AUTH-'||id,id,
                    '{startDate}','{endDate}',100,1,
                    'TEST',clock_timestamp()
                FROM service
                WHERE agency_id='AGY-A'
                  AND id LIKE 'R32-SCALE-SVC-%';

                UPDATE service
                SET authorization_id='AUTH-'||id,
                    authorization_version=1
                WHERE agency_id='AGY-A'
                  AND id LIKE 'R32-SCALE-SVC-%';

                INSERT INTO task(
                    agency_id,id,case_id,service_id,kind,owner_id,
                    due_at,deadline_basis,status,created_by,created_at)
                SELECT agency_id,'TASK-'||id,case_id,id,
                    'confirm_first_visit','{coordinator}',
                    clock_timestamp()-interval '1 day',
                    'Synthetic scale deadline','open',
                    'TEST',clock_timestamp()
                FROM service
                WHERE agency_id='AGY-A'
                  AND id LIKE 'R32-SCALE-SVC-%';

                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,created_by,created_at)
                VALUES(
                    'AGY-A','R32-SCALE-CONTROL-EVENTS',
                    'R32-SCALE-102','{coordinator}','coordinator','events',
                    clock_timestamp(),'{reviewerId}','TEST',clock_timestamp());

                ANALYZE;
                """);

            var previous=0;

            foreach (var count in new[]{25,50,100})
            {
                await Execute(admin,$"""
                    INSERT INTO assignment(
                        agency_id,id,case_id,agency_user_id,
                        role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A','R32-SCALE-'||n||'-'||scope,
                        'R32-SCALE-'||n,'{coordinator}',
                        'coordinator',scope,clock_timestamp(),
                        '{reviewerId}','TEST',clock_timestamp()
                    FROM generate_series({previous+1},{count}) AS n
                    CROSS JOIN unnest(
                        ARRAY['events','staffing']) AS scope;

                    ANALYZE assignment;
                    """);

                previous=count;

                void ValidateQueue(CoordinatorQueueSnapshot queue)
                {
                    Check(queue.Cases.Length==count+2,
                        "Incorrect scaled assigned case count.");

                    Check(queue.Tasks.Length==2*count+3,
                        "Incorrect scaled task count.");

                    Check(!queue.Cases.Any(c=>
                            c.CaseId=="R32-SCALE-101") &&
                        !queue.Tasks.Any(t=>
                            t.CaseId=="R32-SCALE-101") &&
                        !queue.Attention.Any(a=>
                            a.CaseId is "R32-SCALE-101"
                                or "R32-SCALE-102"),
                        "Queue disclosed unauthorized staffing attention.");

                    for (var n=1;n<=count;n++)
                    {
                        var caseId="R32-SCALE-"+n;

                        Check(queue.Attention.Count(a=>
                            a.CaseId==caseId &&
                            a.Kind=="timing_evidence_review")==2,
                            "Missing scaled service timing attention.");

                        Check(queue.Attention.Any(a=>
                            a.CaseId==caseId &&
                            a.Kind=="monthly_conversation_missing"),
                            "Missing scaled monthly monitoring attention.");
                    }
                }

                // Warm-up is excluded from recorded measurements.
                ValidateQueue(await repository.ReadWorkQueueAsync(identity));

                var measurements=new List<double>();

                for (var sample=0;sample<3;sample++)
                {
                    using var timeout=new CancellationTokenSource(
                        TimeSpan.FromMinutes(2));

                    var watch=Stopwatch.StartNew();

                    var queue=await repository.ReadWorkQueueAsync(
                        identity,timeout.Token);

                    watch.Stop();

                    ValidateQueue(queue);
                    measurements.Add(watch.Elapsed.TotalMilliseconds);
                }

                measurements.Sort();

                Console.WriteLine(FormattableString.Invariant(
                    $"M5_R32I_QUEUE_SAMPLE cases={count} services={count*2} minMs={measurements[0]:F1} medianMs={measurements[1]:F1} maxMs={measurements[2]:F1}"));
            }

            Check(await True(admin,
                "SELECT eisc_verify_audit_chain()"),
                "Final staffing acceptance audit chain invalid.");

            Console.WriteLine("M5_R32I_QUEUE_SCALE_MEASURED");
            Console.WriteLine("M5_R32_FINAL_SCENARIOS_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);

            await Execute(admin,"""
                DELETE FROM mde_packet_principal
                WHERE login_name='eisc_r32_final_reviewer';

                DROP ROLE IF EXISTS eisc_r32_final_reviewer;
                """);

            Directory.Delete(directory,true);
        }
    }
}
