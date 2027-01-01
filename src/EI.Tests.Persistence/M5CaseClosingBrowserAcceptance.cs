using System.Net;
using System.Text.Json;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Closes DEMO-001 with the same requests the closing screen sends. The
    // missing evidence is inserted here because its registration is offline.
    private static async Task VerifyCaseClosingBrowserAsync(
        NpgsqlConnection admin,
        Func<string, string, object, Task> save,
        Func<HttpMethod, string, object?, string?,
            Task<(HttpStatusCode Status, JsonElement Body)>> send)
    {
        const string root = $"/api/workspace/cases/{CaseId}/closing";
        const string prepare = "/api/workspace/recovery/prepare";

        async Task<Dictionary<string, (bool Recorded, string[] Blockers)>> Steps()
        {
            var read = await send(HttpMethod.Get, root, null, null);
            Check(read.Status == HttpStatusCode.OK,
                $"Closing steps were not returned: {read.Status}.");

            return read.Body.GetProperty("steps").EnumerateArray().ToDictionary(
                s => s.GetProperty("operation").GetString()!,
                s => (s.GetProperty("recordedAt").ValueKind != JsonValueKind.Null,
                    s.GetProperty("blockers").EnumerateArray()
                        .Select(b => b.GetString()!).ToArray()));
        }

        async Task Refused(string path, object? body, string version,
            HttpStatusCode expected)
        {
            var result = await send(HttpMethod.Post, path, body, version);
            Check(result.Status == expected,
                $"Unexpected closing response: {path} {result.Status}.");
        }

        await Execute(admin, """
            SELECT set_config('eisc.agency_id','AGY-A',false);
            UPDATE assignment SET "end"=clock_timestamp()
            WHERE id='DEMO-ASGN-TRANSITION-OSC-001';
            """);
        Check((await send(HttpMethod.Get, root, null, null)).Status
            == HttpStatusCode.Forbidden,
            "Closing steps were readable without a transition assignment.");
        await Refused(prepare, new { path = root + "/plan", payload = new { } },
            "0", HttpStatusCode.Forbidden);
        await Execute(admin, """
            UPDATE assignment SET "end"=NULL
            WHERE id='DEMO-ASGN-TRANSITION-OSC-001';
            """);

        var steps = await Steps();
        Check(steps["plan_transition"] is { Recorded: false, Blockers.Length: 0 } &&
            steps["record_cpse_notification"].Blockers
                .SequenceEqual(["transition_plan_required", "written_opt_out"]),
            "Unexpected initial closing steps: " + JsonSerializer.Serialize(
                steps.ToDictionary(s => s.Key, s => s.Value.Blockers)));

        // Only the three exact steps, each with exactly its own input.
        foreach (var (step, payload, version) in new (string, object, string)[]
        {
            ("/transfer", new { evidenceId = "X" }, "0"),
            ("/plan", new { evidenceId = "X" }, "0"),
            ("/notification", new { }, "0"),
            ("/closure", new { evidenceId = "X", force = true }, "0"),
            ("/closure", new { evidenceId = "X" }, "1")
        })
            await Refused(prepare, new { path = root + step, payload },
                version, HttpStatusCode.BadRequest);

        await Refused(root + "/transfer", new { evidenceId = "X" }, "0",
            HttpStatusCode.BadRequest);
        await save(root + "/plan", "0", new { });

        steps = await Steps();
        Check(steps["plan_transition"].Recorded &&
            steps["close_ei"].Blockers.SequenceEqual(["closure_evidence_required", "closing_reason_required"]),
            "Recorded closing steps were not shown.");

        await Execute(admin, """
            INSERT INTO blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
            VALUES ('AGY-A','CLOSING-BLOB','originals',repeat('c',64),1,'text/plain','DEMO-REVIEWER',clock_timestamp());
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            VALUES ('AGY-A','CLOSING-APPROVAL','DEMO-001','ei_closure_approved','DEMO-REVIEWER','written',
                '[{"id":"closure_approved","text":"Synthetic approval to close.","attributedTo":"reviewer"}]',
                'CLOSING-BLOB',clock_timestamp()-interval '1 minute',clock_timestamp(),'DEMO-REVIEWER',clock_timestamp()),
                ('AGY-A','CLOSING-NOTICE','DEMO-001','cpse_notification_completed','DEMO-REVIEWER','written',
                '[{"id":"recipient:cpse","text":"Synthetic notification.","attributedTo":"reviewer"}]',
                'CLOSING-BLOB',clock_timestamp()-interval '1 minute',clock_timestamp(),'DEMO-REVIEWER',clock_timestamp());
            INSERT INTO case_stage_evidence(agency_id,id,case_id,kind,blob_id,event_id,reviewer_id,created_by,created_at)
            VALUES ('AGY-A','CLOSING-EVIDENCE','DEMO-001','verified_ei_closure','CLOSING-BLOB','CLOSING-APPROVAL',
                'DEMO-REVIEWER','DEMO-REVIEWER',clock_timestamp()),
                ('AGY-A','NOTICE-EVIDENCE','DEMO-001','verified_cpse_notification','CLOSING-BLOB','CLOSING-NOTICE',
                'DEMO-REVIEWER','DEMO-REVIEWER',clock_timestamp());
            -- The closing reason and the official exit, as the closing page needs them.
            INSERT INTO case_closing_fact(agency_id,id,case_id,kind,occurred_on,source,reason,requested_on,reference,entered_by,created_at)
            SELECT c.agency_id,md5(c.id||k.kind),c.id,k.kind,current_date-1,'Synthetic fixture',CASE WHEN k.kind='reason' THEN 'transition_to_preschool' END,
                CASE WHEN k.kind='reason' THEN current_date END,CASE WHEN k.kind='official_exit' THEN 'STATE-EXIT' END,c.assigned_coordinator_id,now()
            FROM "case" c,(VALUES ('reason'),('official_exit')) k(kind) WHERE c.id='DEMO-001';
            """);

        // The family opted out, and evidence of one step never proves another.
        await Refused(root + "/notification", new { evidenceId = "NOTICE-EVIDENCE" },
            "0", HttpStatusCode.Conflict);
        await Refused(root + "/closure", new { evidenceId = "NOTICE-EVIDENCE" },
            "0", HttpStatusCode.Conflict);

        await save(root + "/closure", "0", new { evidenceId = "CLOSING-EVIDENCE" });

        Check((await Steps())["close_ei"].Recorded && await True(admin, """
            SELECT status='closed' AND eisc_verify_audit_chain()
            FROM "case" WHERE id='DEMO-001'
            """), "The closing screen did not close the case.");

        Console.WriteLine("M5_CASE_CLOSING_BROWSER_PASS");
    }
}
