using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string RevenueCase = "M3-CASE";
    private const string RevenueService = "M3-SERVICE";
    private const string RevenueActor = "M3-BILLER";
    private const string RevenueReviewer = "M3-REVIEWER";
    private const string RevenueCoordinator = "M3-COORD";
    private const string RevenueLineId = "M3-ORIGINAL";

    private static async Task RevenueSql(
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

    private static async Task<DateTimeOffset> RevenueNow(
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

    private static async Task RegisterRevenueBlob(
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

        await RevenueSql(
            admin,
            """
            INSERT INTO blob
                (agency_id,id,bucket,hash,length_bytes,
                 content_type,created_by,created_at)
            VALUES
                ('AGY-A',@id,@bucket,@hash,@length,
                 'application/json','M3-REVIEWER',
                 clock_timestamp())
            """,
            ("id", blobId),
            ("bucket", address.Bucket),
            ("hash", address.Sha256),
            ("length", address.LengthBytes));
    }

    private static async Task RegisterRevenueEvidence(
        NpgsqlConnection admin,
        LocalBlobStore store,
        string id,
        string kind,
        object payload,
        string? eventId = null)
    {
        var blobId = id + "-BLOB";

        await RegisterRevenueBlob(
            admin, store, blobId, payload);

        await RevenueSql(
            admin,
            """
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            VALUES
                ('AGY-A',@id,'M3-CASE','M3-SERVICE',
                 NULLIF(@event,''),
                 @blob,@kind,CAST(@payload AS jsonb),
                 clock_timestamp(),clock_timestamp(),
                 'M3-REVIEWER')
            """,
            ("id", id),
            ("event", eventId ?? ""),
            ("blob", blobId),
            ("kind", kind),
            ("payload", JsonSerializer.Serialize(payload)));
    }

    private static async Task PrepareRevenueCase(
        NpgsqlConnection admin)
    {
        // Separate fictional case and worker, so the original
        // DEMO-001 paid history and author intervals are untouched.
        await RevenueSql(
            admin,
            """
            INSERT INTO person
                (agency_id,id,kind,verified_identity,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-CHILD','child',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','M3-BILLER-PERSON','staff',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','M3-REVIEWER-PERSON','staff',true,
                 'TEST','2026-09-01T00:00:00Z'),
                ('AGY-A','M3-COORD-PERSON','staff',true,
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
                    ('M3-BILLER','M3-BILLER-PERSON','biller'),
                    ('M3-REVIEWER','M3-REVIEWER-PERSON','supervisor'),
                    ('M3-COORD','M3-COORD-PERSON','coordinator')
            ) AS actor(id,person_id,role);

            INSERT INTO "case"
                (agency_id,id,child_id,referral_date,
                 assigned_coordinator_id,status,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-CASE','M3-CHILD',
                 '2026-09-01','M3-COORD','open',
                 'TEST','2026-09-01T00:00:00Z');

            INSERT INTO assignment
                (agency_id,id,case_id,agency_user_id,
                 role,scope,"start",approver_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-ASGN-BILLER','M3-CASE',
                 'M3-BILLER','biller','billing',
                 '2026-09-01T00:00:00Z',
                 'M3-REVIEWER','TEST',
                 '2026-09-01T00:00:00Z'),
                ('AGY-A','M3-ASGN-COORD','M3-CASE',
                 'M3-COORD','coordinator','events',
                 '2026-09-01T00:00:00Z',
                 'M3-REVIEWER','TEST',
                 '2026-09-01T00:00:00Z');

            INSERT INTO plan
                (agency_id,id,case_id,version,signed_at,
                 effective_from,document_blob_id,
                 created_by,created_at)
            VALUES
                ('AGY-A','M3-PLAN','M3-CASE',1,
                 '2026-10-12T12:00:00Z','2026-10-12',
                 'BLOB-PLAN','TEST','2026-10-12T12:00:00Z');

            INSERT INTO service
                (agency_id,id,case_id,plan_id,plan_version,
                 discipline,frequency,duration_minutes,
                 mode,location,status,created_by,created_at)
            VALUES
                ('AGY-A','M3-SERVICE','M3-CASE','M3-PLAN',1,
                 'service_coordination','as authorized',15,
                 'coordination','agency','in_progress',
                 'TEST','2026-10-12T12:00:00Z');

            INSERT INTO "authorization"
                (agency_id,id,service_id,start_date,end_date,
                 balance_units,version,created_by,created_at)
            VALUES
                ('AGY-A','M3-AUTH','M3-SERVICE',
                 '2026-10-12','2027-01-31',2,1,
                 'TEST','2026-10-12T12:00:00Z');

            UPDATE service
            SET authorization_id = 'M3-AUTH',
                authorization_version = 1
            WHERE id = 'M3-SERVICE';

            INSERT INTO event
                (agency_id,id,case_id,kind,author_id,
                 participant_id,channel,start_ts,end_ts,
                 confirmed_facts,source_blob_id,
                 bt_effective_at,st_known_at,
                 created_by,created_at)
            SELECT
                agency_id,'M3-' || id,'M3-CASE',
                kind,'M3-COORD',participant_id,channel,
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
                ('AGY-A','M3-BALANCE-E01','M3-CASE',
                 'service_coordination','M3-COORD',
                 'live_phone',
                 '2026-10-27T13:00:00Z',
                 '2026-10-27T13:09:00Z','[]',
                 '2026-10-27T13:00:00Z',
                 '2026-10-27T13:10:00Z',
                 'TEST','2026-10-27T13:10:00Z');
            """);
    }

    private static RevenueCommand RevenueCreate(
        string id,
        DateOnly day,
        string key) =>
        new(
            RevenueCase,
            RevenueService,
            id,
            "create",
            0,
            key,
            day,
            "SYNTHETIC-SC-BILLING",
            1,
            "SYNTHETIC-RATE-V1",
            1);

    private static RevenueCommand RevenueNext(
        RevenueView line,
        string operation,
        string key,
        string? evidence = null,
        string? approval = null,
        string? newLine = null) =>
        new(
            RevenueCase,
            RevenueService,
            line.LineId,
            operation,
            line.Revision,
            key,
            EvidenceId: evidence,
            ApprovalId: approval,
            NewLineId: newLine);

    private static async Task VerifyRevenueAsync(
        NpgsqlConnection admin,
        string password,
        Func<RevenueCommand,Task<RevenueResult>>? browserCorrection = null,
        string? browserActor = null)
    {
        await PrepareRevenueCase(admin);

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

        var root = fixture.RootElement;
        var t04 = root.GetProperty("m3_scenarios")
            .GetProperty("T04");

        foreach (var v in t04.GetProperty("verification")
            .EnumerateArray())
        {
            var id = "M3-" +
                v.GetProperty("event_id").GetString();

            await RegisterRevenueEvidence(
                admin,
                store,
                id + "-INTERVAL",
                "interval",
                new
                {
                    start = v.GetProperty("start")
                        .GetDateTimeOffset(),
                    end = v.GetProperty("end")
                        .GetDateTimeOffset()
                },
                id);
        }

        foreach (var a in t04.GetProperty("allocations")
            .EnumerateArray())
        {
            var id = "M3-" +
                a.GetProperty("event_id").GetString();

            await RegisterRevenueEvidence(
                admin,
                store,
                id + "-ALLOCATION",
                "allocation",
                new
                {
                    numerator = a.GetProperty("numerator")
                        .GetInt32(),
                    denominator = a.GetProperty("denominator")
                        .GetInt32()
                },
                id);
        }

        var connection = Connection(
            "eisc_m2_probe", password);

        var repository = new ScopedRevenueRepository(
            connection, Agency);

        var identity = new RepositoryIdentity(
            Agency, RevenueActor, "billing");

        var day = new DateOnly(2026, 10, 26);

        var create = RevenueCreate(
            RevenueLineId, day, "M3-CREATE-KEY");

        await Reject<UnauthorizedAccessException>(
            () => repository.ExecuteAsync(
                identity with { ActorId = RevenueCoordinator },
                create));

        await Reject<UnauthorizedAccessException>(
            () => repository.ExecuteAsync(
                identity with { Purpose = "coordination" },
                create));

        await Reject<UnauthorizedAccessException>(
            () => repository.ExecuteAsync(
                identity with { AgencyId = "BOGUS" },
                create));

        await Reject<UnauthorizedAccessException>(
            () => repository.ExecuteAsync(
                identity,
                create with
                {
                    CaseId = "DEMO-001",
                    ServiceId = "SVC-SC-001"
                }));

        var calculated = await CreateRevenueThroughApiAsync(
            admin, password, create);

        var expected04 = root
            .GetProperty("expected_results")
            .GetProperty("T04");

        Check(
            calculated.Line.TraceCount ==
                expected04.GetProperty("events_counted")
                    .GetInt32() &&
            calculated.Line.CountedMinutes == 16m &&
            calculated.Line.Units == 2 &&
            calculated.Line.Amount == 38.18m,
            "Persisted T04 calculation did not reproduce fixture.");

        var createReplay = await repository.ExecuteAsync(
            identity, create);

        Check(
            createReplay.Replayed &&
            createReplay.Line.Revision == 1,
            "Creation receipt did not replay.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-ELIGIBILITY",
            "eligibility",
            new
            {
                lineId = RevenueLineId,
                day,
                authorizationVersion = 1,
                eventIds = new[] { "M3-E01", "M3-E02" },
                approved = true,
                credentialsVerified = true,
                duplicateClear = true,
                timingClear = true
            });

        // The four separate checks that release needs.
        foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
            await RegisterRevenueEvidence(admin, store, $"M3-CHECK-{check}", "release_check", new
            {
                lineId = RevenueLineId, day, authorizationVersion = 1,
                eventIds = new[] { "M3-E01", "M3-E02" }, check, result = "passed"
            });

        var validated = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                calculated.Line,
                "validate",
                "M3-VALIDATE",
                "M3-ELIGIBILITY"));

        Check(validated.Line.State == "Validated",
            "Persisted validation failed.");

        // Qualify manual hold and subsequent authorized release
        // through real HTTPS and MAF, using the existing line.
        var manualHold = await ExecuteRevenueThroughApiAsync(
            admin,
            password,
            RevenueNext(
                validated.Line,
                "hold",
                "M4-MANUAL-HOLD") with
            {
                Reason = "synthetic_manual_review"
            });

        Check(
            manualHold.Line.State == "Held" &&
            manualHold.Line.HoldReasons.Contains(
                "synthetic_manual_review"),
            "HTTP hold did not retain the review reason.");

        var released = await ExecuteRevenueThroughApiAsync(
            admin,
            password,
            RevenueNext(
                manualHold.Line,
                "release",
                "M3-RELEASE",
                "M3-ELIGIBILITY"));

        Check(released.Line.State == "Released",
            "Persisted release failed.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-SUBMISSION-APPROVAL",
            "submission",
            new
            {
                lineId = RevenueLineId,
                submissionId = "M3-SUBMISSION",
                authorizationVersion = 1,
                units = 2,
                amount = 38.18m,
                approved = true
            });

        var submit = RevenueNext(
            released.Line,
            "submit",
            "M3-SUBMIT-KEY",
            "M3-ELIGIBILITY",
            "M3-SUBMISSION-APPROVAL");

        // The HTTP helper exercises three concurrent requests
        // and verifies byte-stable responses and a single
        // committed authorization consumption.
        var submitted = await ExecuteRevenueThroughApiAsync(
            admin, password, submit);

        // Retain the established internal repository replay
        // behavior after the HTTP operation has committed.
        var submissions = await Task.WhenAll(
            repository.ExecuteAsync(identity, submit),
            repository.ExecuteAsync(identity, submit));

        Check(
            submissions.All(r =>
                r.Replayed &&
                r.Line.Revision == submitted.Line.Revision &&
                r.Line.SubmissionId ==
                    submitted.Line.SubmissionId),
            "Concurrent repository submission replay was not atomic.");

        Check(
            submitted.Line.State == "Submitted" &&
            submitted.Line.SubmittedAmount == 38.18m &&
            submitted.Line.RemainingUnits == 0,
            "Persisted submission amount or balance is wrong.");

        Check(await True(admin,
            """
            SELECT count(*) = 1 AND sum(units) = 2
            FROM revenue_unit_consumption
            WHERE line_id = 'M3-ORIGINAL'
            """),
            "Submission produced incorrect unit consumption.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-PAYMENT-EVIDENCE",
            "payment",
            new
            {
                lineId = RevenueLineId,
                submissionId = "M3-SUBMISSION",
                remittanceId = "M3-REMITTANCE",
                amount = 38.18m,
                verified = true
            });

        var payment = RevenueNext(
            submitted.Line,
            "post_payment",
            "M3-PAYMENT-KEY",
            "M3-PAYMENT-EVIDENCE");

        var postings = await Task.WhenAll(
            repository.ExecuteAsync(identity, payment),
            repository.ExecuteAsync(identity, payment));

        Check(
            postings.Count(r => r.Outcome == "Applied") == 1 &&
            postings.Count(r => r.Replayed) == 1,
            "Concurrent remittance replay was not atomic.");

        var paid = postings.Single(
            r => r.Outcome == "Applied");

        Check(
            paid.Line.PaidAmount == 38.18m &&
            paid.Line.PaymentCount == 1,
            "Payment was not recorded exactly once.");

        // Restart the repository and re-read immutable revisions.
        repository = new ScopedRevenueRepository(
            connection, Agency);

        var persistedReplay =
            await repository.ExecuteAsync(identity, payment);

        Check(
            persistedReplay.Replayed &&
            persistedReplay.Line.PaidAmount == 38.18m &&
            persistedReplay.Line.PaymentCount == 1,
            "Durable payment receipt did not survive restart.");

        var otherKey = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                paid.Line,
                "post_payment",
                "M3-SECOND-PAYMENT-KEY",
                "M3-PAYMENT-EVIDENCE"));

        Check(
            otherKey.Outcome == "Replay" &&
            otherKey.Line.PaymentCount == 1,
            "Remittance replay with a different key reposted.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-CONFLICTING-PAYMENT",
            "payment",
            new
            {
                lineId = RevenueLineId,
                submissionId = "M3-SUBMISSION",
                remittanceId = "M3-REMITTANCE",
                amount = 19.09m,
                verified = true
            });

        var conflict = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                paid.Line,
                "post_payment",
                "M3-CONFLICT-KEY",
                "M3-CONFLICTING-PAYMENT"));

        Check(
            conflict.Outcome == "ReviewRequired" &&
            conflict.Line.PaidAmount == 38.18m &&
            conflict.Line.PaymentCount == 1,
            "Conflicting remittance changed financial history.");

        var keyConflict = await repository.ExecuteAsync(
            identity,
            payment with
            {
                EvidenceId = "M3-CONFLICTING-PAYMENT"
            });

        Check(
            keyConflict.Outcome == "ReviewRequired" &&
            keyConflict.Line.PaidAmount == 38.18m,
            "Conflicting request identity was accepted.");

        Check(await True(admin,
            """
            SELECT count(*) = 1 AND sum(amount) = 38.18
            FROM revenue_payment
            WHERE line_id = 'M3-ORIGINAL'
            """),
            "Durable ledger contains duplicate payments.");

        var reconciled = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                paid.Line,
                "reconcile",
                "M3-RECONCILE"));

        Check(
            reconciled.Line.State == "Reconciled",
            "Persisted reconciliation failed.");

        // Signed correction is a separate, privileged synthetic
        // evidence-ingestion operation. The runtime biller cannot
        // fabricate this record or its corresponding source blob.
        var t06 = root.GetProperty("m3_scenarios")
            .GetProperty("T06");

        var previousId = "M3-" +
            t06.GetProperty("previous_event_id").GetString();

        var correctedId = "M3-" +
            t06.GetProperty("corrected_event_id").GetString();

        var correctedKind = t06
            .GetProperty("corrected_kind")
            .GetString()!;

        var correctionId = "M3-SIGNED-CORRECTION";

        var signedAt = await RevenueNow(admin);

        var correctionPayload = new
        {
            lineId = RevenueLineId,
            previousEventId = previousId,
            correctedEventId = correctedId,
            correctedKind,
            signerId = t06.GetProperty("signer_id")
                .GetString(),
            signatureVerified = t06
                .GetProperty("signature_verified")
                .GetBoolean(),
            signerAuthorized = t06
                .GetProperty("signer_authorized")
                .GetBoolean(),
            signedAt
        };

        await RegisterRevenueBlob(
            admin,
            store,
            correctionId,
            correctionPayload);

        await RevenueSql(
            admin,
            """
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
                    e.start_ts,e.end_ts,e.confirmed_facts,@blob,
                    e.bt_effective_at,known.at,e.id,
                    'M3-REVIEWER',known.at
                FROM event e CROSS JOIN known
                WHERE e.id = @previous
                  AND e.case_id = 'M3-CASE'
                RETURNING id,st_known_at
            )
            INSERT INTO revenue_evidence
                (agency_id,id,case_id,service_id,event_id,
                 source_blob_id,kind,payload,
                 effective_at,created_at,created_by)
            SELECT
                'AGY-A',@blob,'M3-CASE','M3-SERVICE',
                id,@blob,'correction',CAST(@payload AS jsonb),
                @signed,st_known_at,'M3-REVIEWER'
            FROM corrected
            """,
            ("corrected", correctedId),
            ("previous", previousId),
            ("kind", correctedKind),
            ("blob", correctionId),
            ("signed", signedAt),
            ("payload",
                JsonSerializer.Serialize(correctionPayload)));

        var correct = RevenueNext(
            reconciled.Line,
            "correct",
            "M3-CORRECT-KEY",
            correctionId,
            newLine: "M3-CORRECTION");

        var correction = browserCorrection is null
            ? await ExecuteRevenueThroughApiAsync(admin,password,correct)
            : await browserCorrection(correct);

        Check(
            correction.Line.State == "CorrectionReview" &&
            correction.Line.PreviousLineId == RevenueLineId &&
            correction.Line.CountedMinutes == 9m &&
            correction.Line.Units == 1 &&
            correction.Line.CorrectedAmount == 19.09m &&
            correction.Line.CorrectionDifference == 19.09m &&
            correction.Line.OriginalPaidAmount == 38.18m &&
            correction.Line.PaidDifference == 19.09m &&
            correction.Line.PaidAmount == 0m &&
            correction.Line.PaymentCount == 0 &&
            correction.Line.SubmissionId is null,
            "T06 correction review invariant failed.");

        var correctionReplay =
            await repository.ExecuteAsync(
                browserCorrection is null
                    ? identity
                    : identity with {
                        ActorId = browserActor ??
                            throw new InvalidOperationException("Browser actor required.")
                    },
                correct);

        Check(
            correctionReplay.Replayed &&
            correctionReplay.Line.LineId == "M3-CORRECTION",
            "Correction request did not replay.");

        repository = new ScopedRevenueRepository(
            connection, Agency);

        var original = await repository.ReadAsync(
            identity,
            RevenueCase,
            RevenueService,
            RevenueLineId);

        var persistedCorrection =
            await repository.ReadAsync(
                identity,
                RevenueCase,
                RevenueService,
                "M3-CORRECTION");

        var initial = await repository.ReadAsync(
            identity,
            RevenueCase,
            RevenueService,
            RevenueLineId,
            revision: 1);

        Check(
            original.State == "Reconciled" &&
            original.PaidAmount == 38.18m &&
            original.SubmittedAmount == 38.18m &&
            initial.CountedMinutes == 16m &&
            initial.Amount == 38.18m &&
            initial.PaidAmount == 0m &&
            persistedCorrection.PaidDifference == 19.09m,
            "T06 historical reconstruction changed original state.");

        await Reject<InvalidOperationException>(
            () => repository.ExecuteAsync(
                identity,
                RevenueNext(
                    original,
                    "refresh",
                    "M3-FORBIDDEN-REFRESH")));

        await Reject<InvalidOperationException>(
            () => repository.ExecuteAsync(
                identity,
                RevenueNext(
                    persistedCorrection,
                    "release",
                    "M3-FORBIDDEN-CORRECTION-RELEASE")));

        Check(await True(admin,
            """
            SELECT count(*) = 0
            FROM revenue_unit_consumption
            WHERE line_id = 'M3-CORRECTION'
            """),
            "Correction consumed additional authorization units.");

        Check(await True(admin,
            """
            SELECT paid_amount = 38.18
            FROM billing_line
            WHERE id = 'L01'
            """),
            "Original M2 paid fixture changed.");

        Console.WriteLine(
            "T06_PERSISTED_ACCEPTANCE_PASS");

        // A second original day begins without evidence.
        var second = await repository.ExecuteAsync(
            identity,
            RevenueCreate(
                "M3-BALANCE-LINE",
                new DateOnly(2026, 10, 27),
                "M3-BALANCE-CREATE"));

        Check(second.Line.Amount is null,
            "Unverified interval became billable.");

        var held = await repository.ExecuteAsync(
            identity,
            RevenueNext(
                second.Line,
                "validate",
                "M3-BALANCE-FIRST-VALIDATE"));

        Check(held.Line.State == "Held",
            "Missing evidence did not hold the revenue line.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-BALANCE-INTERVAL",
            "interval",
            new
            {
                start = DateTimeOffset.Parse(
                    "2026-10-27T13:00:00Z"),
                end = DateTimeOffset.Parse(
                    "2026-10-27T13:09:00Z")
            },
            "M3-BALANCE-E01");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-BALANCE-ALLOCATION",
            "allocation",
            new { numerator = 1, denominator = 1 },
            "M3-BALANCE-E01");

        var refreshed = await ExecuteRevenueThroughApiAsync(
            admin,
            password,
            RevenueNext(
                held.Line,
                "refresh",
                "M3-BALANCE-REFRESH") with
            {
                ServiceDate = new DateOnly(2026, 10, 27),
                PolicyId = "SYNTHETIC-SC-BILLING",
                PolicyVersion = 1,
                RateId = "SYNTHETIC-RATE-V1",
                RateVersion = 1
            });

        Check(
            refreshed.Line.State == "Calculated" &&
            refreshed.Line.Amount == 19.09m &&
            refreshed.Line.Revision == 3,
            "Pre-submission recalculation failed.");

        await RegisterRevenueEvidence(
            admin,
            store,
            "M3-BALANCE-ELIGIBILITY",
            "eligibility",
            new
            {
                lineId = "M3-BALANCE-LINE",
                day = new DateOnly(2026, 10, 27),
                authorizationVersion = 1,
                eventIds = new[] { "M3-BALANCE-E01" },
                approved = true,
                credentialsVerified = true,
                duplicateClear = true,
                timingClear = true
            });

        foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
            await RegisterRevenueEvidence(admin, store, $"M3-BALANCE-CHECK-{check}", "release_check", new
            {
                lineId = "M3-BALANCE-LINE", day = new DateOnly(2026, 10, 27), authorizationVersion = 1,
                eventIds = new[] { "M3-BALANCE-E01" }, check, result = "passed"
            });

        var insufficient =
            await repository.ExecuteAsync(
                identity,
                RevenueNext(
                    refreshed.Line,
                    "validate",
                    "M3-BALANCE-VALIDATE",
                    "M3-BALANCE-ELIGIBILITY"));

        Check(
            insufficient.Line.State == "Held" &&
            insufficient.Line.HoldReasons.Contains(
                "authorization_balance_insufficient"),
            "Persisted authorization balance was ignored.");

        var earlierHold = await repository.ReadAsync(
            identity,
            RevenueCase,
            RevenueService,
            "M3-BALANCE-LINE",
            revision: 2);

        Check(
            earlierHold.State == "Held" &&
            earlierHold.Amount is null,
            "Recalculation overwrote the earlier held revision.");

        Check(await True(admin,
            """
            SELECT balance_units = 2
            FROM "authorization"
            WHERE id = 'M3-AUTH' AND version = 1
            """),
            "Historical authorization capacity was mutated.");

        // Actual event retransmission through M2's repository.
        var events = new ScopedEventRepository(
            connection, Agency);

        var coordinator = new RepositoryIdentity(
            Agency, RevenueCoordinator, "coordination");

        var append = new AppendEventRequest(
            RevenueCase,
            "service_coordination",
            null,
            "live_phone",
            DateTimeOffset.Parse(
                "2026-10-29T13:00:00Z"),
            DateTimeOffset.Parse(
                "2026-10-29T13:09:00Z"),
            new[]
            {
                new ConfirmedFact(
                    "M3-F1",
                    "Synthetic retransmission test",
                    "coordinator")
            },
            null,
            DateTimeOffset.Parse(
                "2026-10-29T13:00:00Z"),
            null);

        var eventCount = await Count(
            admin,
            "SELECT count(*) FROM event WHERE case_id = 'M3-CASE'");

        var firstEvent = await events.AppendAsync(
            coordinator,
            append,
            "M3-EVENT-KEY",
            "new");

        var repeatedEvent = await events.AppendAsync(
            coordinator,
            append,
            "M3-EVENT-KEY",
            "new");

        Check(
            !firstEvent.Replayed &&
            repeatedEvent.Replayed &&
            firstEvent.Event.Id == repeatedEvent.Event.Id,
            "T09 event receipt did not replay.");

        await Reject<InvalidOperationException>(
            () => events.AppendAsync(
                coordinator,
                append with
                {
                    Facts = new[]
                    {
                        new ConfirmedFact(
                            "M3-F1",
                            "Conflicting retransmission",
                            "coordinator")
                    }
                },
                "M3-EVENT-KEY",
                "new"));

        Check(
            await Count(
                admin,
                "SELECT count(*) FROM event WHERE case_id = 'M3-CASE'")
                    == eventCount + 1,
            "T09 event retransmission created duplicate history.");

        Check(await True(admin,
            """
            SELECT count(*) = 1 AND sum(amount) = 38.18
            FROM revenue_payment
            WHERE line_id = 'M3-ORIGINAL'
            """),
            "T09 expected exactly one payment posting.");

        Check(await True(admin,
            """
            SELECT EXISTS (
                SELECT 1 FROM audit_event
                WHERE action = 'post_payment:ReviewRequired'
                  AND target_id = 'M3-ORIGINAL'
            ) AND EXISTS (
                SELECT 1 FROM audit_event
                WHERE action = 'revenue_request_conflict'
                  AND target_id = 'M3-ORIGINAL'
            )
            """),
            "Conflicting financial requests were not audited.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Revenue operations broke the audit chain.");

        Console.WriteLine(
            "T09_PERSISTED_ACCEPTANCE_PASS");

        Console.WriteLine(
            "M3_AUTHORIZATION_BALANCE_PASS");

        Console.WriteLine(
            "M3_REVENUE_REPOSITORY_PASS");
    }
}
