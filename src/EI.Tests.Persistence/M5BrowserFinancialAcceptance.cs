using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5BrowserFinancialAsync(
        NpgsqlConnection admin,
        string password,
        string origin,
        string loginPassword,
        byte[] secret)
    {
        if (Environment.GetEnvironmentVariable(
            "EISC_M5_BROWSER_EXCHANGE") is null)
            return;

        // Preserve the original excluded-activity correction.
        await new BrowserFinancialFixture("Q2B",false)
            .VerifyAsync(admin,password,origin,loginPassword,secret);

        // Exercise Cleveland's exact one-minute correction
        // independently, without altering the M3 or Q2B history.
        await new BrowserFinancialFixture("Q43B",true)
            .VerifyAsync(admin,password,origin,loginPassword,secret);
    }

    private sealed class BrowserFinancialFixture(
        string prefix,bool exactDuration)
    {
    private string Q2BRevenueCase => $"{prefix}-CASE";
    private string Q2BRevenueService => $"{prefix}-SERVICE";
    private string Q2BRevenueActor => $"{prefix}-BILLER";
    private string Q2BRevenueReviewer => $"{prefix}-REVIEWER";
    private string Q2BRevenueCoordinator => $"{prefix}-COORD";
    private string Q2BRevenueLineId => $"{prefix}-ORIGINAL";

    private async Task Q2BRevenueSql(
        NpgsqlConnection db,
        string sql,
        params (string Key, object Value)[] parameters)
    {
        await using var command =
            new NpgsqlCommand(sql, db);

        foreach (var (key, value) in parameters)
            command.Parameters.AddWithValue(key, value);

        await command.ExecuteNonQueryAsync();
    }

    private async Task<DateTimeOffset> Q2BRevenueNow(
        NpgsqlConnection db)
    {
        await using var command =
            new NpgsqlCommand(
                "SELECT clock_timestamp()", db);

        await using var reader =
            await command.ExecuteReaderAsync();

        await reader.ReadAsync();

        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    private async Task Q2BRegisterRevenueBlob(
        NpgsqlConnection admin,
        LocalBlobStore store,
        string blobId,
        object payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new { synthetic = true, blobId, payload });

        var address = await store.PutAsync(
            "originals",
            bytes,
            "application/json");

        var restored =
            await store.FetchVerifiedAsync(address);

        Check(bytes.SequenceEqual(restored),
            "Revenue evidence blob integrity failed.");

        await Q2BRevenueSql(
            admin,
            $"""
            INSERT INTO blob
                (agency_id,id,bucket,hash,length_bytes,
                 content_type,created_by,created_at)
            VALUES
                ('AGY-A',@id,@bucket,@hash,@length,
                 'application/json','{prefix}-REVIEWER',
                 clock_timestamp())
            """,
            ("id", blobId),
            ("bucket", address.Bucket),
            ("hash", address.Sha256),
            ("length", address.LengthBytes));
    }

    private async Task Q2BRegisterRevenueEvidence(
        NpgsqlConnection admin,
        LocalBlobStore store,
        string id,
        string kind,
        object payload,
        string? eventId = null)
    {
        var blobId = id + "-BLOB";

        await Q2BRegisterRevenueBlob(
            admin, store, blobId, payload);

        await Q2BRevenueSql(
            admin,
            $"""
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            VALUES
                ('AGY-A',@id,'{prefix}-CASE','{prefix}-SERVICE',
                 NULLIF(@event,''),
                 @blob,@kind,CAST(@payload AS jsonb),
                 clock_timestamp(),clock_timestamp(),
                 '{prefix}-REVIEWER')
            """,
            ("id", id),
            ("event", eventId ?? ""),
            ("blob", blobId),
            ("kind", kind),
            ("payload", JsonSerializer.Serialize(payload)));
    }

    private async Task Q2BPrepareRevenueCase(
        NpgsqlConnection admin)
    {
        // Separate fictional case and worker, so the original
        // DEMO-001 paid history and author intervals are untouched.
        await Q2BRevenueSql(
            admin,
            $"""
            INSERT INTO person
                (agency_id,id,kind,verified_identity,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-CHILD','child',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','{prefix}-BILLER-PERSON','staff',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','{prefix}-REVIEWER-PERSON','staff',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','{prefix}-COORD-PERSON','staff',true,
                 'TEST','2026-09-01T00:00:00Z');

            INSERT INTO user_account
                (agency_id,id,person_id,username,roles,
                 argon2_hash,totp_secret,created_by,created_at)
            SELECT
                'AGY-A',id,person_id,id,ARRAY[role],
                'DISPOSABLE-TEST-ONLY',
                'DISPOSABLE-TEST-ONLY',
                'TEST','2026-09-01T00:00:00Z'
            FROM (
                VALUES
                    ('{prefix}-BILLER','{prefix}-BILLER-PERSON','biller'),
                    ('{prefix}-REVIEWER','{prefix}-REVIEWER-PERSON','supervisor'),
                    ('{prefix}-COORD','{prefix}-COORD-PERSON','coordinator')
            ) AS actor(id,person_id,role);

            INSERT INTO "case"
                (agency_id,id,child_id,referral_date,
                 assigned_coordinator_id,status,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-CASE','{prefix}-CHILD',
                 '2026-09-01','{prefix}-COORD','open',
                 'TEST','2026-09-01T00:00:00Z');

            INSERT INTO assignment
                (agency_id,id,case_id,agency_user_id,
                 role,scope,"start",approver_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-ASGN-BILLER','{prefix}-CASE',
                 '{prefix}-BILLER','biller','billing',
                 '2026-09-01T00:00:00Z',
                 '{prefix}-REVIEWER','TEST',
                 '2026-09-01T00:00:00Z'),
                ('AGY-A','{prefix}-ASGN-COORD','{prefix}-CASE',
                 '{prefix}-COORD','coordinator','events',
                 '2026-09-01T00:00:00Z',
                 '{prefix}-REVIEWER','TEST',
                 '2026-09-01T00:00:00Z');

            INSERT INTO plan
                (agency_id,id,case_id,version,signed_at,
                 effective_from,document_blob_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-PLAN','{prefix}-CASE',1,
                 '2026-10-12T12:00:00Z','2026-10-12',
                 'BLOB-PLAN','TEST','2026-10-12T12:00:00Z');

            INSERT INTO service
                (agency_id,id,case_id,plan_id,plan_version,
                 discipline,frequency,duration_minutes,
                 mode,location,status,created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-SERVICE','{prefix}-CASE','{prefix}-PLAN',1,
                 'service_coordination','as authorized',15,
                 'coordination','agency','in_progress',
                 'TEST','2026-10-12T12:00:00Z');

            INSERT INTO "authorization"
                (agency_id,id,service_id,start_date,end_date,
                 balance_units,version,created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-AUTH','{prefix}-SERVICE',
                 '2026-10-12','2027-01-31',2,1,
                 'TEST','2026-10-12T12:00:00Z');

            UPDATE service
            SET authorization_id = '{prefix}-AUTH',
                authorization_version = 1
            WHERE id = '{prefix}-SERVICE';

            INSERT INTO event
                (agency_id,id,case_id,kind,author_id,
                 participant_id,channel,start_ts,end_ts,
                 confirmed_facts,source_blob_id,
                 bt_effective_at,st_known_at,
                 created_by,created_at)
            SELECT
                agency_id,'{prefix}-' || id,'{prefix}-CASE',
                kind,'{prefix}-COORD',participant_id,channel,
                start_ts,end_ts,confirmed_facts,source_blob_id,
                bt_effective_at,st_known_at,
                'TEST',created_at
            FROM event
            WHERE case_id = 'DEMO-001'
              AND id IN ('E01','E02','E03','E04','E05');

            INSERT INTO event
                (agency_id,id,case_id,kind,author_id,
                 channel,start_ts,end_ts,confirmed_facts,
                 bt_effective_at,st_known_at,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-BALANCE-E01','{prefix}-CASE',
                 'service_coordination','{prefix}-COORD',
                 'live_phone',
                 '2026-10-27T13:00:00Z',
                 '2026-10-27T13:09:00Z','[]',
                 '2026-10-27T13:00:00Z',
                 '2026-10-27T13:10:00Z',
                 'TEST','2026-10-27T13:10:00Z');
            """);
    }

    private RevenueCommand Q2BRevenueCreate(
        string id,
        DateOnly day,
        string key) =>
        new(
            Q2BRevenueCase,
            Q2BRevenueService,
            id,
            "create",
            0,
            key,
            day,
            "SYNTHETIC-SC-BILLING",
            1,
            "SYNTHETIC-RATE-V1",
            1);

    private RevenueCommand Q2BRevenueNext(
        RevenueView line,
        string operation,
        string key,
        string? evidence = null,
        string? approval = null,
        string? newLine = null) =>
        new(
            Q2BRevenueCase,
            Q2BRevenueService,
            line.LineId,
            operation,
            line.Revision,
            key,
            EvidenceId: evidence,
            ApprovalId: approval,
            NewLineId: newLine);


    public async Task VerifyAsync(
        NpgsqlConnection admin,
        string password,
        string origin,
        string loginPassword,
        byte[] secret)
    {
        if (Environment.GetEnvironmentVariable(
            "EISC_M5_BROWSER_EXCHANGE") is null)
            return;

        var originalId = $"{prefix}-ORIGINAL";
        var correctionEvidence = $"{prefix}-SIGNED-CORRECTION";
        const string browserActor = "M5-QUEUE-BILLER";

        await Q2BPrepareRevenueCase(admin);

        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        using var fixture = JsonDocument.Parse(
            await File.ReadAllTextAsync(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "seed",
                    "EI_Synthetic_Cases.json")));

        var scenarios = fixture.RootElement
            .GetProperty("m3_scenarios");

        var t04 = scenarios.GetProperty("T04");

        foreach (var item in t04
            .GetProperty("verification").EnumerateArray())
        {
            var id = $"{prefix}-" +
                item.GetProperty("event_id").GetString();

            await Q2BRegisterRevenueEvidence(
                admin,store,id+"-INTERVAL","interval",
                new
                {
                    start=item.GetProperty("start")
                        .GetDateTimeOffset(),
                    end=item.GetProperty("end")
                        .GetDateTimeOffset()
                },
                id);
        }

        foreach (var item in t04
            .GetProperty("allocations").EnumerateArray())
        {
            var id = $"{prefix}-" +
                item.GetProperty("event_id").GetString();

            await Q2BRegisterRevenueEvidence(
                admin,store,id+"-ALLOCATION","allocation",
                new
                {
                    numerator=item.GetProperty("numerator")
                        .GetInt32(),
                    denominator=item.GetProperty("denominator")
                        .GetInt32()
                },
                id);
        }

        var repository = new ScopedRevenueRepository(
            Connection("eisc_m2_probe",password),
            Agency);

        var identity = new RepositoryIdentity(
            Agency,Q2BRevenueActor,"billing");

        var day = new DateOnly(2026,10,26);

        // Establish a disposable synthetic paid line through
        // the existing authorized repository operations.
        var calculated = await repository.ExecuteAsync(
            identity,
            Q2BRevenueCreate(
                originalId,day,$"{prefix}-CREATE-KEY"));

        Check(
            calculated.Line.CountedMinutes==16m &&
            calculated.Line.Units==2 &&
            calculated.Line.Amount==38.18m,
            "Q2B independent calculation fixture incorrect.");

        await Q2BRegisterRevenueEvidence(
            admin,store,$"{prefix}-ELIGIBILITY","eligibility",
            new
            {
                lineId=originalId,
                day,
                authorizationVersion=1,
                eventIds=new[] { $"{prefix}-E01",$"{prefix}-E02" },
                approved=true,
                credentialsVerified=true,
                duplicateClear=true,
                timingClear=true
            });

        // The four separate checks that release needs.
        foreach (var check in new[] { "credentials","order","signatures","notes" })
            await Q2BRegisterRevenueEvidence(
                admin,store,$"{prefix}-CHECK-{check}","release_check",
                new
                {
                    lineId=originalId,day,authorizationVersion=1,
                    eventIds=new[] { $"{prefix}-E01",$"{prefix}-E02" },check,result="passed"
                });

        var validated = await repository.ExecuteAsync(
            identity,
            Q2BRevenueNext(
                calculated.Line,"validate",
                $"{prefix}-VALIDATE",$"{prefix}-ELIGIBILITY"));

        Check(validated.Line.State=="Validated",
            "Q2B fixture validation failed.");

        var released = await repository.ExecuteAsync(
            identity,
            Q2BRevenueNext(
                validated.Line,"release",
                $"{prefix}-RELEASE",$"{prefix}-ELIGIBILITY"));

        Check(released.Line.State=="Released",
            "Q2B fixture release failed.");

        await Q2BRegisterRevenueEvidence(
            admin,store,
            $"{prefix}-SUBMISSION-APPROVAL","submission",
            new
            {
                lineId=originalId,
                submissionId=$"{prefix}-SUBMISSION",
                authorizationVersion=1,
                units=2,
                amount=38.18m,
                approved=true
            });

        var submitted = await repository.ExecuteAsync(
            identity,
            Q2BRevenueNext(
                released.Line,"submit",
                $"{prefix}-SUBMIT-KEY",
                $"{prefix}-ELIGIBILITY",
                $"{prefix}-SUBMISSION-APPROVAL"));

        Check(
            submitted.Line.State=="Submitted" &&
            submitted.Line.SubmittedAmount==38.18m,
            "Q2B synthetic submission fixture failed.");

        await Q2BRegisterRevenueEvidence(
            admin,store,$"{prefix}-PAYMENT-EVIDENCE","payment",
            new
            {
                lineId=originalId,
                submissionId=$"{prefix}-SUBMISSION",
                remittanceId=$"{prefix}-REMITTANCE",
                amount=38.18m,
                verified=true
            });

        var paid = await repository.ExecuteAsync(
            identity,
            Q2BRevenueNext(
                submitted.Line,"post_payment",
                $"{prefix}-PAYMENT-KEY",
                $"{prefix}-PAYMENT-EVIDENCE"));

        Check(
            paid.Line.PaidAmount==38.18m &&
            paid.Line.PaymentCount==1,
            "Q2B synthetic paid-line fixture failed.");

        var reconciled = await repository.ExecuteAsync(
            identity,
            Q2BRevenueNext(
                paid.Line,"reconcile",$"{prefix}-RECONCILE"));

        Check(reconciled.Line.State=="Reconciled",
            "Q2B synthetic reconciliation failed.");

        // Independently register the same signed-evidence
        // contract used by the established T06 fixture.
        var t06 = scenarios.GetProperty("T06");

        var previousId = $"{prefix}-" +
            t06.GetProperty("previous_event_id").GetString();

        var correctedId = $"{prefix}-" +
            t06.GetProperty("corrected_event_id").GetString();

        var correctedKind = exactDuration
            ? "staffing_call"
            : t06.GetProperty("corrected_kind").GetString()!;

        var signedAt = await Q2BRevenueNow(admin);

        var correctionPayload = new
        {
            lineId=originalId,
            previousEventId=previousId,
            correctedEventId=correctedId,
            correctedKind,
            signerId=t06.GetProperty("signer_id").GetString(),
            signatureVerified=t06
                .GetProperty("signature_verified").GetBoolean(),
            signerAuthorized=t06
                .GetProperty("signer_authorized").GetBoolean(),
            signedAt
        };

        await Q2BRegisterRevenueBlob(
            admin,store,correctionEvidence,correctionPayload);

        await Q2BRevenueSql(
            admin,
            $"""
            WITH known AS (
                SELECT clock_timestamp() AS at
            ),
            corrected AS (
                INSERT INTO event
                    (agency_id,id,case_id,kind,author_id,
                     participant_id,channel,start_ts,end_ts,
                     confirmed_facts,source_blob_id,
                     bt_effective_at,st_known_at,prev_event_id,
                     created_by,created_at)
                SELECT
                    e.agency_id,@corrected,e.case_id,@kind,
                    e.author_id,e.participant_id,e.channel,
                    e.start_ts,
                    CASE WHEN @exact THEN
                        e.end_ts-interval '1 minute'
                    ELSE e.end_ts END,
                    e.confirmed_facts,@blob,
                    e.bt_effective_at,known.at,e.id,
                    '{prefix}-REVIEWER',known.at
                FROM event e CROSS JOIN known
                WHERE e.id=@previous
                  AND e.case_id='{prefix}-CASE'
                RETURNING id,st_known_at
            )
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            SELECT
                'AGY-A',@blob,'{prefix}-CASE','{prefix}-SERVICE',
                id,@blob,'correction',CAST(@payload AS jsonb),
                @signed,st_known_at,'{prefix}-REVIEWER'
            FROM corrected
            """,
            ("corrected",correctedId),
            ("previous",previousId),
            ("kind",correctedKind),
            ("exact",exactDuration),
            ("blob",correctionEvidence),
            ("signed",signedAt),
            ("payload",JsonSerializer.Serialize(
                correctionPayload)));

        if (exactDuration)
        {
            // A corrected eligible event must carry its own
            // verified interval and allocation evidence.
            var start=new DateTimeOffset(
                2026,10,26,9,16,0,TimeSpan.FromHours(-4));

            var end=start.AddMinutes(6);

            await Q2BRegisterRevenueEvidence(
                admin,store,correctedId+"-INTERVAL",
                "interval",new { start,end },correctedId);

            await Q2BRegisterRevenueEvidence(
                admin,store,correctedId+"-ALLOCATION",
                "allocation",
                new { numerator=1,denominator=1 },
                correctedId);

            Check(await Scalar(admin,
                """
                SELECT count(*)=1
                FROM event previous
                JOIN event successor
                  ON successor.agency_id=previous.agency_id
                 AND successor.case_id=previous.case_id
                 AND successor.prev_event_id=previous.id
                WHERE previous.agency_id='AGY-A'
                  AND previous.case_id=@case
                  AND previous.id=@previous
                  AND successor.id=@corrected
                  AND previous.kind='staffing_call'
                  AND successor.kind=previous.kind
                  AND successor.channel='live_phone'
                  AND successor.start_ts=previous.start_ts
                  AND previous.start_ts=
                    '2026-10-26T09:16:00-04:00'::timestamptz
                  AND previous.end_ts=
                    '2026-10-26T09:23:00-04:00'::timestamptz
                  AND successor.end_ts=
                    '2026-10-26T09:22:00-04:00'::timestamptz
                """,
                ("case",Q2BRevenueCase),
                ("previous",previousId),
                ("corrected",correctedId)) is true,
                "Exact signed correction interval not retained.");

            Check(await Scalar(admin,
                """
                SELECT sum(extract(epoch FROM
                    (end_ts-start_ts))/60)=11
                FROM event
                WHERE agency_id='AGY-A'
                  AND case_id=@case
                  AND id IN (@e03,@e04,@e05)
                """,
                ("case",Q2BRevenueCase),
                ("e03",prefix+"-E03"),
                ("e04",prefix+"-E04"),
                ("e05",prefix+"-E05")) is true,
                "Eleven excluded recorded minutes not preserved.");
        }

        await Q2BRevenueSql(
            admin,
            $"""
            INSERT INTO assignment
                (agency_id,id,case_id,agency_user_id,
                 role,scope,"start",approver_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','{prefix}-BROWSER-BILLING-ASSIGN',
                 '{prefix}-CASE',@actor,'biller','billing',
                 clock_timestamp(),'{prefix}-REVIEWER',
                 'SYNTHETIC-TEST',clock_timestamp())
            """,
            ("actor",browserActor));

        Check(await True(admin,
            $"""
            SELECT count(*)=0
            FROM revenue_line
            WHERE previous_line_id='{prefix}-ORIGINAL'
            """),
            "Q2B correction already exists.");

        var before = await Count(
            admin,"SELECT count(*) FROM revenue_line");

        var paymentsBefore = await Count(
            admin,"SELECT count(*) FROM revenue_payment");

        var unitsBefore = await Count(
            admin,"SELECT count(*) FROM revenue_unit_consumption");

        // No repository correction operation above or below.
        // The only permitted creation is the actual browser UI.
        await VerifyM5BrowserJourneyAsync(
            exactDuration
                ? "billing-duration-correction"
                : "billing-correction",
            origin,
            "m5-queue-biller",
            loginPassword,
            secret);

        Check(
            await Count(admin,
                "SELECT count(*) FROM revenue_line")==before+1,
            "Browser did not create exactly one correction.");

        Check(await True(admin,
            $"""
            SELECT count(*)=1
            FROM revenue_line
            WHERE agency_id='AGY-A'
              AND previous_line_id='{prefix}-ORIGINAL'
              AND created_by='M5-QUEUE-BILLER'
            """),
            "Browser correction actor or lineage incorrect.");

        var correctionLineId = await Scalar(admin,
            $"""
            SELECT id FROM revenue_line
            WHERE agency_id='AGY-A'
              AND previous_line_id='{prefix}-ORIGINAL'
            """) as string;

        Check(
            correctionLineId is not null &&
            correctionLineId.StartsWith("correction-",StringComparison.Ordinal),
            "Browser-generated correction identity missing.");

        // Independently reconstruct both financial records.
        repository = new ScopedRevenueRepository(
            Connection("eisc_m2_probe",password),Agency);

        var original = await repository.ReadAsync(
            identity,Q2BRevenueCase,Q2BRevenueService,
            originalId);

        var corrected = await repository.ReadAsync(
            identity,Q2BRevenueCase,Q2BRevenueService,correctionLineId!);

        Check(
            original.Revision==reconciled.Line.Revision &&
            original.State=="Reconciled" &&
            original.SubmittedAmount==38.18m &&
            original.PaidAmount==38.18m &&
            original.PaymentCount==1 &&
            original.CountedMinutes==16m &&
            original.Units==2,
            "Browser correction changed original paid record.");

        Check(
            corrected.PreviousLineId==originalId &&
            corrected.State=="CorrectionReview" &&
            corrected.CountedMinutes==
                (exactDuration ? 15m : 9m) &&
            corrected.Units==1 &&
            corrected.CorrectedAmount==19.09m &&
            corrected.OriginalPaidAmount==38.18m &&
            corrected.PaidDifference==19.09m &&
            corrected.PaidAmount==0m &&
            corrected.PaymentCount==0 &&
            corrected.SubmissionId is null,
            "Browser correction financial invariants failed.");

        Check(
            await Count(admin,
                "SELECT count(*) FROM revenue_payment")
                    ==paymentsBefore &&
            await Count(admin,
                "SELECT count(*) FROM revenue_unit_consumption")
                    ==unitsBefore,
            "Correction created payment or authorization consumption.");

        Check(await True(admin,
            """
            SELECT count(*)=1
            FROM revenue_line
            WHERE id='M3-CORRECTION'
              AND previous_line_id='M3-ORIGINAL'
            """),
            "Original M3 correction lineage changed.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Browser financial correction audit chain invalid.");

        Console.WriteLine(exactDuration
            ? "M5_BROWSER_EXACT_DURATION_CORRECTION_PERSISTED_PASS"
            : "M5_BROWSER_FINANCIAL_CORRECTION_PERSISTED_PASS");
    }
    }
}
