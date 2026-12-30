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
    // Documents are filed, opened, verified and requested over HTTPS by
    // different people, and only a verified document completes a request.
    private static async Task VerifyM19DocumentsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M19-DOC-COORD", reviewer = "M19-DOC-REVIEW-A", second = "M19-DOC-REVIEW-B",
            twin = "M19-DOC-TWIN", unassigned = "M19-DOC-UNASSIGNED", other = "M19-DOC-OTHER",
            caseId = "M19-DOC-CASE", otherCase = "M19-DOC-CASE-2";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m19-blobs-" + Guid.NewGuid().ToString("N"));

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (twin, "supervisor"),
                 (unassigned, "supervisor"), (other, "coordinator")],
                () => Execute(admin, $$"""
                    -- The coordinator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id',n.id,
                        'assigned_coordinator_id',n.owner,'status','open'))).* FROM "case" c
                        CROSS JOIN (VALUES ('{{caseId}}','{{coordinator}}'),('{{otherCase}}','{{other}}')) n(id,owner) WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,case_id,account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','{{caseId}}','coordinator','events'),('{{other}}','{{otherCase}}','coordinator','events'),
                        ('{{reviewer}}','{{caseId}}','supervisor','documents_review'),('{{second}}','{{caseId}}','supervisor','documents_review'),
                        ('{{twin}}','{{caseId}}','supervisor','documents_review'),('{{reviewer}}','{{caseId}}','supervisor','audit_export'))
                        a(account,case_id,role,scope);
                    """), blobs);

            var documents = $"/api/workspace/cases/{caseId}/documents";
            var requests = $"/api/workspace/cases/{caseId}/document-requests";
            static string NewId() => Guid.NewGuid().ToString("N");
            static byte[] Pdf(string text) => [.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(text)];
            var today = DateTime.Now.ToString("yyyy-MM-dd");

            static MultipartFormDataContent Form(byte[] bytes, string id, string kind = "progress_report",
                string label = "Synthetic letter", string? requestId = null, string receivedOn = "2026-11-02",
                string media = "application/pdf")
            {
                var file = new ByteArrayContent(bytes);
                file.Headers.ContentType = new MediaTypeHeaderValue(media);
                return new()
                {
                    { new StringContent(JsonSerializer.Serialize(new { id, kind, label, requestId, receivedOn }, ApiJson)), "details" },
                    { file, "file", "document" }
                };
            }
            async Task<JsonElement> File(HttpStatusCode expected, string actor, HttpContent form, string message, string? path = null)
            {
                var (status, body) = await BrowserHost.ReadAsync(await host.RequestAsync(actor, path ?? documents, form));
                Check(status == expected, $"{message}: {status} {body}");
                return body;
            }
            async Task Refused(string code, string actor, HttpContent form)
            {
                var body = await File(HttpStatusCode.Conflict, actor, form, "Expected " + code);
                Check(body.GetProperty("code").GetString() == code, $"Expected {code}: {body}");
            }
            static JsonElement Find(JsonElement view, string list, string id) =>
                view.GetProperty(list).EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            async Task<JsonElement> Document(string actor, string id) =>
                Find(await host.ExpectAsync(HttpStatusCode.OK, actor, documents, null, "Documents are unreadable"), "documents", id);
            async Task<string> Request(string id) =>
                Find(await host.ExpectAsync(HttpStatusCode.OK, coordinator, documents, null, "Requests are unreadable"), "requests", id)
                    .GetProperty("status").GetString()!;
            async Task<byte[]> Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentDisposition?.DispositionType == "attachment",
                    $"{actor} could not open the original: {response.StatusCode}");
                return await response.Content.ReadAsByteArrayAsync();
            }
            string Review(string id) => $"{documents}/{id}/reviews";
            static object Decide(string state, string decision, string? kind = null, string? requestId = null, string? id = null,
                string finding = "Compared with the synthetic original") => new { id = id ?? NewId(), state, decision, kind, requestId, finding };
            static string State(JsonElement document) => document.GetProperty("state").GetString()!;

            // Only the people of this case, with a protected request.
            Check((await host.SendAsync("", documents)).Status == HttpStatusCode.Unauthorized, "Documents are public.");
            foreach (var stranger in new[] { unassigned, other })
            {
                await host.ExpectAsync(HttpStatusCode.Forbidden, stranger, documents, null, stranger + " read the documents");
                await File(HttpStatusCode.Forbidden, stranger, Form(Pdf("x"), NewId()), stranger + " filed a document");
            }
            using (var unprotected = await host.RequestAsync(coordinator, documents, Form(Pdf("x"), NewId()), protect: false))
                Check(unprotected.StatusCode == HttpStatusCode.Forbidden, "An unprotected upload was accepted.");
            await File(HttpStatusCode.UnsupportedMediaType, coordinator, Form(Pdf("x"), NewId()), "A form reached another address", requests);
            Check(!Directory.Exists(Path.Combine(blobs, "originals")) || Directory.GetFiles(Path.Combine(blobs, "originals")).Length == 0,
                "A refused upload was stored.");

            // The file itself decides its type. The largest allowed file is accepted, one byte more is not.
            foreach (var (code, refused) in new[]
            {
                ("document_type_unsupported", Form("<html>"u8.ToArray(), NewId())), ("document_type_unsupported", Form([], NewId())),
                ("invalid_document_request", Form(Pdf("x"), "bad")), ("invalid_document_request", Form(Pdf("x"), NewId(), kind: "unknown")),
                ("invalid_document_request", Form(Pdf("x"), NewId(), receivedOn: "2999-01-01")),
                ("invalid_document_request", Form(Pdf("x"), NewId(), receivedOn: "soon"))
            })
            {
                var answer = await File(HttpStatusCode.BadRequest, coordinator, refused, "An invalid document was accepted");
                Check(answer.GetProperty("code").GetString() == code, $"Expected {code}: {answer}");
            }
            var largest = new byte[LocalBlobStore.MaximumBytes];
            Pdf("").CopyTo(largest, 0);
            await File(HttpStatusCode.RequestEntityTooLarge, coordinator, Form([.. largest, 0], NewId()), "A larger file was accepted");
            await File(HttpStatusCode.OK, coordinator, Form(largest, NewId(), "other"), "The largest file was refused");

            // EI-02: a form that was sent and never came back stays open.
            object Ask(string id, string kind, string label = "Synthetic request") =>
                new { id, kind, label, recipient = "Synthetic clinic", requestedOn = "2026-10-20" };
            object Step(string step, string on, string? reason = null) => new { step, occurredOn = on, reason };
            string form = NewId(), report = NewId(), mistake = NewId();
            await host.ExpectAsync(HttpStatusCode.Forbidden, other, requests, Ask(form, "health_form"), "A stranger asked for a document");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, requests, Ask(form, "health_form"), "Not requested");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, requests, Ask(form, "health_form"), "A repeated request failed");
            await host.ConflictAsync("document_save_reused", coordinator, requests, Ask(form, "consent_form"));
            Check(await Request(form) == "requested", "A new request has the wrong status.");
            await host.ConflictAsync("document_request_not_sent", coordinator, $"{requests}/{form}/steps", Step("returned", "2026-10-25"));
            await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, $"{requests}/{form}/steps", Step("sent", "2026-10-19"), "Sent before it was requested");
            await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, $"{requests}/{form}/steps", Step("verified", "2026-10-25"), "The coordinator verified a request");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"{requests}/{form}/steps", Step("sent", "2026-10-21"), "Not sent");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"{requests}/{form}/steps", Step("sent", "2026-10-21"), "A repeated step failed");
            await host.ConflictAsync("document_step_recorded", coordinator, $"{requests}/{form}/steps", Step("sent", "2026-10-22"));
            Check(await Request(form) == "sent", "A sent form is not waiting for its return.");

            // EI-15: a letter that is filed as a progress report does not complete the request.
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, requests, Ask(report, "progress_report"), "Not requested");
            string letter = NewId();
            await Refused("document_request_not_sent", coordinator, Form(Pdf("letter"), letter, requestId: report));
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"{requests}/{report}/steps", Step("sent", "2026-10-21"), "Not sent");
            await File(HttpStatusCode.OK, coordinator, Form(Pdf("letter"), letter, requestId: report), "Not filed");
            Check(await Request(report) == "returned", "Filing the answer did not record its return.");
            await host.ConflictAsync("document_request_answered", coordinator, $"{requests}/{report}/steps", Step("withdrawn", today, "No longer needed here"));

            // A repeated upload is one document, also when the page forgot its ID.
            await File(HttpStatusCode.OK, coordinator, Form(Pdf("letter"), letter, requestId: report), "A repeated upload failed");
            await File(HttpStatusCode.OK, coordinator, Form(Pdf("letter"), NewId(), requestId: report), "The same file failed");
            await Refused("document_already_filed", coordinator, Form(Pdf("letter"), NewId(), "prescription"));
            await Refused("document_save_reused", coordinator, Form(Pdf("something else"), letter, requestId: report));
            Check(await Count(admin, $"SELECT count(*) FROM case_document_upload WHERE case_id='{caseId}'") == 2 &&
                Directory.GetFiles(Path.Combine(blobs, "originals")).Length == 2, "An upload was stored twice or a refused one was kept.");

            // Nobody decides without opening the original, and nobody decides on their own case.
            var shown = await Document(reviewer, letter);
            Check(shown.GetProperty("canReview").GetBoolean() && !shown.GetProperty("openedByMe").GetBoolean(), $"Unexpected document: {shown}");
            await host.ConflictAsync("document_not_opened", reviewer, Review(letter), Decide(State(shown), "rejected"));
            await Open(second, letter);
            await host.ConflictAsync("document_not_opened", reviewer, Review(letter), Decide(State(shown), "rejected"));
            Check((await Open(reviewer, letter)).SequenceEqual(Pdf("letter")), "The opened original differs.");
            await Open(twin, letter);
            await Open(coordinator, letter);
            foreach (var actor in new[] { twin, coordinator })
            {
                Check(!(await Document(actor, letter)).GetProperty("canReview").GetBoolean(), actor + " is offered a decision.");
                await host.ExpectAsync(HttpStatusCode.Forbidden, actor, Review(letter), Decide(State(shown), "verified", "other"), actor + " decided");
            }
            using (var hidden = await host.RequestAsync(other, $"/api/workspace/cases/{otherCase}/documents/{letter}/original"))
                Check(hidden.StatusCode == HttpStatusCode.Forbidden, "Another case served this original.");

            // A page that is out of date, a wrong kind and a missing kind are refused.
            await host.ConflictAsync("document_changed", reviewer, Review(letter), Decide(new string('0', 64), "verified", "other"));
            await host.ConflictAsync("document_kind_mismatch", reviewer, Review(letter), Decide(State(shown), "verified", "other", report));
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, Review(letter), Decide(State(shown), "verified"), "No kind was needed");
            await host.ExpectAsync(HttpStatusCode.BadRequest, reviewer, Review(letter), Decide(State(shown), "rejected", finding: "short"), "No finding was needed");
            var decision = NewId();
            await host.ExpectAsync(HttpStatusCode.OK, reviewer, Review(letter), Decide(State(shown), "verified", "other", id: decision), "Not verified");
            await host.ExpectAsync(HttpStatusCode.OK, reviewer, Review(letter), Decide(State(shown), "verified", "other", id: decision), "A repeated decision failed");
            await host.ConflictAsync("document_save_reused", reviewer, Review(letter), Decide(State(shown), "rejected", id: decision));
            shown = await Document(coordinator, letter);
            Check(shown.GetProperty("status").GetString() == "verified" && shown.GetProperty("kind").GetString() == "other" &&
                await Request(report) == "returned", $"A letter completed a progress report: {shown}");

            // The real report completes it. A later decision that rejects it opens the request again.
            var real = NewId();
            await File(HttpStatusCode.OK, coordinator, Form(Pdf("report"), real, requestId: report), "Not filed");
            await Open(second, real);
            shown = await Document(second, real);
            await host.ExpectAsync(HttpStatusCode.OK, second, Review(real), Decide(State(shown), "verified", "progress_report", report), "Not verified");
            Check(await Request(report) == "verified" && await Request(form) == "sent", "The requests have the wrong status.");
            await host.ConflictAsync("document_changed", reviewer, Review(real), Decide(State(shown), "rejected"));
            shown = await Document(second, real);
            await host.ConflictAsync("document_not_opened", second, Review(real), Decide(State(shown), "rejected"));
            await Open(second, real);
            await host.ExpectAsync(HttpStatusCode.OK, second, Review(real), Decide(State(shown), "rejected"), "Not corrected");
            Check(await Request(report) == "returned", "A rejected document still completes its request.");
            var third = NewId();
            await File(HttpStatusCode.OK, coordinator, Form(Pdf("report 2"), third, requestId: report), "Not filed");
            foreach (var id in new[] { real, third })
            {
                await Open(second, id);
                var item = await Document(second, id);
                var decide = Decide(State(item), "verified", "progress_report", report);
                if (id == real) await host.ExpectAsync(HttpStatusCode.OK, second, Review(id), decide, "Not verified again");
                else await host.ConflictAsync("document_request_completed", second, Review(id), decide);
            }

            // A supervisor's own upload needs a different supervisor.
            var own = NewId();
            await File(HttpStatusCode.OK, reviewer, Form(Pdf("own"), own, "prescription"), "A supervisor could not file");
            await Open(reviewer, own);
            await Open(second, own);
            shown = await Document(reviewer, own);
            Check(!shown.GetProperty("canReview").GetBoolean(), "A supervisor is offered their own document.");
            await host.ExpectAsync(HttpStatusCode.Forbidden, reviewer, Review(own), Decide(State(shown), "verified", "prescription"), "An own document was verified");
            await host.ExpectAsync(HttpStatusCode.OK, second, Review(own), Decide(State(shown), "verified", "prescription"), "Not verified");

            // A request that was made by mistake is withdrawn and keeps its reason.
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, requests, Ask(mistake, "other"), "Not requested");
            await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, $"{requests}/{mistake}/steps", Step("withdrawn", today), "No reason was needed");
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"{requests}/{mistake}/steps", Step("withdrawn", today, "Asked for by mistake"), "Not withdrawn");
            await host.ConflictAsync("document_request_withdrawn", coordinator, $"{requests}/{mistake}/steps", Step("sent", today));

            // The list of cases that wait for a supervisor.
            var waiting = await host.ExpectAsync(HttpStatusCode.OK, reviewer, "/api/workspace/documents/cases", null, "No review list");
            Check(waiting.GetProperty("cases").EnumerateArray().Single() is var row && row.GetProperty("caseId").GetString() == caseId &&
                row.GetProperty("waiting").GetInt32() == 2, $"Unexpected review list: {waiting}");
            await host.ExpectAsync(HttpStatusCode.Forbidden, coordinator, "/api/workspace/documents/cases", null, "A coordinator read the review list");

            // A changed file is never served, and that attempt is not an opening.
            var openings = await Count(admin, "SELECT count(*) FROM document_opening");
            var address = LocalBlobStore.Describe("originals", Pdf("own"));
            await System.IO.File.WriteAllBytesAsync(Path.Combine(blobs, "originals", address.Sha256), Pdf("0wn"));
            await host.ConflictAsync("document_integrity_blocked", reviewer, $"{documents}/{own}/original", null);
            await System.IO.File.WriteAllBytesAsync(Path.Combine(blobs, "originals", address.Sha256), Pdf("own"));
            Check(await Count(admin, "SELECT count(*) FROM document_opening") == openings, "A blocked file counts as opened.");

            // The reviewer export holds the documents, who opened them and every decision.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M19-DOCUMENTS", "internal_review", "Synthetic lead"),
                CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            foreach (var (section, table) in new[] { ("uploaded_document", "case_document_upload"), ("document_opening", "document_opening"),
                ("document_review", "document_review"), ("document_request", "document_request"), ("document_request_step", "document_request_step") })
                Check(SectionIds(records, section).Length > 0 && SectionIds(records, section).Length ==
                    await Count(admin, $"SELECT count(*) FROM {table} WHERE case_id='{caseId}'"), $"The export does not hold every {section}.");
            Check(SectionIds(records, "account").Contains(second) && SectionIds(records, "document").Contains("upload-" + letter) &&
                records.Any(x => x.GetProperty("section").GetString() == "audit_entry" && x.GetRawText().Contains("document_verified", StringComparison.Ordinal)),
                "The export misses the people, files or audit entries of the documents.");

            // A closed case can be read and not changed.
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            shown = await Document(second, third);
            Check(!shown.GetProperty("canReview").GetBoolean(), "A closed case offers decisions.");
            await Refused("document_case_closed", coordinator, Form(Pdf("late"), NewId()));
            await host.ConflictAsync("document_case_closed", coordinator, requests, Ask(NewId(), "other"));
            await host.ConflictAsync("document_case_closed", second, Review(third), Decide(State(shown), "rejected"));
            await Open(second, third);

            // The browser's database login has the checked functions and nothing else.
            string[] tables = ["case_document_upload", "document_opening", "document_review", "document_request", "document_request_step"];
            foreach (var table in tables)
            {
                Check(await True(admin, $"SELECT NOT has_table_privilege('eisc_runtime','{table}','SELECT,INSERT,UPDATE,DELETE,TRUNCATE') " +
                    $"AND NOT has_table_privilege('eisc_packet_operator','{table}','SELECT,INSERT,UPDATE,DELETE,TRUNCATE') " +
                    $"AND relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='{table}'::regclass"), $"{table} is not protected.");
                await Reject<PostgresException>(() => Execute(admin, $"UPDATE {table} SET created_at=created_at"));
                await Reject<PostgresException>(() => Execute(admin, $"DELETE FROM {table}"));
                await Reject<PostgresException>(() => Execute(admin, $"TRUNCATE {table} CASCADE"));
            }
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_document\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE target_kind IN ('case_document_upload','document_request'))
                        = (SELECT count(*) FROM case_document_upload)+(SELECT count(*) FROM document_opening)
                        +(SELECT count(*) FROM document_review)+(SELECT count(*) FROM document_request)
                        +(SELECT count(*) FROM document_request_step WHERE upload_id IS NULL)
                """), "Unexpected document privileges or audit history.");
            Console.WriteLine("M19_DOCUMENTS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
