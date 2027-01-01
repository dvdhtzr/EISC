using System.Globalization;
using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyCompletionActionsAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        async Task RegisterCompletion(
            string caseId,
            string evidenceId,
            string eventId,
            string kind,
            string eventKind,
            string? serviceId,
            DateTimeOffset effective,
            ConfirmedFact[] facts,
            bool visit = false)
        {
            var blobId = evidenceId + "-BLOB";

            await RegisterRevenueBlob(
                admin, store, blobId,
                new
                {
                    synthetic = true,
                    caseId,
                    evidenceId,
                    eventId,
                    kind,
                    serviceId,
                    facts
                });

            var json = JsonSerializer.Serialize(
                facts,
                new JsonSerializerOptions(
                    JsonSerializerDefaults.Web));

            await RevenueSql(admin, """
                INSERT INTO event (
                    agency_id,id,case_id,kind,
                    author_id,channel,
                    start_ts,end_ts,confirmed_facts,
                    source_blob_id,
                    bt_effective_at,st_known_at,
                    created_by,created_at)
                VALUES (
                    'AGY-A',@event,@case,@kind,
                    'M3-REVIEWER','written',
                    CASE WHEN @visit
                         THEN @effective
                         ELSE NULL END,
                    CASE WHEN @visit
                         THEN @effective +
                              interval '30 minutes'
                         ELSE NULL END,
                    CAST(@facts AS jsonb),@blob,
                    @effective,clock_timestamp(),
                    'M3-REVIEWER',clock_timestamp())
                """,
                ("event", eventId),
                ("case", caseId),
                ("kind", eventKind),
                ("visit", visit),
                ("effective", effective),
                ("facts", json),
                ("blob", blobId));

            await RevenueSql(admin, """
                INSERT INTO case_stage_evidence (
                    agency_id,id,case_id,kind,
                    blob_id,event_id,service_id,
                    reviewer_id,created_by,created_at)
                VALUES (
                    'AGY-A',@id,@case,@kind,
                    @blob,@event,NULLIF(@service,''),
                    'M3-REVIEWER','M3-REVIEWER',
                    clock_timestamp())
                """,
                ("id", evidenceId),
                ("case", caseId),
                ("kind", kind),
                ("blob", blobId),
                ("event", eventId),
                ("service", serviceId ?? ""));
        }

        async Task<JsonElement> Apply(
            string caseId,
            CompletionBody body,
            string key,
            string expectedState)
        {
            var path =
                $"/cases/{caseId}/workflow/completion";

            var before = await Count(admin,
                "SELECT count(*) FROM case_completion_action");

            var probes = new[]
            {
                (
                    Response: await ApiPostAsync(
                        anonymous, path, body, key, "0"),
                    Status: 401
                ),
                (
                    Response: await ApiPostAsync(
                        biller, path, body, key, "0"),
                    Status: 403
                ),
                (
                    Response: await ApiPostAsync(
                        coordinator, path, body, null, "0"),
                    Status: 400
                ),
                (
                    Response: await ApiPostAsync(
                        coordinator, path, body, key, null),
                    Status: 428
                ),
                (
                    Response: await ApiPostAsync(
                        coordinator, path, body, key, "1"),
                    Status: 409
                )
            };

            foreach (var probe in probes)
                Check(
                    (int)probe.Response.Status == probe.Status,
                    $"Expected {probe.Status}: " +
                    $"{(int)probe.Response.Status}: " +
                    probe.Response.Body);

            var responses = await Task.WhenAll(
                Enumerable.Range(0, 4)
                    .Select(_ => ApiPostAsync(
                        coordinator, path, body, key, "0")));

            Check(
                responses.All(r => r.Status == HttpStatusCode.OK),
                "Completion failed: " +
                string.Join(" | ", responses.Select(
                    r => $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal).Count() == 1,
                "Completion replay changed response.");

            Check(
                await Count(admin,
                    "SELECT count(*) FROM case_completion_action")
                    == before + 1,
                "Completion duplicated receipt.");

            var duplicate = await ApiPostAsync(
                coordinator, path, body, key + "-OTHER", "0");

            Check(
                duplicate.Status == HttpStatusCode.Conflict,
                "Duplicate completion accepted.");

            using var result = JsonDocument.Parse(
                responses[0].Body);

            Check(
                result.RootElement.GetProperty("state")
                    .GetString() == expectedState,
                "Unexpected completion state.");

            return result.RootElement.Clone();
        }

        // Part 1: historical linkage must retain v1 after
        // the independently approved v2 has been registered.
        await RegisterCompletion(
            "DEMO-001",
            "M4-PRIOR-VISIT-EVIDENCE",
            "M4-PRIOR-VISIT",
            "verified_prior_visit",
            "therapy_visit",
            "SVC-SPCH-001",
            new DateTimeOffset(
                2026, 10, 20, 14, 0, 0, TimeSpan.Zero),
            [
                new ConfirmedFact(
                    "service:SVC-SPCH-001",
                    "Synthetic historical therapy visit.",
                    "reviewer"),
                new ConfirmedFact(
                    "plan:IFSP-001:1",
                    "Original plan version.",
                    "reviewer"),
                new ConfirmedFact(
                    "authorization:AUTH-SPCH-001:1",
                    "Original authorization version.",
                    "reviewer")
            ],
            visit: true);

        var linked = await Apply(
            "DEMO-001",
            new CompletionBody(
                "link_prior_visit",
                "M4-PRIOR-VISIT-EVIDENCE"),
            "M4-LINK-PRIOR-VISIT",
            "prior_visit_linked");

        Check(
            linked.GetProperty("planVersion")
                .GetInt32() == 1 &&
            linked.GetProperty("authorizationVersion")
                .GetInt32() == 1 &&
            linked.GetProperty("businessDate")
                .GetString() == "2026-10-20",
            "Historical visit was rebound to newer terms.");

        Console.WriteLine("M4_PRIOR_VISIT_LINK_PASS");

        // Part 2: the existing verified opt-out must
        // still prevent a notification completion.
        var notificationTime = new DateTimeOffset(
            2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

        await RegisterCompletion(
            "DEMO-001",
            "M4-BLOCKED-NOTIFICATION-EVIDENCE",
            "M4-BLOCKED-NOTIFICATION",
            "verified_cpse_notification",
            "cpse_notification_completed",
            null,
            notificationTime,
            [
                new ConfirmedFact(
                    "recipient:cpse",
                    "Synthetic notification evidence.",
                    "reviewer")
            ]);

        var blocked = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/workflow/completion",
            new CompletionBody(
                "record_cpse_notification",
                "M4-BLOCKED-NOTIFICATION-EVIDENCE"),
            "M4-BLOCKED-NOTIFICATION",
            "0");

        Check(
            blocked.Status == HttpStatusCode.Conflict,
            "Written opt-out permitted notification.");

        // Part 3: a distinct fictional transition case,
        // independently provisioned without an opt-out.
        const string handoff = "M4-HANDOFF-CASE";
        const string service = "M4-HANDOFF-SERVICE";

        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,birth_date,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-HANDOFF-CHILD','child',true,
                'Synthetic Transition Child','2024-03-04',
                'TEST',clock_timestamp());

            INSERT INTO "case" (
                agency_id,id,child_id,referral_date,
                assigned_coordinator_id,status,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-HANDOFF-CASE',
                'M4-HANDOFF-CHILD','2026-09-01',
                'OSC-001','open',
                'TEST',clock_timestamp());

            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            SELECT
                agency_id,
                'M4-HANDOFF-' || id,
                'M4-HANDOFF-CASE',
                agency_user_id,
                role,scope,
                clock_timestamp(),
                'M3-REVIEWER',
                'TEST',clock_timestamp()
            FROM assignment
            WHERE case_id = 'DEMO-001'
              AND (
                  agency_user_id = 'OSC-001'
                  OR (
                      agency_user_id = 'M3-REVIEWER'
                      AND scope = 'documents_review'));

            INSERT INTO plan (
                agency_id,id,case_id,version,
                signed_at,effective_from,
                document_blob_id,created_by,created_at)
            VALUES (
                'AGY-A','M4-HANDOFF-PLAN',
                'M4-HANDOFF-CASE',1,
                '2026-10-12T12:00:00Z','2026-10-12',
                'BLOB-PLAN','TEST',clock_timestamp());

            INSERT INTO service (
                agency_id,id,case_id,plan_id,plan_version,
                discipline,frequency,duration_minutes,
                mode,location,status,created_by,created_at)
            VALUES (
                'AGY-A','M4-HANDOFF-SERVICE',
                'M4-HANDOFF-CASE','M4-HANDOFF-PLAN',1,
                'speech','2x weekly',30,
                'home','home','in_progress',
                'TEST',clock_timestamp());
            """);

        var planned = await ApiPostAsync(
            coordinator,
            $"/cases/{handoff}/workflow/actions",
            new ReviewTransitionBody(
                "plan_transition", null, null),
            "M4-HANDOFF-PLAN",
            "0");

        Check(
            planned.Status == HttpStatusCode.OK,
            "Handoff planning failed: " + planned.Body);

        // The parent was given the notice long enough ago for the district to be told.
        await Execute(admin, """
            INSERT INTO transition_notice(agency_id,id,case_id,given_on,method,note,entered_by,created_at)
            SELECT agency_id,md5(id||'notice'),id,current_date-40,'in_person','Synthetic notice before the district is told',assigned_coordinator_id,now()
            FROM "case" WHERE id='M4-HANDOFF-CASE';
            -- The closing reason and the official exit, as the closing page needs them.
            INSERT INTO case_closing_fact(agency_id,id,case_id,kind,occurred_on,source,reason,requested_on,reference,entered_by,created_at)
            SELECT c.agency_id,md5(c.id||k.kind),c.id,k.kind,current_date-1,'Synthetic fixture',CASE WHEN k.kind='reason' THEN 'transition_to_preschool' END,
                CASE WHEN k.kind='reason' THEN current_date END,CASE WHEN k.kind='official_exit' THEN 'STATE-EXIT' END,c.assigned_coordinator_id,now()
            FROM "case" c,(VALUES ('reason'),('official_exit')) k(kind) WHERE c.id='M4-HANDOFF-CASE';
            """);

        await RegisterCompletion(
            handoff,
            "M4-NOTIFICATION-EVIDENCE",
            "M4-NOTIFICATION",
            "verified_cpse_notification",
            "cpse_notification_completed",
            null,
            notificationTime,
            [
                new ConfirmedFact(
                    "recipient:cpse",
                    "Synthetic recorded notification.",
                    "reviewer")
            ]);

        await Apply(
            handoff,
            new CompletionBody(
                "record_cpse_notification",
                "M4-NOTIFICATION-EVIDENCE"),
            "M4-NOTIFICATION",
            "notification_recorded");

        Console.WriteLine("M4_CPSE_NOTIFICATION_PASS");

        await RegisterCompletion(
            handoff,
            "M4-PACKET-EVIDENCE",
            "M4-PACKET",
            "verified_packet_transfer",
            "cpse_packet_transferred",
            service,
            notificationTime,
            [
                new ConfirmedFact(
                    "recipient:cpse",
                    "CPSE recipient.",
                    "reviewer"),
                new ConfirmedFact(
                    "field:transition_summary",
                    "Synthetic summary only.",
                    "reviewer"),
                new ConfirmedFact(
                    "consent:M4-HANDOFF-CONSENT:1",
                    "Exact consent reference.",
                    "reviewer")
            ]);

        var packetBody = new CompletionBody(
            "record_packet_transfer",
            "M4-PACKET-EVIDENCE");

        var noConsent = await ApiPostAsync(
            coordinator,
            $"/cases/{handoff}/workflow/completion",
            packetBody,
            "M4-PACKET-NO-CONSENT",
            "0");

        Check(
            noConsent.Status == HttpStatusCode.Conflict,
            "Packet transfer accepted without consent.");

        // Independently exercise the new database guard against a direct runtime
        // receipt insertion using the actual registered transfer source.
        await using (var transferProbe = new NpgsqlConnection(Connection("eisc_m2_probe",
            RequiredEnvironment("EISC_M2_DB_PASSWORD"))))
        {
            await transferProbe.OpenAsync();
            await Execute(transferProbe,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            try
            {
                await Execute(transferProbe,"""
                    INSERT INTO case_completion_action(agency_id,id,case_id,stream_id,operation,service_id,
                        evidence_id,event_id,actor_id,request_hash,result_json,created_by,created_at)
                    VALUES ('AGY-A',repeat('a',64),'M4-HANDOFF-CASE','packet:M4-HANDOFF-SERVICE',
                        'record_packet_transfer','M4-HANDOFF-SERVICE','M4-PACKET-EVIDENCE','M4-PACKET',
                        'OSC-001',repeat('b',64),'{}','OSC-001',clock_timestamp());
                    """);
                throw new InvalidOperationException("Direct transfer receipt bypassed current authority.");
            }
            catch (PostgresException ex) when (ex.SqlState=="23514" &&
                ex.MessageText=="Current verified decision authority required for transfer") { }
        }
        Console.WriteLine("M5_R34B3A_TRANSFER_AUTHORITY_GUARD_PASS");

        // Register a new synthetic consent using the
        // same evidence schema qualified by the earlier
        // plan/consent checkpoint.
        await RegisterRevenueBlob(
            admin, store,
            "M4-HANDOFF-CONSENT-BLOB",
            new
            {
                synthetic = true,
                caseId = handoff,
                serviceId = service,
                purpose = "cpse_transition",
                recipient = "cpse",
                field = "transition_summary"
            });

        await Execute(admin, """
            INSERT INTO case_document_evidence
            SELECT (
                jsonb_populate_record(
                    NULL::case_document_evidence,
                    to_jsonb(e) ||
                    jsonb_build_object(
                        'id','M4-HANDOFF-CONSENT-EVIDENCE',
                        'case_id','M4-HANDOFF-CASE',
                        'record_id','M4-HANDOFF-CONSENT',
                        'version',1,
                        'record_version',1,
                        'blob_id','M4-HANDOFF-CONSENT-BLOB',
                        'reviewer_id','M3-REVIEWER',
                        'created_by','M3-REVIEWER',
                        'created_at',clock_timestamp(),
                        'payload',jsonb_build_object(
                            'id','M4-HANDOFF-CONSENT',
                            'case_id','M4-HANDOFF-CASE',
                            'service_id','M4-HANDOFF-SERVICE',
                            'purpose','cpse_transition',
                            'recipients',ARRAY['cpse'],
                            'fields',ARRAY['transition_summary'],
                            'channel','written',
                            'signer_id','PRN-001',
                            'signed_at',
                                '2026-11-01T12:00:00+00:00'
                                    ::timestamptz,
                            'revoked_at',NULL,
                            'version',1,
                            'evidence_blob_id',
                                'M4-HANDOFF-CONSENT-BLOB'
                        )
                    )
                )
            ).*
            FROM case_document_evidence e
            WHERE e.case_id = 'DEMO-001'
              AND e.kind = 'consent'
            LIMIT 1;
            """);

        await RegisterRevenueBlob(admin,store,"M4-HANDOFF-AUTHORITY-BLOB",
            new { synthetic = true, caseId = handoff, purpose = "cpse_transition" });
        await Execute(admin,"""
            INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,
                relationship,decision,effective_from,reviewer_id,blob_id,finding)
            VALUES ('AGY-A','M4-HANDOFF-CASE','PRN-001','M4-HANDOFF-SERVICE','cpse_transition',1,
                'parent','authorized','2026-09-01T00:00:00Z','M3-REVIEWER',
                'M4-HANDOFF-AUTHORITY-BLOB','Synthetic independently reviewed authority');
            """);

        var consent = await ApiPostAsync(
            coordinator,
            $"/cases/{handoff}/consents",
            new DocumentEvidenceBody(
                "M4-HANDOFF-CONSENT-EVIDENCE"),
            "M4-HANDOFF-CONSENT",
            "0");

        Check(
            consent.Status == HttpStatusCode.OK,
            "Handoff consent binding failed: " + consent.Body);

        await Apply(
            handoff,
            packetBody,
            "M4-PACKET-TRANSFER",
            "packet_transfer_recorded");

        Console.WriteLine("M4_PACKET_CONSENT_BINDING_PASS");

        // Part 4: closure requires independent approval,
        // resolved transition work and no open tasks.
        await RegisterCompletion(
            handoff,
            "M4-CLOSURE-EVIDENCE",
            "M4-CLOSURE",
            "verified_ei_closure",
            "ei_closure_approved",
            null,
            notificationTime.AddDays(1),
            [
                new ConfirmedFact(
                    "closure_approved",
                    "Synthetic independently approved closure.",
                    "reviewer")
            ]);

        var closureBody = new CompletionBody(
            "close_ei", "M4-CLOSURE-EVIDENCE");

        await Execute(admin, """
            INSERT INTO task (
                agency_id,id,case_id,kind,owner_id,
                due_at,deadline_basis,status,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-HANDOFF-PENDING-TASK',
                'M4-HANDOFF-CASE',
                'transition_family_planning',
                'OSC-001',clock_timestamp(),
                'synthetic','open',
                'TEST',clock_timestamp());
            """);

        var incomplete = await ApiPostAsync(
            coordinator,
            $"/cases/{handoff}/workflow/completion",
            closureBody,
            "M4-CLOSURE-PENDING-TASK",
            "0");

        Check(
            incomplete.Status == HttpStatusCode.Conflict,
            "Unresolved task did not block case closure.");

        // Remove only the disposable negative-control
        // fixture before the positive closure test.
        await Execute(admin, """
            DELETE FROM task
            WHERE id = 'M4-HANDOFF-PENDING-TASK'
              AND case_id = 'M4-HANDOFF-CASE';
            """);

        var beforeClosure = await RevenueNow(admin);

        var payments = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        var authorization = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(a) ORDER BY a.id,a.version
            )::text FROM "authorization" a
            """);

        var closed = await Apply(
            handoff,
            closureBody,
            "M4-CLOSE-EI",
            "closed");

        Check(await True(admin, """
            SELECT status = 'closed'
            FROM "case"
            WHERE id = 'M4-HANDOFF-CASE'
            """),
            "Case status did not close.");

        var afterClosure = await RevenueNow(admin);

        async Task AssertStatus(
            DateTimeOffset cutoff,
            string expected)
        {
            using var response = await coordinator.GetAsync(
                $"/cases/{handoff}/transition/status?asOf=" +
                Uri.EscapeDataString(
                    cutoff.ToString(
                        "O", CultureInfo.InvariantCulture)));

            var text =
                await response.Content.ReadAsStringAsync();

            Check(
                response.StatusCode == HttpStatusCode.OK,
                "Closure history failed: " + text);

            using var result = JsonDocument.Parse(text);

            Check(
                result.RootElement.GetProperty("status")
                    .GetString() == expected,
                "Historical closure status incorrect.");
        }

        await AssertStatus(beforeClosure, "open");
        await AssertStatus(afterClosure, "closed");

        var newEvent = new AppendEventBody(
            "service_coordination",
            null,
            "written",
            null,
            null,
            [
                new ConfirmedFact(
                    "M4-POST-CLOSURE",
                    "Synthetic prohibited new work.",
                    "osc")
            ],
            null,
            notificationTime,
            null,
            null);

        var denied = await ApiPostAsync(
            coordinator,
            $"/cases/{handoff}/events",
            newEvent,
            "M4-POST-CLOSURE",
            "new");

        Check(
            denied.Status == HttpStatusCode.Conflict,
            "Closed case permitted new operational event.");

        // Direct database guard qualification.
        await using var runtime = new NpgsqlConnection(
            Connection(
                "eisc_m2_probe",
                RequiredEnvironment("EISC_M2_DB_PASSWORD")));

        await runtime.OpenAsync();

        await Execute(runtime, """
            SELECT set_config('eisc.agency_id','AGY-A',false)
            """);

        async Task GuardReject(string sql)
        {
            try
            {
                await Execute(runtime, sql);
                throw new InvalidOperationException(
                    "Database closure guard was bypassed.");
            }
            catch (PostgresException ex)
                when (ex.SqlState == "23514")
            {
                // Independent guard rejection required.
            }
        }

        await GuardReject("""
            UPDATE "case"
            SET status = 'open'
            WHERE id = 'M4-HANDOFF-CASE'
            """);

        await GuardReject("""
            UPDATE "case"
            SET status = 'closed'
            WHERE id = 'DEMO-001'
            """);

        await GuardReject("""
            INSERT INTO task (
                agency_id,id,case_id,kind,owner_id,
                due_at,deadline_basis,status,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-ILLEGAL-POST-CLOSURE-TASK',
                'M4-HANDOFF-CASE',
                'coordinator_followup',
                'OSC-001',clock_timestamp(),
                'synthetic','open',
                'OSC-001',clock_timestamp())
            """);

        Check(
            Equals(payments, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)) &&
            Equals(authorization, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(a) ORDER BY a.id,a.version
                )::text FROM "authorization" a
                """)),
            "Closure changed financial or authorization history.");

        Check(await True(admin, """
            SELECT count(*) = 4
            FROM case_completion_action
            """),
            "Unexpected completion receipt count.");

        Check(await True(admin, """
            SELECT count(*) = 4 FROM audit_event
            WHERE action = 'record_case_completion'
            """),
            "Completion audit effects duplicated.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Completion workflow damaged audit chain.");

        Console.WriteLine("M4_EI_CLOSURE_PASS");
        Console.WriteLine("M4_CLOSURE_HISTORY_PASS");
        Console.WriteLine("M4_CLOSED_CASE_GUARD_PASS");

        await VerifyDeterministicWorkerAsync(
            admin, coordinator, biller, anonymous);
    }
}