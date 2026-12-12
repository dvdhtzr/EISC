using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyStaffingActionsAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        const string service = "SVC-SPCH-001";
        const string provider = "AGY-A-STAFFER-001";

        var path =
            $"/cases/DEMO-001/services/{service}/staffing";

        var serviceBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text FROM service s
            """);

        var authBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(a) ORDER BY a.id,a.version
            )::text FROM "authorization" a
            """);

        var paymentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text FROM revenue_payment p
            """);

        var taskBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(t) ORDER BY t.id
            )::text FROM task t
            """);

        var consentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(c) ORDER BY c.id,c.version
            )::text FROM consent c
            """);

        var auditBefore = await Count(admin, """
            SELECT count(*) FROM audit_event
            WHERE action = 'record_staffing_action'
            """);

        async Task<string> RecordEvidence(
            string kind,
            string? participant,
            int minute,
            ConfirmedFact[] facts)
        {
            var time = new DateTimeOffset(
                2026, 11, 6, 14, minute, 0,
                TimeSpan.Zero);

            var body = new AppendEventBody(
                kind,
                participant,
                "written",
                null,
                null,
                facts,
                null,
                time,
                null,
                null);

            var recorded = await ApiPostAsync(
                coordinator,
                "/cases/DEMO-001/events",
                body,
                "M4-STAFFING-EVIDENCE-" + kind,
                "new");

            Check(
                recorded.Status == HttpStatusCode.OK,
                "Could not record staffing evidence: " +
                recorded.Body);

            using var result =
                JsonDocument.Parse(recorded.Body);

            return result.RootElement
                .GetProperty("event")
                .GetProperty("id")
                .GetString()!;
        }

        var searchId = await RecordEvidence(
            "staffing_search_requested",
            null,
            0,
            [
                new ConfirmedFact(
                    "service:" + service,
                    "Speech staffing search requested.",
                    "osc")
            ]);

        var offerId = await RecordEvidence(
            "staffing_offer_reported",
            provider,
            1,
            [
                new ConfirmedFact(
                    "service:" + service,
                    "Speech staffing offer reported.",
                    "osc"),
                new ConfirmedFact(
                    "provider:" + provider,
                    "Synthetic provider offer.",
                    "staffer")
            ]);

        var choiceId = await RecordEvidence(
            "staffing_family_choice_reported",
            "PRN-001",
            2,
            [
                new ConfirmedFact(
                    "service:" + service,
                    "Speech service discussed.",
                    "osc"),
                new ConfirmedFact(
                    "provider:" + provider,
                    "Parent reports choosing this provider.",
                    "parent"),
                new ConfirmedFact(
                    "choice:accept",
                    "Parent reports acceptance of the offer.",
                    "parent")
            ]);

        var replacementId = await RecordEvidence(
            "staffing_replacement_requested",
            null,
            3,
            [
                new ConfirmedFact(
                    "service:" + service,
                    "Speech replacement search requested.",
                    "osc"),
                new ConfirmedFact(
                    "replacement_required",
                    "Reported offer did not lead to a visit.",
                    "osc")
            ]);

        var search = new StaffingActionBody(
            "open_search", searchId);

        var offer = new StaffingActionBody(
            "record_offer", offerId);

        var choice = new StaffingActionBody(
            "record_family_choice", choiceId);

        var replacement = new StaffingActionBody(
            "open_replacement_search", replacementId);

        const string searchKey = "M4-STAFFING-SEARCH";

        var probes = new[]
        {
            (
                Result: await ApiPostAsync(
                    anonymous, path, search,
                    searchKey, "0"),
                Expected: 401
            ),
            (
                Result: await ApiPostAsync(
                    biller, path, search,
                    searchKey, "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    $"/cases/M3-CASE/services/{service}/staffing",
                    search, searchKey, "0"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, search,
                    null, "0"),
                Expected: 400
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, search,
                    searchKey, null),
                Expected: 428
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, search,
                    searchKey, "1"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, choice,
                    "M4-PREMATURE-CHOICE", "0"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path,
                    search with { EvidenceEventId = "E01" },
                    "M4-WRONG-STAFFING-EVIDENCE", "0"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    "/cases/DEMO-001/services/SVC-SI-001/staffing",
                    search, "M4-WRONG-SERVICE", "0"),
                Expected: 409
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"Staffing expected {probe.Expected}; " +
                $"received {(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(
            await Count(admin,
                "SELECT count(*) FROM staffing_action") == 0,
            "Rejected staffing action changed state.");

        async Task<string> Apply(
            StaffingActionBody body,
            string key,
            string expected,
            int revision,
            string state)
        {
            var before = await Count(
                admin,
                "SELECT count(*) FROM staffing_action");

            var responses = await Task.WhenAll(
                Enumerable.Range(0, 4)
                    .Select(_ => ApiPostAsync(
                        coordinator,
                        path,
                        body,
                        key,
                        expected)));

            Check(
                responses.All(r =>
                    r.Status == HttpStatusCode.OK),
                "Staffing action failed: " +
                string.Join(
                    " | ",
                    responses.Select(r =>
                        $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal)
                    .Count() == 1,
                "Staffing replay response changed.");

            using var result =
                JsonDocument.Parse(responses[0].Body);

            Check(
                result.RootElement.GetProperty("revision")
                    .GetInt32() == revision &&
                result.RootElement.GetProperty("state")
                    .GetString() == state &&
                result.RootElement.GetProperty(
                    "evidenceEventId").GetString() ==
                    body.EvidenceEventId,
                "Unexpected staffing state or evidence.");

            Check(
                await Count(
                    admin,
                    "SELECT count(*) FROM staffing_action")
                    == before + 1,
                "Staffing retransmission duplicated state.");

            return responses[0].Body;
        }

        var retainedSearch = await Apply(
            search, searchKey,
            "0", 1, "searching");

        await Apply(
            offer, "M4-STAFFING-OFFER",
            "1", 2, "offer_reported");

        await Apply(
            choice, "M4-STAFFING-CHOICE",
            "2", 3, "choice_reported");

        await Apply(
            replacement, "M4-STAFFING-REPLACEMENT",
            "3", 4, "replacement_searching");

        var replay = await ApiPostAsync(
            coordinator,
            path,
            search,
            searchKey,
            "0");

        Check(
            replay.Status == HttpStatusCode.OK &&
            replay.Body == retainedSearch,
            "Older staffing receipt did not remain stable.");

        var conflict = await ApiPostAsync(
            coordinator,
            path,
            search with { EvidenceEventId = offerId },
            searchKey,
            "0");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Conflicting staffing replay accepted.");

        var current = await ReadOperationalDecisionAsync(
            coordinator, "staffing");

        var speech = current.GetProperty("services")
            .EnumerateArray()
            .Single(s =>
                s.GetProperty("serviceId").GetString() ==
                    service);

        var history = speech.GetProperty("staffingHistory");

        Check(
            history.GetProperty("latest")
                .GetProperty("revision").GetInt32() == 4 &&
            history.GetProperty("latest")
                .GetProperty("state").GetString() ==
                    "replacement_searching" &&
            !history.GetProperty("requiresReview")
                .GetBoolean() &&
            !speech.GetProperty("firstVisitConfirmed")
                .GetBoolean(),
            "Staffing search incorrectly confirmed a visit.");

        // Superseding supporting evidence must surface
        // a review, not silently rewrite staffing history.
        var correction = new AppendEventBody(
            "staffing_offer_disputed",
            provider,
            "written",
            null,
            null,
            [
                new ConfirmedFact(
                    "service:" + service,
                    "Synthetic provider offer disputed.",
                    "osc")
            ],
            null,
            new DateTimeOffset(
                2026, 11, 6, 14, 1, 0,
                TimeSpan.Zero),
            offerId,
            null);

        var corrected = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/events",
            correction,
            "M4-STAFFING-OFFER-CORRECTION",
            offerId);

        Check(
            corrected.Status == HttpStatusCode.OK,
            "Staffing evidence correction failed.");

        var revised = await ReadOperationalDecisionAsync(
            coordinator, "staffing");

        var disputed = revised.GetProperty("services")
            .EnumerateArray()
            .Single(s =>
                s.GetProperty("serviceId").GetString() ==
                    service)
            .GetProperty("staffingHistory");

        Check(
            disputed.GetProperty("requiresReview")
                .GetBoolean() &&
            disputed.GetProperty("latest")
                .GetProperty("revision").GetInt32() == 4,
            "Staffing correction review not surfaced.");

        Check(
            await Count(admin,
                "SELECT count(*) FROM staffing_action") == 4 &&
            await Count(admin, """
                SELECT count(*) FROM audit_event
                WHERE action = 'record_staffing_action'
                """) == auditBefore + 4,
            "Staffing history or audit effects duplicated.");

        Check(
            Equals(serviceBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text FROM service s
                """)) &&
            Equals(authBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(a) ORDER BY a.id,a.version
                )::text FROM "authorization" a
                """)) &&
            Equals(paymentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text FROM revenue_payment p
                """)) &&
            Equals(taskBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(t) ORDER BY t.id
                )::text FROM task t
                """)) &&
            Equals(consentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(c) ORDER BY c.id,c.version
                )::text FROM consent c
                """)),
            "Reported staffing action changed protected state.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe','staffing_action','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','staffing_action','DELETE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','staffing_action','TRUNCATE')
            """),
            "Runtime can rewrite staffing history.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Staffing audit history invalid.");

        Console.WriteLine(
            "M4_STAFFING_ACTIONS_PASS");

        Console.WriteLine(
            "M4_STAFFING_CORRECTION_REVIEW_PASS");

        await VerifyReferralTasksAsync(
            admin, coordinator, biller, anonymous);
    }
}