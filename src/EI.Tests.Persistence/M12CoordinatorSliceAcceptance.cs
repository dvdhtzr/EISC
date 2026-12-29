using System.Net;
using System.Text.Json;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private delegate Task<(HttpStatusCode Status, JsonElement Body)> SliceSend(
        HttpMethod method, string path, object? body = null,
        (string Key, string Version)? write = null);

    private const string SliceCase = $"/api/workspace/cases/{CaseId}";
    private const string SliceRecovery = "/api/workspace/recovery";

    private static (string Key, string Version) SliceWrite(string version) =>
        (Guid.NewGuid().ToString("N"), version);

    // Saves as the browser does, through a retained submission.
    private static async Task<(HttpStatusCode Status, JsonElement Body)>
        SliceSaveAsync(SliceSend send, string path, string version, object payload)
    {
        var write = SliceWrite(version);

        var prepared = await send(HttpMethod.Post,
            SliceRecovery + "/prepare", new { path, payload }, write);

        if (prepared.Status != HttpStatusCode.OK)
            return prepared;

        var result = await send(HttpMethod.Post,
            SliceRecovery + "/execute", null, write);

        var state = (await send(HttpMethod.Get, SliceRecovery)).Body
            .GetProperty("pending").GetProperty("state").GetString();

        Check(state == (result.Status == HttpStatusCode.OK
                ? "confirmed" : "rejected"),
            $"Unexpected recovery state after {path}: {state}.");

        Check((await send(HttpMethod.Post,
                SliceRecovery + "/acknowledge", null, write)).Status
            == HttpStatusCode.NoContent,
            $"Settled submission was not acknowledged: {path}.");

        return result;
    }

    private static async Task<JsonElement> SliceReadAsync(
        SliceSend send, string path)
    {
        var read = await send(HttpMethod.Get, path);
        Check(read.Status == HttpStatusCode.OK,
            $"Coordinator read failed: {path} {read.Status}.");
        return read.Body;
    }

    private static void CheckRefused(
        (HttpStatusCode Status, JsonElement Body) result,
        string code, string message) =>
        Check(result.Status == HttpStatusCode.Conflict &&
            result.Body.GetProperty("code").GetString() == code,
            $"{message} {result.Status} {result.Body}");

    // Runs on the plain seed, where no health evidence was reviewed yet.
    private static async Task VerifyM12MissingHealthEvidenceAsync(
        NpgsqlConnection admin, SliceSend send)
    {
        await Execute(admin, """
            UPDATE user_account
            SET disabled_at=NULL,argon2_hash='DEMO-MODE-NO-SIGN-IN',
                totp_secret='DEMO-MODE-NO-SIGN-IN'
            WHERE agency_id='AGY-A' AND id='OSC-001';
            """);

        const string assign = SliceCase + "/health-followup";

        Check((await SliceSaveAsync(send, assign, "0", new { })).Status
            == HttpStatusCode.Forbidden,
            "Health follow-up was assigned without an evaluation assignment.");

        await Execute(admin, """
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,
                "start",approver_id,created_by,created_at)
            VALUES('AGY-A','M12-EVALUATION','DEMO-001','OSC-001','coordinator',
                'evaluation','2026-09-01T12:00:00Z','OSC-001','M12-TEST',clock_timestamp());
            """);

        var delay = (await SliceReadAsync(send, SliceCase + "/coordinator"))
            .GetProperty("evaluationDelay");

        Check(delay.GetProperty("reason").GetString()
                == "missing_signed_health_evidence" &&
            !delay.GetProperty("followupAssignable").GetBoolean(),
            "Missing health evidence was not explained.");

        CheckRefused(await SliceSaveAsync(send,
                SliceCase + "/tasks/TASK-HEALTH/close", "1",
                new { evidenceEventId = "E01" }),
            "independent_review_required",
            "Health task closed without reviewed evidence.");

        // DEMO-001 already has a health task. Set it aside to assign a new one
        // under a synthetic packet policy, then put the seed row back.
        await Execute(admin, """
            CREATE TEMP TABLE m12_seed_task AS SELECT * FROM task WHERE id='TASK-HEALTH';
            DELETE FROM task WHERE id='TASK-HEALTH';
            INSERT INTO policy_rule(agency_id,id,jurisdiction,activity,source_doc_id,
                section,effective_from,rule_json,version,created_by,created_at)
            VALUES('AGY-A','M12-SYNTHETIC-PACKET','NYC','mde_packet',
                'SYNTHETIC-NOT-AUTHORITATIVE','M12 fixture','2026-01-01',
                '{"calendar_days":30,"anchor_is_day_one":true}',1,
                'M12-TEST','2026-09-01T12:00:00Z');
            """);

        delay = (await SliceReadAsync(send, SliceCase + "/coordinator"))
            .GetProperty("evaluationDelay");

        Check(delay.GetProperty("followupAssignable").GetBoolean() &&
            delay.GetProperty("packetDueDate").GetString() == "2026-09-30",
            "Health follow-up was not offered.");

        var assigned = await SliceSaveAsync(send, assign, "0", new { });

        Check(assigned.Status == HttpStatusCode.OK,
            $"Health follow-up was not assigned: {assigned.Status}.");

        var taskId = assigned.Body.GetProperty("tasks")[0]
            .GetProperty("id").GetString();

        Check((await SliceReadAsync(send, "/api/workspace/queue"))
                .GetProperty("tasks").EnumerateArray().Any(t =>
                    t.GetProperty("taskId").GetString() == taskId &&
                    t.GetProperty("priority").GetString() == "overdue"),
            "Assigned health follow-up is missing from the queue.");

        CheckRefused(await SliceSaveAsync(send, assign, "0", new { }),
            "followup_already_assigned",
            "Health follow-up was assigned twice.");

        await Execute(admin, """
            DELETE FROM task WHERE kind='obtain_signed_health_evidence';
            INSERT INTO task SELECT * FROM m12_seed_task;
            DROP TABLE m12_seed_task;
            UPDATE assignment SET "end"=clock_timestamp() WHERE id='M12-EVALUATION';
            """);

        Console.WriteLine("M12_MISSING_HEALTH_EVIDENCE_PASS");
    }

    // Runs after the demo workspace was prepared, and closes both seeded tasks.
    private static async Task VerifyM12CoordinatorSliceAsync(
        NpgsqlConnection admin, SliceSend send)
    {
        const string contacts = SliceCase + "/contacts";
        const string commitment = "Call the speech agency about the first visit.";
        // Whole seconds, because a correction repeats the stored times exactly.
        var now = DateTimeOffset.FromUnixTimeSeconds(
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var at = now.AddHours(-2);
        var due = now.AddDays(1);

        Task<long> Events() => Count(admin,
            "SELECT count(*) FROM event WHERE case_id='DEMO-001'");

        // Earlier checks may have written audit events to the same database.
        var auditedBefore = await Count(admin, "SELECT coalesce(max(sequence),0) FROM audit_event");
        Task<long> Audits(string action) => Count(admin,
            $"SELECT count(*) FROM audit_event WHERE action='{action}' AND actor_id='OSC-001' AND sequence>{auditedBefore}");

        object Contact(string kind, string? outcome, string? previous,
            DateTimeOffset? effective = null) => new
        {
            kind,
            channel = "live_phone",
            start = at,
            end = at.AddMinutes(9),
            businessEffectiveAt = effective ?? at,
            facts = new[]
            {
                new { id = "F1", text = "Speech has not started.", attributedTo = "osc" },
                new { id = "commitment", text = commitment, attributedTo = "osc" }
            },
            followup = previous is null
                ? new { factId = "commitment", dueAt = due } : null,
            papone = new { purpose = "Check service start.", outcome },
            previousEventId = previous
        };

        async Task<JsonElement> QueueTask(string taskId) =>
            (await SliceReadAsync(send, "/api/workspace/queue"))
                .GetProperty("tasks").EnumerateArray()
                .Single(t => t.GetProperty("taskId").GetString() == taskId);

        async Task<string?> CaseCommitment(string taskId) =>
            (await SliceReadAsync(send, SliceCase + "/coordinator"))
                .GetProperty("commitments").GetProperty(taskId).GetString();

        async Task<JsonElement> CaseTask(string taskId) =>
            (await SliceReadAsync(send, SliceCase + "/coordinator"))
                .GetProperty("history").GetProperty("tasks").EnumerateArray()
                .Single(t => t.GetProperty("id").GetString() == taskId);

        // Invalid input is refused before anything is stored.
        var before = await Events();
        Check((await SliceSaveAsync(send, contacts, "new",
                Contact("service_coordination", null, null, DateTimeOffset.UtcNow.AddHours(1))))
            .Status == HttpStatusCode.BadRequest && await Events() == before,
            "A contact in the future was accepted.");

        // One contact, one next action, also when the same request repeats.
        var write = SliceWrite("new");
        var request = Contact("service_coordination", null, null);
        var saved = await send(HttpMethod.Post, contacts, request, write);
        var replay = await send(HttpMethod.Post, contacts, request, write);
        var eventId = saved.Body.GetProperty("event").GetProperty("id").GetString()!;
        var taskId = saved.Body.GetProperty("derivedTaskId").GetString()!;

        Check(saved.Status == HttpStatusCode.OK &&
            replay.Status == HttpStatusCode.OK &&
            replay.Body.GetProperty("event").GetProperty("id").GetString() == eventId &&
            replay.Body.GetProperty("derivedTaskId").GetString() == taskId &&
            await Events() == before + 1 &&
            await Audits("derive_followup_task") == 1 &&
            await Audits("idempotent_replay") == 1,
            "Repeated contact was not replayed exactly once.");

        Check((await send(HttpMethod.Post, contacts,
                Contact("service_coordination", "Different", null), write)).Status
            == HttpStatusCode.Conflict && await Events() == before + 1,
            "One request key accepted two different contacts.");

        var queued = await QueueTask(taskId);
        Check(queued.GetProperty("commitment").GetString() == commitment &&
            queued.GetProperty("priority").GetString() == "due_soon" &&
            await CaseCommitment(taskId) == commitment,
            "The next action was not shown in the queue and the case.");

        var staffing = await SliceSaveAsync(send, contacts, "new",
            Contact("staffing_call", null, null));
        Check(staffing.Status == HttpStatusCode.OK &&
            staffing.Body.GetProperty("derivedTaskId").GetString() is { Length: > 0 },
            $"A staffing call could not record a next action: {staffing.Status}.");

        // A correction keeps the next action, and only one correction can win.
        var corrected = await SliceSaveAsync(send, contacts, eventId,
            Contact("service_coordination", "Agency will call back.", eventId));
        Check(corrected.Status == HttpStatusCode.OK &&
            await Audits("correct") == 1,
            $"Contact correction failed: {corrected.Status}.");

        CheckRefused(await SliceSaveAsync(send, contacts, eventId,
                Contact("service_coordination", "Written from an old window.", eventId)),
            "contact_already_corrected", "A stale correction was accepted.");

        Check((await QueueTask(taskId)).GetProperty("commitment").GetString()
            == commitment, "A correction removed the next action.");

        // Complete the next action although its contact was corrected.
        var tasks = SliceCase + "/tasks/";
        var evidence = await SliceSaveAsync(send, tasks + taskId + "/completion-evidence",
            "new", new
            {
                text = "Agency confirmed the visit.",
                businessEffectiveAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
        Check(evidence.Status == HttpStatusCode.OK,
            $"Completion evidence was not recorded: {evidence.Status}.");

        var evidenceId = evidence.Body.GetProperty("event").GetProperty("id").GetString();
        var closing = SliceWrite("1");
        var close = new { evidenceEventId = evidenceId };
        var closed = await send(HttpMethod.Post, tasks + taskId + "/close", close, closing);
        var closedAgain = await send(HttpMethod.Post, tasks + taskId + "/close", close, closing);

        Check(closed.Status == HttpStatusCode.OK &&
            closedAgain.Status == HttpStatusCode.OK &&
            closed.Body.GetRawText() == closedAgain.Body.GetRawText() &&
            await Audits("close_followup_task") == 1 &&
            await Audits("task_close_replay") == 1,
            $"Follow-up closure was not replayed exactly once: {closed.Status} {closedAgain.Status}.");

        CheckRefused(await SliceSaveAsync(send, tasks + taskId + "/close", "1", close),
            "task_already_closed", "A closed task was closed again.");

        Check((await QueueTask(taskId)).GetProperty("priority").GetString() == "completed",
            "The queue did not show the completed next action.");

        // First visit and health evidence need a supervisor's review.
        CheckRefused(await SliceSaveAsync(send, tasks + "TASK-SPCH-FIRST/close", "1",
                new { evidenceEventId = "E01" }),
            "independent_review_required", "A contact confirmed the first visit.");

        foreach (var (task, reviewed) in new[]
        {
            ("TASK-SPCH-FIRST", "DEMO-SPEECH-FIRST"),
            ("TASK-HEALTH", "DEMO-HEALTH-RECEIVED")
        })
        {
            var result = await SliceSaveAsync(send, tasks + task + "/close", "1",
                new { evidenceEventId = reviewed });

            Check(result.Status == HttpStatusCode.OK &&
                (await QueueTask(task)).GetProperty("priority").GetString() == "completed" &&
                (await CaseTask(task)).GetProperty("closingEvidenceEventId").GetString() == reviewed,
                $"Reviewed evidence did not close {task}: {result.Status}.");
        }

        Check((await SliceReadAsync(send, SliceCase + "/coordinator"))
                .GetProperty("evaluationDelay").ValueKind == JsonValueKind.Null,
            "Verified health evidence was still reported missing.");

        Check((await SliceReadAsync(send, SliceCase + "/staffing"))
                .GetProperty("decision").GetProperty("services").EnumerateArray()
                .Single(s => s.GetProperty("serviceId").GetString() == "SVC-SPCH-001")
                .GetProperty("firstVisitConfirmed").GetBoolean(),
            "The confirmed first visit was not shown on the service.");

        Check(await Audits("close_specialized_task") == 2 &&
            await True(admin, "SELECT eisc_verify_audit_chain()"),
            "Coordinator actions were not audited.");

        // Later checks close the case, which needs every task closed.
        var staffingTask = staffing.Body.GetProperty("derivedTaskId").GetString();
        var staffingDone = await SliceSaveAsync(send,
            tasks + staffingTask + "/completion-evidence", "new", new
            {
                text = "Agency called back.",
                businessEffectiveAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
        Check((await SliceSaveAsync(send, tasks + staffingTask + "/close", "1", new
            {
                evidenceEventId = staffingDone.Body.GetProperty("event")
                    .GetProperty("id").GetString()
            })).Status == HttpStatusCode.OK,
            "The staffing next action was not completed.");

        Console.WriteLine("M12_COORDINATOR_SLICE_PASS");
    }
}
