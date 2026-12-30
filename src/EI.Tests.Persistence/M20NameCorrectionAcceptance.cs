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
    // EI-02: a corrected name appears everywhere, the child stays one person, and
    // the change form for the city stays open until it comes back.
    private static async Task VerifyM20NameCorrectionsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M20-NAME-COORD", other = "M20-NAME-OTHER", reviewer = "M20-NAME-REVIEW-A", second = "M20-NAME-REVIEW-B",
            twin = "M20-NAME-TWIN", caseId = "M20-NAME-CASE", child = "M20-NAME-CHILD",
            oldName = "Noa Oldname", newName = "Noa Newname";
        var root = $"/api/workspace/cases/{caseId}";
        string family = root + "/family", names = family + "/names", documents = root + "/documents";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m20-names-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        static MultipartFormDataContent Form(object details, string text)
        {
            var file = new ByteArrayContent([.. "%PDF-1.7\n"u8, .. System.Text.Encoding.UTF8.GetBytes(text)]);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return new()
            {
                { new StringContent(JsonSerializer.Serialize(details, ApiJson)), "details" }, { file, "file", "document" }
            };
        }

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (other, "coordinator"), (reviewer, "supervisor"), (second, "supervisor"), (twin, "supervisor")],
                () => Execute(admin, $$"""
                    -- The coordinator holds a second account, as a supervisor.
                    UPDATE user_account SET person_id=(SELECT person_id FROM user_account WHERE id='{{coordinator}}') WHERE id='{{twin}}';
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','{{child}}','child',true,'{{oldName}}','2024-04-04','TEST',now()),
                        ('AGY-A','M20-NAME-PEER','child',true,'Noa Taken','2024-04-04','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','{{child}}',
                        'ei_number','M20-NAME-100','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','plans'),
                        ('{{coordinator}}','coordinator','tasks'),('{{reviewer}}','supervisor','documents_review'),
                        ('{{second}}','supervisor','documents_review'),('{{twin}}','supervisor','documents_review'),
                        ('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Read(string actor, string path) => host.ExpectAsync(HttpStatusCode.OK, actor, path, null, path + " is unreadable");
            async Task Open(string actor, string id)
            {
                using var response = await host.RequestAsync(actor, $"{documents}/{id}/original");
                Check(response.StatusCode == HttpStatusCode.OK, "The document did not open.");
            }
            async Task<string> File(string text)
            {
                var id = NewId();
                await host.ExpectAsync(HttpStatusCode.OK, coordinator, documents,
                    Form(new { id, kind = "other", label = text, requestId = (string?)null, receivedOn = "2026-11-02" }, text), "Not filed");
                return id;
            }
            async Task Verify(string id)
            {
                await Open(reviewer, id);
                var state = (await Read(reviewer, documents)).GetProperty("documents").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetString() == id).GetProperty("state").GetString();
                await host.ExpectAsync(HttpStatusCode.OK, reviewer, $"{documents}/{id}/reviews",
                    new { id = NewId(), state, decision = "verified", kind = "other", requestId = (string?)null, finding = "Compared with the original" }, "Not verified");
            }
            object Proposal(string id, string name, string document, string reason = "Spelled wrong on the referral") =>
                new { id, name, documentId = document, reason };
            object Decision(string id, string decision, string finding = "The certificate shows this name") => new { id, decision, finding };
            string Review(string id) => $"{names}/{id}/reviews";
            async Task<JsonElement> Correction(string id) => (await Read(coordinator, family)).GetProperty("corrections").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == id);
            async Task<string> FormStatus(string id) => (await Correction(id)).GetProperty("form").GetProperty("status").GetString()!;
            Task<long> People() => Count(admin, "SELECT count(*) FROM person");
            var people = await People();

            // Everybody who may read the documents of the case may read this page. Only its coordinator proposes.
            Check((await host.SendAsync("", family)).Status == HttpStatusCode.Unauthorized, "The family record is public.");
            await host.ExpectAsync(HttpStatusCode.Forbidden, other, family, null, "A stranger read the family record");
            var certificate = await File("Birth certificate");
            var correction = NewId();
            await host.ConflictAsync("name_document_unverified", coordinator, names, Proposal(correction, newName, certificate));
            await Verify(certificate);
            foreach (var actor in new[] { other, reviewer, twin })
                await host.ExpectAsync(HttpStatusCode.Forbidden, actor, names, Proposal(NewId(), newName, certificate), actor + " proposed a name");
            foreach (var bad in new[]
                {
                    Proposal(NewId(), oldName, certificate), Proposal(NewId(), " ", certificate),
                    Proposal(NewId(), newName, certificate, "short"), Proposal("bad", newName, certificate)
                })
                await host.ExpectAsync(HttpStatusCode.BadRequest, coordinator, names, bad, "An invalid name was accepted");
            for (var attempt = 0; attempt < 2; attempt++)
                await host.ExpectAsync(HttpStatusCode.OK, coordinator, names, Proposal(correction, " Noa   Newname ", certificate), "Not proposed");
            await host.ConflictAsync("name_save_reused", coordinator, names, Proposal(correction, "Noa Other", certificate));
            await host.ConflictAsync("name_pending", coordinator, names, Proposal(NewId(), "Noa Other", certificate));
            Check((await Read(coordinator, family)).GetProperty("canPropose").GetBoolean() &&
                !(await Read(reviewer, family)).GetProperty("canPropose").GetBoolean(), "The page offers the correction to the wrong person.");
            Check((await Read(coordinator, family)).GetProperty("childName").GetString() == oldName &&
                (await Correction(correction)).GetProperty("newName").GetString() == newName, "A proposal already changed the name.");
            Check((await Read(second, "/api/workspace/documents/cases")).GetProperty("cases").EnumerateArray().Single()
                .GetProperty("names").GetInt32() == 1, "The supervisor is not told about the proposal.");

            // Another person decides, after opening the document.
            foreach (var actor in new[] { other, coordinator, twin })
                await host.ExpectAsync(HttpStatusCode.Forbidden, actor, Review(correction), Decision(NewId(), "approved"), actor + " approved the name");
            await host.ConflictAsync("document_not_opened", second, Review(correction), Decision(NewId(), "approved"));
            await Open(second, certificate);
            await host.ExpectAsync(HttpStatusCode.BadRequest, second, Review(correction), Decision(NewId(), "maybe"), "An unknown decision was accepted");
            var approval = NewId();
            for (var attempt = 0; attempt < 2; attempt++)
                await host.ExpectAsync(HttpStatusCode.OK, second, Review(correction), Decision(approval, "approved"), "Not approved");
            await host.ConflictAsync("name_save_reused", second, Review(correction), Decision(approval, "rejected"));
            await host.ConflictAsync("name_decided", reviewer, Review(correction), Decision(NewId(), "rejected"));

            // The new name everywhere, for the same person.
            Check(await People() == people && await True(admin, $"""
                SELECT p.display_name='{newName}' AND (SELECT count(*)=1 FROM child_name_correction_review)
                FROM person p WHERE p.id=(SELECT child_id FROM "case" WHERE id='{caseId}') AND p.id='{child}'
                """), "The correction made another child, or was not applied once.");
            foreach (var (actor, path) in new[] { (coordinator, family), (coordinator, documents), (reviewer, root + "/evidence"),
                (coordinator, root + "/coordinator?asOf=2099-01-01T00:00:00Z&businessDate=2026-11-02"), (coordinator, "/api/workspace/queue") })
            {
                var (status, body) = await host.SendAsync(actor, path);
                Check(status == HttpStatusCode.OK && body.GetRawText().Contains(newName, StringComparison.Ordinal), $"{path} lacks the new name: {status} {body}");
                Check(path == family || !body.GetRawText().Contains(oldName, StringComparison.Ordinal), $"{path} still shows the old name.");
            }

            // The change form is open until a supervisor verified its return.
            var form = (await Correction(correction)).GetProperty("form").GetProperty("id").GetString()!;
            Check(await FormStatus(correction) == "requested" && await Count(admin,
                $"SELECT count(*) FROM document_request WHERE case_id='{caseId}' AND kind='change_form'") == 1, "The change form was not opened once.");
            var today = (await Read(coordinator, documents)).GetProperty("today").GetString();
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, $"{root}/document-requests/{form}/steps", new { step = "sent", occurredOn = today }, "Not sent");
            Check(await FormStatus(correction) == "sent", "A sent form is not waiting for its return.");

            // The old name still finds this child, so a referral under it cannot make a second one.
            const string referrals = "/api/workspace/referrals";
            var referral = NewId();
            await host.ExpectAsync(HttpStatusCode.OK, other, referrals, Form(new { id = referral, childName = oldName, birthDate = "2024-04-04",
                eiNumber = "M20-NAME-200", referralDate = "2026-09-01" }, "referral"), "Not entered");
            using (var opened = await host.RequestAsync(second, $"{referrals}/{referral}/original")) Check(opened.IsSuccessStatusCode, "Not opened");
            async Task<object> Referral(string[] different)
            {
                var row = (await Read(second, referrals)).GetProperty("referrals").EnumerateArray().Single(x => x.GetProperty("id").GetString() == referral);
                var match = row.GetProperty("matches").EnumerateArray().Single();
                Check(match.GetProperty("id").GetString() == child && match.GetProperty("childName").GetString() == newName &&
                    match.GetProperty("sameDetails").GetBoolean(), $"The former name does not match: {row}");
                return new { id = NewId(), state = row.GetProperty("state").GetString(), decision = "verified", coordinatorId = other,
                    sameChildId = (string?)null, differentChildIds = different, finding = "Compared with the referral" };
            }
            await host.ConflictAsync("referral_match_undecided", second, $"{referrals}/{referral}/reviews", await Referral([]));
            await host.ExpectAsync(HttpStatusCode.OK, second, $"{referrals}/{referral}/reviews", await Referral([child]), "A real namesake was refused");

            // A name that would make two children alike is refused. A rejection changes nothing.
            var taken = NewId();
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, names, Proposal(taken, "noa taken", certificate), "Not proposed");
            await host.ConflictAsync("name_of_another_child", second, Review(taken), Decision(NewId(), "approved"));
            await host.ExpectAsync(HttpStatusCode.OK, second, Review(taken), Decision(NewId(), "rejected"), "Not rejected");
            Check((await Correction(taken)).GetProperty("status").GetString() == "rejected" &&
                (await Correction(taken)).GetProperty("form").ValueKind == JsonValueKind.Null &&
                (await Read(coordinator, family)).GetProperty("childName").GetString() == newName, "A rejected name was used.");

            // The export holds both names and who decided.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M20-NAMES", "internal_review", "Synthetic lead"), CancellationToken.None);
            var records = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(records, "name_correction").Order().SequenceEqual(new[] { correction, taken }.Order()) &&
                SectionIds(records, "name_correction_review").Length == 2 && SectionIds(records, "account").Contains(second) &&
                records.Any(x => x.GetProperty("section").GetString() == "audit_entry" && x.GetRawText().Contains("name_approved", StringComparison.Ordinal)),
                "The export misses the correction.");

            // A closed case can be read and not changed.
            var late = NewId();
            await host.ExpectAsync(HttpStatusCode.OK, coordinator, names, Proposal(late, "Noa Late", certificate), "Not proposed");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, names, Proposal(NewId(), "Noa Later", certificate));
            await host.ConflictAsync("document_case_closed", second, Review(late), Decision(NewId(), "approved"));

            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT EXISTS (SELECT 1 FROM (VALUES ('child_name_correction'),('child_name_correction_review')) t(name)
                        JOIN pg_class c ON c.oid=t.name::regclass
                        WHERE has_table_privilege('eisc_runtime',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                            OR has_table_privilege('eisc_packet_operator',c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                            OR NOT c.relrowsecurity OR NOT c.relforcerowsecurity)
                    AND NOT has_table_privilege('eisc_runtime','person','UPDATE')
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname LIKE 'eisc\_family\_%'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_packet_operator',p.oid,'EXECUTE')
                          OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*)=5 FROM audit_event WHERE target_kind='child_name_correction')
                """), "Unexpected privileges or audit history.");
            foreach (var table in new[] { "child_name_correction", "child_name_correction_review" })
                foreach (var change in new[] { $"UPDATE {table} SET created_at=created_at", $"DELETE FROM {table}", $"TRUNCATE {table} CASCADE" })
                    await Reject<PostgresException>(() => Execute(admin, change));
            Console.WriteLine("M20_NAMES_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
