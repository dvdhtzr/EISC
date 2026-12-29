using System.Net;
using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string SupervisedCase = "DEMO-002";

    // Runs in the prepared demo workspace. OSC-001 supervises DEMO-002, which
    // DEMO-COORD-A coordinates, and coordinates DEMO-001 themselves.
    private static async Task VerifyM13SupervisionAsync(
        NpgsqlConnection admin, string password, SliceSend send)
    {
        const string supervisor = "OSC-001", primary = "DEMO-COORD-A", target = "DEMO-COORD-B";
        const string supervised = $"/api/workspace/cases/{SupervisedCase}/supervision";
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe", password), Agency);
        RepositoryIdentity As(string actor) => new(Agency, actor, "coordination");

        object Decision(string to, string[] tasks, DateTimeOffset? end = null,
            string from = primary) => new
        {
            primaryId = from, targetId = to, taskIds = tasks,
            reason = "Synthetic planned leave.", endsAt = end
        };

        static string[] Texts(JsonElement array) =>
            array.EnumerateArray().Select(x => x.GetString()!).ToArray();
        static string[] Ids(JsonElement tasks) =>
            tasks.EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToArray();

        // Fails without changing anything, and says why in the recovery record.
        async Task Refused(string path, string version, object body, string message)
        {
            var before = await Scalar(admin, """
                SELECT jsonb_build_object('cases',(SELECT jsonb_agg(to_jsonb(c) ORDER BY id) FROM "case" c),
                    'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM task t),
                    'assignments',(SELECT jsonb_agg(to_jsonb(a) ORDER BY id) FROM assignment a),
                    'proposals',(SELECT count(*) FROM coordinator_coverage_proposal))::text
                """);
            CheckRefused(await SliceSaveAsync(send, path, version, body),
                "supervision_case_changed", message);
            Check(Equals(before, await Scalar(admin, """
                SELECT jsonb_build_object('cases',(SELECT jsonb_agg(to_jsonb(c) ORDER BY id) FROM "case" c),
                    'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM task t),
                    'assignments',(SELECT jsonb_agg(to_jsonb(a) ORDER BY id) FROM assignment a),
                    'proposals',(SELECT count(*) FROM coordinator_coverage_proposal))::text
                """)), message + " Records changed.");
        }

        var view = await SliceReadAsync(send, supervised);
        var open = Ids(view.GetProperty("openTasks"));
        Check(view.GetProperty("primaryId").GetString() == primary &&
            view.GetProperty("expectedVersion").GetInt32() == 0 && open.Length == 3 &&
            Texts(view.GetProperty("targets")).SequenceEqual([target]) &&
            view.GetProperty("reassignmentHolds").GetArrayLength() == 0 &&
            view.GetProperty("activeCoverage").ValueKind == JsonValueKind.Null,
            $"Supervision case view is wrong: {view}");

        // Nobody decides on their own case, or without the case assignment.
        const string own = SliceCase + "/supervision";
        Check(Texts((await SliceReadAsync(send, own)).GetProperty("reassignmentHolds"))
            .Contains("supervisor_is_primary"), "Own case was offered for reassignment.");
        await Refused(own + "/reassignment", "0", Decision(target, [], from: supervisor),
            "A supervisor reassigned their own case.");
        foreach (var actor in new[] { primary, target, "DEMO-REVIEWER" })
        {
            await Reject<UnauthorizedAccessException>(() =>
                repository.ReadSupervisionCaseAsync(As(actor), SupervisedCase));
            await Reject<UnauthorizedAccessException>(() => repository.AssignSupervisedCaseAsync(
                As(actor), new(SupervisedCase, Guid.NewGuid().ToString("N"), 0, true,
                    new(primary, target, open, "Synthetic"))));
        }
        Check(await True(admin, """
            SELECT NOT has_table_privilege('eisc_runtime','coordinator_temporary_coverage','SELECT,INSERT,UPDATE,DELETE')
                AND NOT has_table_privilege('eisc_runtime','coordinator_permanent_reassignment','SELECT,INSERT,UPDATE,DELETE')
                AND NOT has_function_privilege('eisc_runtime','eisc_activate_permanent_reassignment(text,text)','EXECUTE')
                AND NOT EXISTS(SELECT 1 FROM pg_proc WHERE proname LIKE 'eisc_coverage_%'
                    AND has_function_privilege('eisc_runtime',oid,'EXECUTE'))
            """), "The web service can bypass the supervision functions.");

        var end = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(4).ToUnixTimeSeconds());
        await Refused(supervised + "/coverage", "0", Decision(target, open, DateTimeOffset.UtcNow.AddMinutes(-1)),
            "Coverage started in the past.");
        await Refused(supervised + "/coverage", "0", Decision(supervisor, open, end),
            "A supervisor covered the case they decide on.");

        var write = SliceWrite("0");
        Check((await send(HttpMethod.Post, SliceRecovery + "/prepare",
                new { path = supervised + "/coverage", payload = Decision(target, open[..2], end) }, write))
            .Status == HttpStatusCode.OK, "Coverage was not retained.");
        // The decision is stored, but its answer never reached the browser.
        var stored = JsonSerializer.Deserialize<JsonElement>(await repository.AssignSupervisedCaseAsync(
            As(supervisor), new(SupervisedCase, write.Key, 0, false,
                new(primary, target, open[..2], "Synthetic planned leave.", end))));
        var again = await send(HttpMethod.Post, SliceRecovery + "/execute", null, write);
        Check(again.Status == HttpStatusCode.OK && again.Body.GetRawText() == stored.GetRawText() &&
            await Count(admin, "SELECT count(*) FROM coordinator_temporary_coverage WHERE proposal_id='" + write.Key + "'") == 1,
            $"An interrupted coverage submission was not recovered: {again.Status} {again.Body}.");
        Check((await send(HttpMethod.Post, SliceRecovery + "/acknowledge", null, write)).Status
            == HttpStatusCode.NoContent, "Coverage was not acknowledged.");

        async Task<JsonElement[]> Mine(string actor) => JsonSerializer.Deserialize<JsonElement>(
            await repository.ReadMyTemporaryCoverageAsync(As(actor))).GetProperty("coverage")
            .EnumerateArray().ToArray();
        var mine = await Mine(target);
        Check(mine.Length == 1 && mine[0].GetProperty("caseId").GetString() == SupervisedCase &&
            mine[0].GetProperty("taskCount").GetInt32() == 2 && (await Mine(primary)).Length == 0,
            "The covering coordinator's list is wrong.");
        await repository.ReadTemporaryCoverageAsync(As(target), SupervisedCase);
        await Reject<UnauthorizedAccessException>(() =>
            repository.ReadCaseHistoryAsync(As(target), SupervisedCase, DateTimeOffset.UtcNow));

        view = await SliceReadAsync(send, supervised);
        Check(view.GetProperty("activeCoverage").GetProperty("usable").GetBoolean() &&
            Texts(view.GetProperty("reassignmentHolds")).SequenceEqual(["temporary_coverage_active"]),
            "Active coverage was not shown.");
        await Refused(supervised + "/reassignment", "1", Decision(target, open),
            "A covered case was reassigned.");

        var finish = $"{supervised}/coverage/{write.Key}/end";
        var ended = await SliceSaveAsync(send, finish, "0", new { });
        var endedAgain = await SliceSaveAsync(send, finish, "0", new { });
        Check(ended.Status == HttpStatusCode.OK && endedAgain.Status == HttpStatusCode.OK &&
            ended.Body.GetRawText() == endedAgain.Body.GetRawText() && (await Mine(target)).Length == 0,
            $"Coverage was not ended exactly once: {ended.Status} {endedAgain.Status}.");
        await Reject<UnauthorizedAccessException>(() =>
            repository.ReadTemporaryCoverageAsync(As(target), SupervisedCase));
        Check((await SliceSaveAsync(send, $"{supervised}/coverage/{Guid.NewGuid():N}/end", "0", new { }))
            .Status == HttpStatusCode.Forbidden, "Unknown coverage was ended.");
        Console.WriteLine("M13_TEMPORARY_COVERAGE_PASS");

        // Reassignment also moves staffing access and the first-visit task.
        await Execute(admin, """
            INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
            SELECT agency_id,'M13-PLAN','DEMO-002',1,signed_at,effective_from,document_blob_id,'M13-TEST',clock_timestamp()
            FROM plan WHERE id='IFSP-001';
            INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,
                mode,location,status,created_by,created_at)
            VALUES('AGY-A','M13-SERVICE','DEMO-002','M13-PLAN',1,'speech','2x weekly',30,'home','home',
                'accepted_no_first_visit','M13-TEST',clock_timestamp());
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES('AGY-A','M13-STAFFING','DEMO-002','DEMO-COORD-A','coordinator','staffing',
                clock_timestamp(),'DEMO-REVIEWER','M13-TEST',clock_timestamp());
            INSERT INTO task(agency_id,id,case_id,service_id,kind,owner_id,due_at,deadline_basis,status,created_by,created_at)
            VALUES('AGY-A','M13-VISIT','DEMO-002','M13-SERVICE','confirm_first_visit','DEMO-COORD-A',
                clock_timestamp()+interval '1 day','synthetic_followup','open','M13-TEST',clock_timestamp());
            """);
        view = await SliceReadAsync(send, supervised);
        var all = Ids(view.GetProperty("openTasks"));
        var version = view.GetProperty("expectedVersion").GetInt32().ToString();
        Check(all.Length == 4 && version == "1", "Refreshed supervision view is wrong.");
        await Refused(supervised + "/reassignment", "0", Decision(target, all), "A stale decision was accepted.");
        await Refused(supervised + "/reassignment", version, Decision(target, open), "A task was left behind.");

        const string kept = """
            SELECT jsonb_build_object('referral',(SELECT referral_date FROM "case" WHERE id='DEMO-002'),
                'tasks',(SELECT jsonb_agg(to_jsonb(t)-'owner_id' ORDER BY id) FROM task t WHERE case_id='DEMO-002'))::text
            """;
        var unchanged = await Scalar(admin, kept);
        var moved = await SliceSaveAsync(send, supervised + "/reassignment", version, Decision(target, all));
        Check(moved.Status == HttpStatusCode.OK && Equals(unchanged, await Scalar(admin, kept)) &&
            await True(admin, """
                SELECT (SELECT assigned_coordinator_id='DEMO-COORD-B' FROM "case" WHERE id='DEMO-002')
                    AND (SELECT bool_and(owner_id='DEMO-COORD-B') FROM task WHERE case_id='DEMO-002')
                    AND (SELECT count(*)=3 FROM assignment WHERE case_id='DEMO-002' AND agency_user_id='DEMO-COORD-B'
                        AND role='coordinator' AND "end" IS NULL)
                    AND NOT EXISTS(SELECT 1 FROM assignment WHERE case_id='DEMO-002' AND agency_user_id='DEMO-COORD-A'
                        AND "end" IS NULL)
                """), $"The case was not reassigned: {moved.Status} {moved.Body}.");
        await repository.ReadCaseHistoryAsync(As(target), SupervisedCase, DateTimeOffset.UtcNow);
        await Reject<UnauthorizedAccessException>(() =>
            repository.ReadCaseHistoryAsync(As(primary), SupervisedCase, DateTimeOffset.UtcNow));

        view = await SliceReadAsync(send, supervised);
        var history = view.GetProperty("history").EnumerateArray().ToArray();
        Check(view.GetProperty("primaryId").GetString() == target &&
            Texts(view.GetProperty("targets")).SequenceEqual([primary]) && history.Length == 2 &&
            history[0].GetProperty("kind").GetString() == "permanent_reassignment" &&
            history[1].GetProperty("endReason").GetString() == "ended_by_supervisor" &&
            history.All(h => h.GetProperty("approverId").GetString() == supervisor),
            $"Supervision history is wrong: {view}");
        Check(await True(admin, """
            SELECT eisc_verify_audit_chain() AND count(*) FILTER (WHERE action='temporary_coverage_ended')=1
                AND count(*) FILTER (WHERE action='temporary_coverage_end_replay')=1
            FROM audit_event WHERE actor_id='OSC-001'
            """), "Supervision decisions were not audited.");
        Console.WriteLine("M13_REASSIGNMENT_PASS");

        await VerifyM13FirstVisitTaskAsync(admin, send);

        var evaluation = (await SliceReadAsync(send, "/api/workspace/evaluation/cases"))
            .GetProperty("cases").EnumerateArray().Single();
        var packet = await SliceReadAsync(send, SliceCase + "/evaluation");
        Check(evaluation.GetProperty("caseId").GetString() == CaseId &&
            evaluation.GetProperty("holds").GetArrayLength() > 0 &&
            Texts(evaluation.GetProperty("holds")).SequenceEqual(Texts(packet.GetProperty("packetHolds"))) &&
            !packet.GetProperty("packetReadyForReview").GetBoolean(),
            $"Evaluation holds are wrong: {evaluation}");
        Console.WriteLine("M13_EVALUATION_QUEUE_PASS");
    }

    private static async Task VerifyM13FirstVisitTaskAsync(NpgsqlConnection admin, SliceSend send)
    {
        const string service = SliceCase + "/services/SVC-DEMO-OT";
        const string open = service + "/first-visit-task";

        CheckRefused(await SliceSaveAsync(send, open, "0", new { }),
            "service_start_dates_missing", "A first-visit task was opened without a deadline.");
        CheckRefused(await SliceSaveAsync(send, SliceCase + "/services/SVC-SI-001/first-visit-task", "0", new { }),
            "first_visit_already_confirmed", "A confirmed first visit got a new task.");

        var timing = await SliceSaveAsync(send, service + "/staffing/timing", "0", new
        {
            anchors = new
            {
                parentSignatureOn = "2026-10-12", writtenConsentOn = "2026-10-12",
                projectedInitiationOn = "2026-10-20", laterProjectionOn = (string?)null,
                laterProjectionReference = (string?)null, deviceApplicability = "ordinary"
            },
            sourceReference = "Synthetic service-start source",
            note = "Synthetic dates read from the signed plan.",
            reportedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        });
        Check(timing.Status == HttpStatusCode.OK, $"Service-start dates were not recorded: {timing.Status} {timing.Body}.");

        var calculation = (await SliceReadAsync(send, SliceCase + "/staffing"))
            .GetProperty("decision").GetProperty("services").EnumerateArray()
            .Single(s => s.GetProperty("serviceId").GetString() == "SVC-DEMO-OT")
            .GetProperty("timingReports").GetProperty("history")[0].GetProperty("calculation");
        var due = new[] { "nycExpectation", "stateOutsideLimit" }
            .Select(limit => calculation.GetProperty(limit).GetProperty("due").GetString()!)
            .Min(StringComparer.Ordinal);

        var opened = await SliceSaveAsync(send, open, "0", new { });
        Check(opened.Status == HttpStatusCode.OK &&
            opened.Body.GetProperty("tasks")[0].GetProperty("dueLocalDate").GetString() == due,
            $"The first-visit task was not opened: {opened.Status} {opened.Body} {due}.");
        CheckRefused(await SliceSaveAsync(send, open, "0", new { }),
            "first_visit_task_exists", "A second first-visit task was opened.");

        var id = opened.Body.GetProperty("tasks")[0].GetProperty("id").GetString()!;
        Check((await SliceReadAsync(send, "/api/workspace/queue")).GetProperty("tasks").EnumerateArray()
                .Any(t => t.GetProperty("taskId").GetString() == id &&
                    t.GetProperty("serviceId").GetString() == "SVC-DEMO-OT"),
            "The first-visit task is missing from the queue.");
        CheckRefused(await SliceSaveAsync(send, $"{SliceCase}/tasks/{id}/close", "1", new { evidenceEventId = "E01" }),
            "independent_review_required", "The first-visit task closed without reviewed evidence.");

        // Later checks close the case, which needs every task closed.
        await Execute(admin, $"DELETE FROM task WHERE id='{id}'");
        Console.WriteLine("M13_FIRST_VISIT_TASK_PASS");
    }
}
