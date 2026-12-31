using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Evaluation visits keep planned, cancelled, completed and uncertain apart (EI-03). The details that an evaluator
    // typed in from each report are compared, and a disagreement names both reports. EISC corrects neither.
    private static async Task VerifyM22VisitsAsync(NpgsqlConnection admin, string password)
    {
        const string evaluator = "M22-VISIT-EVAL", colleague = "M22-VISIT-OTHER", outsider = "M22-VISIT-OUT", reviewer = "M22-VISIT-REVIEW",
            coordinator = "M22-VISIT-COORD", caseId = "M22-VISIT-CASE";
        string packet = $"/api/workspace/cases/{caseId}/packet/documents", root = $"/api/workspace/cases/{caseId}/visits";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m22-visits-" + Guid.NewGuid().ToString("N"));

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(evaluator, "evaluator"), (colleague, "evaluator"), (outsider, "evaluator"), (reviewer, "supervisor"), (coordinator, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','ei_number','{{caseId}}',
                        'referral_date','2026-09-01','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{evaluator}}','evaluator','evaluation'),('{{colleague}}','evaluator','evaluation'),
                        ('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export'),
                        ('{{coordinator}}','coordinator','events')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            Task Bad(string actor, string path, object body, string message) => host.ExpectAsync(HttpStatusCode.BadRequest, actor, path, body, message);
            static string NewId() => Guid.NewGuid().ToString("N");
            async Task<string> File(string kind, string text, string? previousId = null)
            {
                var id = NewId();
                var file = new ByteArrayContent([.. "%PDF-1.7\nM22 visits "u8, .. System.Text.Encoding.UTF8.GetBytes(text)]);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                await Ok(evaluator, packet, new MultipartFormDataContent
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, previousId }, ApiJson)), "details" }, { file, "file", "document" }
                });
                return id;
            }
            var hour = DateTimeOffset.UtcNow.AddTicks(-(DateTimeOffset.UtcNow.Ticks % TimeSpan.TicksPerHour));
            string At(int days) => hour.AddDays(days).ToString("O");
            object Visit(string id, int days, string who = evaluator, string place = "home", int minutes = 90) =>
                new { id, start = At(days), minutes, place, evaluatorId = who };
            async Task<JsonElement> Read(string actor) => await Ok(actor, root);
            async Task<string> State(string id) =>
                (await Read(evaluator)).GetProperty("visits").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString()!;

            Check((await host.SendAsync("", root)).Status == HttpStatusCode.Unauthorized, "The visits are public.");
            await Forbidden(outsider, root);

            // Planning: the evaluator or the coordinator plans, for an evaluator of this case. A repeated save is one visit.
            string first = NewId(), second = NewId(), third = NewId(), fourth = NewId();
            await Forbidden(reviewer, root, Visit(first, 3));
            await Bad(evaluator, root, Visit(first, 3, minutes: 0), "A visit without a length was planned.");
            await Bad(evaluator, root, Visit(first, 3, place: "moon"), "An unknown place was accepted.");
            await Bad(evaluator, root, Visit(first, 400), "A visit more than a year ahead was planned.");
            await host.ConflictAsync("visit_evaluator_ineligible", evaluator, root, Visit(first, 3, outsider));
            for (var attempt = 0; attempt < 2; attempt++) await Ok(evaluator, root, Visit(first, 3));
            await host.ConflictAsync("visit_id_reused", evaluator, root, Visit(first, 4));
            await Ok(coordinator, root, Visit(second, 5, colleague));
            await Ok(evaluator, root, Visit(third, -2));
            await Ok(evaluator, root, Visit(fourth, -1));
            Check(await Count(admin, $"SELECT count(*) FROM evaluation_visit WHERE case_id='{caseId}'") == 4, "A repeated plan made two visits.");

            // Outcomes: cancelled by whoever plans, completed only by the visiting evaluator and only after it began.
            object Cancel(string by = "family", string reason = "The parent called to cancel the visit") => new { cancelledBy = by, reason };
            object Complete(string note = "The visit took place at home as planned") => new { note };
            await Forbidden(reviewer, $"{root}/{first}/cancel", Cancel());
            await Bad(evaluator, $"{root}/{first}/cancel", Cancel("weather"), "An unknown canceller was accepted.");
            await Bad(evaluator, $"{root}/{first}/cancel", Cancel(reason: "short"), "A cancellation needs no reason.");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, $"{root}/{first}/cancel", Cancel());
            await Ok(evaluator, $"{root}/{second}/cancel", Cancel("agency", "The evaluator was ill on that day"));
            await host.ConflictAsync("visit_outcome_recorded", evaluator, $"{root}/{first}/cancel", Cancel("evaluator", "Another synthetic reason given"));
            await host.ConflictAsync("visit_outcome_recorded", evaluator, $"{root}/{first}/complete", Complete());
            await Forbidden(colleague, $"{root}/{fourth}/complete", Complete());
            await Forbidden(coordinator, $"{root}/{fourth}/complete", Complete());
            string future = NewId();
            await Ok(evaluator, root, Visit(future, 2));
            await host.ConflictAsync("visit_not_started", evaluator, $"{root}/{future}/complete", Complete());
            for (var attempt = 0; attempt < 2; attempt++) await Ok(evaluator, $"{root}/{fourth}/complete", Complete());
            await Forbidden(evaluator, $"{root}/{NewId()}/cancel", Cancel());

            // EI-03: two cancelled visits and one uncertain visit count as two cancellations.
            var counts = (await Read(coordinator)).GetProperty("counts");
            Check(counts.GetProperty("cancelled").GetInt32() == 2 && counts.GetProperty("uncertain").GetInt32() == 1 &&
                counts.GetProperty("completed").GetInt32() == 1 && counts.GetProperty("planned").GetInt32() == 1, $"Unexpected counts: {counts}");
            Check(await State(third) == "uncertain" && await State(first) == "cancelled" && await State(fourth) == "completed" && await State(future) == "planned",
                "A visit is in the wrong state.");
            Check((await Read(coordinator)).GetProperty("reports").ValueKind == JsonValueKind.Null, "The coordinator sees the report details.");
            await Ok(colleague, $"{root}/{third}/cancel", Cancel("family", "The family was not at home, said the parent"));
            Check((await Read(reviewer)).GetProperty("counts").GetProperty("cancelled").GetInt32() == 3, "A late cancellation does not count.");

            // Report details: typed in by an evaluator, once for each version, and only for a report.
            static object Details(string document, string birth = "2025-03-10", string evaluated = "2026-10-20", int? age = 19,
                string name = "Rowan Synthetic", string unit = "standard score", string instrument = "Synthetic scale") => new
            {
                documentId = document, childName = name, birthDate = birth, evaluatedOn = evaluated, ageMonths = age,
                measurements = new[] { new { domain = "communication", instrument, unit }, new { domain = "physical", instrument = "Motor list", unit = "percentile" } }
            };
            var report = await File("mde_report", "report");
            var summary = await File("mde_summary", "summary");
            var outside = await File("mde_outside_evaluation", "outside");
            var checklist = await File("mde_submission_checklist", "checklist");
            string details = root + "/report-details";
            await Forbidden(coordinator, details, Details(report));
            await Forbidden(reviewer, details, Details(report));
            await Forbidden(evaluator, details, Details(checklist));
            await Bad(evaluator, details, Details(report, birth: "2026-11-01"), "A birth after the evaluation was accepted.");
            await Bad(evaluator, details, Details(report, evaluated: DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd")), "A future evaluation was accepted.");
            await Bad(evaluator, details, Details(report, age: -1), "A negative age was accepted.");
            await Bad(evaluator, details, Details(report, unit: " "), "A measurement without a unit was accepted.");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(evaluator, details, Details(report));
            await host.ConflictAsync("report_details_recorded", evaluator, details, Details(report, age: 20));
            await Ok(colleague, details, Details(summary, age: 19));
            Check((await Read(reviewer)).GetProperty("flags").GetArrayLength() == 0, "Matching reports raise a flag.");

            // Different birth dates raise one flag that names each report with its value, and EISC changes neither.
            await Ok(evaluator, details, Details(outside, birth: "2025-04-10", evaluated: "2026-08-01", age: 15, unit: "age equivalent"));
            var flags = (await Read(reviewer)).GetProperty("flags").EnumerateArray().ToArray();
            JsonElement Flag(string kind) => flags.Single(x => x.GetProperty("kind").GetString() == kind);
            var birth = Flag("birth_date").GetProperty("documents").EnumerateArray().ToArray();
            Check(birth.Length == 3 && birth.Select(x => x.GetProperty("value").GetString()).Distinct().Order().SequenceEqual(["2025-03-10", "2025-04-10"]) &&
                birth.Any(x => x.GetProperty("id").GetString() == outside), $"The birth date flag does not name both reports: {Flag("birth_date")}");
            Check(Flag("unit").GetProperty("documents").GetArrayLength() == 3 && flags.All(x => x.GetProperty("kind").GetString() is "birth_date" or "unit"),
                $"Unexpected flags: {string.Join(", ", flags.Select(x => x.GetProperty("kind").GetString()))}");
            Check(await Count(admin, $"SELECT count(*) FROM evaluation_report_detail WHERE case_id='{caseId}' AND birth_date='2025-03-10'") == 2,
                "A report detail was changed.");

            // An age that its own dates do not explain, another name, and a summary of another day than the report are flagged too.
            using (await host.RequestAsync(reviewer, $"{packet}/{summary}/original")) { }
            await Ok(reviewer, $"{packet}/{summary}/reviews", new { decision = "verified", reason = "Compared with the synthetic original" });
            var corrected = await File("mde_summary", "corrected summary", summary);
            Check((await Read(reviewer)).GetProperty("flags").EnumerateArray().All(x => x.GetProperty("documents").EnumerateArray()
                .All(d => d.GetProperty("id").GetString() != summary)), "A replaced report is still compared.");
            await Ok(evaluator, details, Details(corrected, evaluated: "2026-10-21", age: 23, name: "Rowan Synthetik"));
            var kinds = (await Read(evaluator)).GetProperty("flags").EnumerateArray().Select(x => x.GetProperty("kind").GetString()).ToHashSet();
            Check(kinds.SetEquals(["birth_date", "unit", "age", "child_name", "evaluation_date"]), $"Unexpected flags: {string.Join(", ", kinds)}");

            // The reviewer export holds every record. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M22-VISITS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, table) in new[] { ("evaluation_visit", "evaluation_visit"), ("evaluation_visit_outcome", "evaluation_visit_outcome"),
                ("evaluation_report_detail", "evaluation_report_detail") })
                Check(SectionIds(records, section).Length > 0 && SectionIds(records, section).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {section}.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", evaluator, root, Visit(NewId(), 3));
            await host.ConflictAsync("document_case_closed", evaluator, $"{root}/{future}/cancel", Cancel());
            Check((await Read(evaluator)).GetProperty("visits").GetArrayLength() == 5, "A closed case hides its visits.");

            foreach (var change in new[] { "UPDATE evaluation_visit SET minutes=minutes", "DELETE FROM evaluation_visit_outcome", "TRUNCATE evaluation_report_detail" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM unnest(ARRAY['evaluation_visit','evaluation_visit_outcome','evaluation_report_detail']) t(name)
                        WHERE has_table_privilege('eisc_runtime',t.name,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                           OR NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid=t.name::regclass))
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_visit_' AND (has_function_privilege('public',p.oid,'EXECUTE')
                        OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action IN ('evaluation_visit_planned','evaluation_visit_cancelled','evaluation_visit_completed',
                        'evaluation_report_details'))=(SELECT count(*) FROM evaluation_visit)+(SELECT count(*) FROM evaluation_visit_outcome)
                            +(SELECT count(*) FROM evaluation_report_detail)
                """), "Unexpected visit privileges or audit history.");
            await Console.Out.WriteLineAsync("M22_VISITS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
