using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Part 2 of M24: each step from the conference to the preschool start is its own fact. A refused preschool
    // referral is recorded as such and creates no objection, no withdrawal and no decision (EI-17). Finished
    // assessments with a missing form are not a committee decision, and the parent did not take part (EI-18). An
    // invitation is not a held conference. An IEP and a placement need an eligible decision, and a start a placement.
    private static async Task VerifyM24TransitionStepsAsync(NpgsqlConnection admin, string password)
    {
        const string coordinator = "M24-STEP-COORD", reviewer = "M24-STEP-REVIEW", outsider = "M24-STEP-OUT", caseId = "M24-STEP-CASE";
        const string page = $"/api/workspace/cases/{caseId}/transition", steps = page + "/steps";
        var blobs = Path.Combine(Path.GetTempPath(), "eisc-m24-steps-" + Guid.NewGuid().ToString("N"));
        static string NewId() => Guid.NewGuid().ToString("N");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
        string Day(int offset = 0) => today.AddDays(offset).ToString("yyyy-MM-dd");

        try
        {
            await using var host = await BrowserHost.StartAsync(password,
                [(coordinator, "coordinator"), (reviewer, "supervisor"), (outsider, "coordinator")],
                () => Execute(admin, $$"""
                    INSERT INTO person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                    VALUES ('AGY-A','M24-STEP-CHILD','child',true,'Cy Steps','{{today.AddYears(-3).AddMonths(3):yyyy-MM-dd}}','TEST',now());
                    INSERT INTO "case" SELECT (jsonb_populate_record(c,jsonb_build_object('id','{{caseId}}','child_id','M24-STEP-CHILD','ei_number','M24-STEP-100',
                        'referral_date','{{Day(-300)}}','assigned_coordinator_id','{{coordinator}}','status','open'))).* FROM "case" c WHERE c.id='DEMO-001';
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                    SELECT 'AGY-A',account||'-'||scope,'{{caseId}}',account,role,scope,now()-interval '1 day',account,'TEST',now()-interval '1 day'
                    FROM (VALUES ('{{coordinator}}','coordinator','events'),('{{coordinator}}','coordinator','transition'),
                        ('{{outsider}}','coordinator','events'),('{{reviewer}}','supervisor','documents_review'),('{{reviewer}}','supervisor','audit_export')) a(account,role,scope);
                    """), blobs);

            Task<JsonElement> Ok(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.OK, actor, path, body, path + " failed");
            Task Forbidden(string actor, string path, object? body = null) => host.ExpectAsync(HttpStatusCode.Forbidden, actor, path, body, actor + " was allowed");
            async Task Invalid(object body) =>
                Check((await host.SendAsync(coordinator, steps, body)).Status == HttpStatusCode.BadRequest, "An invalid step was accepted: " + JsonSerializer.Serialize(body));
            async Task<JsonElement> Summary() => (await Ok(reviewer, page)).GetProperty("summary");
            static object Step(string id, string kind, string on, bool? eligible = null, string? choice = null, bool? done = null,
                string? missing = null, bool? joined = null, string? place = null, string source = "Parent, by phone", string note = "As told to the coordinator") =>
                new { id, kind, occurredOn = on, source, note, eligible, choice, assessmentsDone = done, missing, parentJoined = joined, place };

            await Forbidden(outsider, steps, Step(NewId(), "conference_invited", Day()));
            await Forbidden(reviewer, steps, Step(NewId(), "conference_invited", Day()));
            foreach (var body in new[] { Step("short", "referral_declined", Day()), Step(NewId(), "signed", Day()), Step(NewId(), "referral_declined", Day(1)),
                Step(NewId(), "committee_decision", Day()), Step(NewId(), "iep", Day(), eligible: true), Step(NewId(), "family_choice", Day(), choice: "later"),
                Step(NewId(), "evaluation_update", Day(), done: true), Step(NewId(), "referral_declined", Day(), missing: "health form"),
                Step(NewId(), "placement", Day()), Step(NewId(), "conference_held", Day(), source: " ") })
                await Invalid(body);

            // EI-17: the parent declines the preschool referral and wants the visits to go on.
            var declined = NewId();
            var refusal = Step(declined, "referral_declined", Day(-2), note: "Does not want a preschool evaluation now; keep the visits");
            for (var attempt = 0; attempt < 2; attempt++) await Ok(coordinator, steps, refusal);
            await host.ConflictAsync("transition_step_reused", coordinator, steps, Step(declined, "referral_declined", Day(-3)));
            var summary = await Summary();
            var shown = await Ok(reviewer, page);
            Check(summary.GetProperty("referralDeclined").GetBoolean() && !summary.GetProperty("referralSigned").GetBoolean()
                && summary.GetProperty("decision").ValueKind == JsonValueKind.Null && shown.GetProperty("objections").GetArrayLength() == 0
                && await True(admin, $"SELECT status='open' FROM \"case\" WHERE id='{caseId}'"), $"A declined referral did more than record itself: {shown}");

            // An invitation is not a held conference.
            await Ok(coordinator, steps, Step(NewId(), "conference_invited", Day(-1), source: "Invitation letter"));
            summary = await Summary();
            Check(summary.GetProperty("conferenceInvited").GetBoolean() && !summary.GetProperty("conferenceHeld").GetBoolean(), "An invitation counts as a conference.");

            // EI-18: assessments done, a health form missing, the parent not on the call. No committee decision.
            await Ok(coordinator, steps, Step(NewId(), "referral_signed", Day(-1), source: "Signed parent referral"));
            await Ok(coordinator, steps, Step(NewId(), "evaluation_update", Day(), done: true, missing: "Health form", joined: false,
                source: "Preschool evaluation coordinator", note: "The agency follows up on the form itself"));
            summary = await Summary();
            var update = (await Ok(reviewer, page)).GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("kind").GetString() == "evaluation_update");
            Check(update.GetProperty("assessmentsDone").GetBoolean() && update.GetProperty("missing").GetString() == "Health form"
                && !update.GetProperty("parentJoined").GetBoolean() && summary.GetProperty("decision").ValueKind == JsonValueKind.Null
                && !summary.GetProperty("referralDeclined").GetBoolean(), $"Finished assessments became a decision: {summary}");

            // The order of the district's steps.
            await host.ConflictAsync("transition_needs_eligibility", coordinator, steps, Step(NewId(), "iep", Day(), source: "IEP"));
            await host.ConflictAsync("transition_needs_placement", coordinator, steps, Step(NewId(), "preschool_start", Day(), source: "District"));
            await Ok(coordinator, steps, Step(NewId(), "committee_decision", Day(), eligible: false, source: "CPSE notice"));
            await host.ConflictAsync("transition_needs_eligibility", coordinator, steps, Step(NewId(), "placement", Day(), place: "Synthetic Preschool", source: "District"));
            await Ok(coordinator, steps, Step(NewId(), "committee_decision", Day(), eligible: true, source: "CPSE notice, corrected"));
            await Ok(coordinator, steps, Step(NewId(), "iep", Day(), source: "IEP"));
            await Ok(coordinator, steps, Step(NewId(), "family_choice", Day(), choice: "preschool", source: "Parent"));
            await Ok(coordinator, steps, Step(NewId(), "placement", Day(), place: "Synthetic Preschool", source: "District"));
            await Ok(coordinator, steps, Step(NewId(), "preschool_start", Day(), source: "District"));
            summary = await Summary();
            Check(summary.GetProperty("decision").GetProperty("eligible").GetBoolean() && summary.GetProperty("preschoolStartOn").GetString() == Day(),
                $"The steps are summed up wrongly: {summary}");

            // The reviewer export holds every step. A closed case can be read and not changed.
            var exports = new AuditExportService(Connection("eisc_m2_probe", password), new WindowsFileBlobStore(blobs));
            var written = await exports.WriteAsync(new(Agency, reviewer, caseId, "M24-STEPS", "internal_review", "Synthetic lead"), CancellationToken.None);
            var exported = (await exports.OpenAsync(Agency, reviewer, caseId, written.ExportId, CancellationToken.None)).Records;
            Check(SectionIds(exported, "transition_step").Length == await Count(admin, $"SELECT count(*) FROM transition_step WHERE case_id='{caseId}'"),
                "The export does not hold every transition step.");
            await Execute(admin, $"UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
            await host.ConflictAsync("document_case_closed", coordinator, steps, Step(NewId(), "district_response", Day(), source: "District"));
            foreach (var change in new[] { "UPDATE transition_step SET note=note", "DELETE FROM transition_step", "TRUNCATE transition_step" })
                await Reject<PostgresException>(() => Execute(admin, change));
            Check(await True(admin, """
                SELECT eisc_verify_audit_chain()
                    AND NOT has_table_privilege('eisc_runtime','transition_step','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
                    AND (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='transition_step'::regclass)
                    AND NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.proname ~ '^eisc_transition_(step|view|view_notice)$'
                        AND (has_function_privilege('public',p.oid,'EXECUTE') OR has_function_privilege('eisc_runtime',p.oid,'EXECUTE')<>p.prosecdef))
                    AND (SELECT count(*) FROM audit_event WHERE action='transition_step')=(SELECT count(*) FROM transition_step)
                """), "Unexpected transition step privileges or audit history.");
            await Console.Out.WriteLineAsync("M24_TRANSITION_STEPS_PASS");
        }
        finally { if (Directory.Exists(blobs)) Directory.Delete(blobs, true); }
    }
}
