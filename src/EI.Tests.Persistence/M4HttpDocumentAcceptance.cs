using System.Globalization;
using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task<JsonElement>
        ReadDocumentHistoryAsync(
            HttpClient client,
            DateTimeOffset asOf)
    {
        using var response = await client.GetAsync(
            "/cases/DEMO-001?asOf=" +
            Uri.EscapeDataString(
                asOf.ToString(
                    "O",
                    CultureInfo.InvariantCulture)));

        Check(
            response.StatusCode == HttpStatusCode.OK,
            "Document history HTTP request failed.");

        using var result = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        return result.RootElement.Clone();
    }

    private static async Task QualifyDocumentWriteAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous,
        string kind,
        string evidenceId,
        string otherEvidenceId)
    {
        var route = kind == "plan"
            ? "plan"
            : "consents";

        var path = $"/cases/DEMO-001/{route}";

        var body = new DocumentEvidenceBody(evidenceId);
        var key = "M4-DOCUMENT-" + kind;

        var before = await Count(
            admin,
            "SELECT count(*) FROM case_document_receipt");

        var recordsBefore = await Count(
            admin,
            kind == "plan"
                ? "SELECT count(*) FROM plan"
                : "SELECT count(*) FROM consent");

        var probes = new[]
        {
            (
                Result: await ApiPostAsync(
                    anonymous, path, body, key, "1"),
                Expected: 401
            ),
            (
                Result: await ApiPostAsync(
                    biller, path, body, key, "1"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    $"/cases/M3-CASE/{route}",
                    body, key, "1"),
                Expected: 403
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, null, "1"),
                Expected: 400
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, null),
                Expected: 428
            ),
            (
                Result: await ApiPostAsync(
                    coordinator, path, body, key, "0"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    path,
                    new DocumentEvidenceBody(otherEvidenceId),
                    key,
                    "1"),
                Expected: 409
            ),
            (
                Result: await ApiPostAsync(
                    coordinator,
                    path,
                    new DocumentEvidenceBody("M4-UNVERIFIED"),
                    key,
                    "1"),
                Expected: 409
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Result.Status == probe.Expected,
                $"{kind}: expected HTTP {probe.Expected}; " +
                $"received {(int)probe.Result.Status}: " +
                probe.Result.Body);

        Check(
            await Count(admin,
                "SELECT count(*) FROM case_document_receipt")
                == before,
            "Rejected document request created a receipt.");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4)
                .Select(_ => ApiPostAsync(
                    coordinator,
                    path,
                    body,
                    key,
                    "1")));

        Check(
            responses.All(r => r.Status == HttpStatusCode.OK),
            "Document HTTP write failed: " +
            string.Join(
                " | ",
                responses.Select(r =>
                    $"{(int)r.Status}:{r.Body}")));

        Check(
            responses.Select(r => r.Body)
                .Distinct(StringComparer.Ordinal)
                .Count() == 1,
            "Concurrent document replay changed the response.");

        using var result = JsonDocument.Parse(
            responses[0].Body);

        Check(
            result.RootElement.GetProperty("version")
                .GetInt32() == 2 &&
            result.RootElement.GetProperty("evidenceId")
                .GetString() == evidenceId,
            "Document response version or evidence mismatch.");

        var conflict = await ApiPostAsync(
            coordinator,
            path,
            new DocumentEvidenceBody(otherEvidenceId),
            key,
            "1");

        Check(
            conflict.Status == HttpStatusCode.Conflict,
            "Conflicting document receipt replay accepted.");

        var consumed = await ApiPostAsync(
            coordinator,
            path,
            body,
            key + "-OTHER",
            "1");

        Check(
            consumed.Status == HttpStatusCode.Conflict,
            "Verified document evidence consumed twice.");

        Check(
            await Count(admin,
                "SELECT count(*) FROM case_document_receipt")
                == before + 1,
            "Expected exactly one document receipt.");

        Check(
            await Count(
                admin,
                kind == "plan"
                    ? "SELECT count(*) FROM plan"
                    : "SELECT count(*) FROM consent")
                == recordsBefore + 1,
            "Expected one immutable document version.");

        Console.WriteLine(
            "M4_HTTP_" +
            kind.ToUpperInvariant() +
            "_PASS");
    }

    private static async Task VerifyM4DocumentsAsync(
        NpgsqlConnection admin,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        using var store = new LocalBlobStore(
            new Uri("http://127.0.0.1:9000/"),
            RequiredEnvironment("EISC_M2_BLOB_KEY"),
            RequiredEnvironment("EISC_M2_BLOB_SECRET"));

        // Privileged synthetic evidence preparation.
        // The actual blob adapter verifies the bytes.
        // These fictional records are not real signatures.
        await RegisterRevenueBlob(
            admin,
            store,
            "M4-PLAN-V2-BLOB",
            new
            {
                caseId = CaseId,
                id = "IFSP-001",
                version = 2,
                signedAt = "2026-11-03T12:00:00Z",
                effectiveFrom = "2026-11-03",
                effectiveTo = (string?)null
            });

        await RegisterRevenueBlob(
            admin,
            store,
            "M4-CONSENT-V2-BLOB",
            new
            {
                caseId = CaseId,
                id = "CONSENT-SPCH",
                version = 2,
                serviceId = "SVC-SPCH-001",
                purpose = "synthetic-service-coordination",
                recipients = new[] { "coordinator" },
                fields = new[] { "service-status" },
                channel = "written",
                signerId = "PRN-001",
                signedAt = "2026-10-12T12:00:00Z",
                revokedAt = "2026-11-04T12:00:00Z"
            });

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-DOCUMENT-REVIEW',
                'DEMO-001','M3-REVIEWER',
                'supervisor','documents_review',
                clock_timestamp(),
                'M3-REVIEWER','TEST',clock_timestamp());

            INSERT INTO case_document_evidence (
                agency_id,id,case_id,kind,record_id,
                version,blob_id,reviewer_id,payload,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-PLAN-V2',
                'DEMO-001','plan','IFSP-001',2,
                'M4-PLAN-V2-BLOB','M3-REVIEWER',
                jsonb_build_object(
                    'id','IFSP-001',
                    'case_id','DEMO-001',
                    'version',2,
                    'signed_at',
                        '2026-11-03T12:00:00Z'::timestamptz,
                    'effective_from','2026-11-03'::date,
                    'effective_to',NULL::date,
                    'document_blob_id','M4-PLAN-V2-BLOB'),
                'M3-REVIEWER',clock_timestamp()),
            (
                'AGY-A','M4-CONSENT-V2',
                'DEMO-001','consent','CONSENT-SPCH',2,
                'M4-CONSENT-V2-BLOB','M3-REVIEWER',
                jsonb_build_object(
                    'id','CONSENT-SPCH',
                    'case_id','DEMO-001',
                    'version',2,
                    'service_id','SVC-SPCH-001',
                    'purpose','synthetic-service-coordination',
                    'recipients',ARRAY['coordinator'],
                    'fields',ARRAY['service-status'],
                    'channel','written',
                    'signer_id','PRN-001',
                    'signed_at',
                        '2026-10-12T12:00:00Z'::timestamptz,
                    'revoked_at',
                        '2026-11-04T12:00:00Z'::timestamptz,
                    'evidence_blob_id','M4-CONSENT-V2-BLOB'),
                'M3-REVIEWER',clock_timestamp());
            """);

        // Existing event access does not grant document access.
        var noPlanScope = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/plan",
            new DocumentEvidenceBody("M4-PLAN-V2"),
            "M4-NO-PLAN-SCOPE",
            "1");

        var noConsentScope = await ApiPostAsync(
            coordinator,
            "/cases/DEMO-001/consents",
            new DocumentEvidenceBody("M4-CONSENT-V2"),
            "M4-NO-CONSENT-SCOPE",
            "1");

        Check(
            noPlanScope.Status == HttpStatusCode.Forbidden &&
            noConsentScope.Status == HttpStatusCode.Forbidden,
            "Event-only assignment authorized document writes.");

        var restricted = await ReadDocumentHistoryAsync(
            coordinator, await RevenueNow(admin));

        Check(
            restricted.GetProperty("plans").GetArrayLength() == 0 &&
            restricted.GetProperty("consents").GetArrayLength() == 0,
            "Event-only assignment disclosed document records.");

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-PLAN-SCOPE',
                'DEMO-001','OSC-001',
                'coordinator','plans',
                clock_timestamp(),
                'M3-REVIEWER','TEST',clock_timestamp()),
            (
                'AGY-A','M4-CONSENT-SCOPE',
                'DEMO-001','OSC-001',
                'coordinator','consents',
                clock_timestamp(),
                'M3-REVIEWER','TEST',clock_timestamp());
            """);

        var cutoff = await RevenueNow(admin);

        var before = await ReadDocumentHistoryAsync(
            coordinator, cutoff);

        var priorPlan = before.GetProperty("plans")
            .EnumerateArray()
            .Single(p =>
                p.GetProperty("id").GetString() == "IFSP-001");

        var priorConsent = before.GetProperty("consents")
            .EnumerateArray()
            .Single(c =>
                c.GetProperty("id").GetString() == "CONSENT-SPCH");

        Check(
            priorPlan.GetProperty("version").GetInt32() == 1 &&
            priorConsent.GetProperty("version").GetInt32() == 1 &&
            priorConsent.GetProperty("revokedAt").ValueKind ==
                JsonValueKind.Null,
            "Initial document projection incorrect.");

        var serviceBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(s) ORDER BY s.id
            )::text
            FROM service s
            """);

        var authBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(a) ORDER BY a.id,a.version
            )::text
            FROM "authorization" a
            """);

        var paymentBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.remittance_id
            )::text
            FROM revenue_payment p
            """);

        await QualifyDocumentWriteAsync(
            admin,
            coordinator,
            biller,
            anonymous,
            "plan",
            "M4-PLAN-V2",
            "M4-CONSENT-V2");

        await QualifyDocumentWriteAsync(
            admin,
            coordinator,
            biller,
            anonymous,
            "consent",
            "M4-CONSENT-V2",
            "M4-PLAN-V2");

        var historical = await ReadDocumentHistoryAsync(
            coordinator, cutoff);

        // Compare every historical consent fact, excluding only the explicitly
        // live authority disposition. Historical views must not imply permission.
        static string ConsentFacts(JsonElement snapshot) => JsonSerializer.Serialize(
            snapshot.GetProperty("consents").EnumerateArray().Select(c =>
                c.EnumerateObject().Where(p => p.Name != "currentAuthorityStatus")
                    .ToDictionary(p => p.Name,p => p.Value)));

        Check(
            historical.GetProperty("plans").GetRawText() ==
                before.GetProperty("plans").GetRawText() &&
            ConsentFacts(historical) == ConsentFacts(before),
            "Document versioning changed historical state.");

        var historicalConsent = historical.GetProperty("consents").EnumerateArray()
            .Single(c => c.GetProperty("id").GetString() == "CONSENT-SPCH");
        Check(priorConsent.GetProperty("currentAuthorityStatus").GetString() == "review_required" &&
            historicalConsent.GetProperty("currentAuthorityStatus").GetString() == "superseded",
            "Historical consent did not retain a current, non-authorizing disposition.");

        var current = await ReadDocumentHistoryAsync(
            coordinator, await RevenueNow(admin));

        var currentPlan = current.GetProperty("plans")
            .EnumerateArray()
            .Single(p =>
                p.GetProperty("id").GetString() == "IFSP-001");

        var currentConsent = current.GetProperty("consents")
            .EnumerateArray()
            .Single(c =>
                c.GetProperty("id").GetString() == "CONSENT-SPCH");

        Check(
            currentPlan.GetProperty("version").GetInt32() == 2 &&
            currentConsent.GetProperty("version").GetInt32() == 2 &&
            currentConsent.GetProperty("serviceId").GetString() ==
                "SVC-SPCH-001" &&
            currentConsent.GetProperty("revokedAt").ValueKind !=
                JsonValueKind.Null,
            "Current plan or service-specific consent incorrect.");

        Check(currentConsent.GetProperty("currentAuthorityStatus").GetString() == "withdrawn",
            "Current withdrawn consent was not identified.");
        Console.WriteLine("M5_R34B3A_HISTORICAL_FACTS_LIVE_AUTHORITY_PASS");

        Check(
            Equals(serviceBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(s) ORDER BY s.id
                )::text
                FROM service s
                """)) &&
            Equals(authBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(a) ORDER BY a.id,a.version
                )::text
                FROM "authorization" a
                """)) &&
            Equals(paymentBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.remittance_id
                )::text
                FROM revenue_payment p
                """)),
            "Document binding changed service or financial state.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'case_document_evidence',
                    'INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','plan','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','consent','UPDATE')
            """),
            "Runtime can fabricate or mutate signed evidence.");

        Check(await True(admin, """
            SELECT count(*) = 2
            FROM audit_event
            WHERE action IN (
                'version_verified_plan',
                'bind_verified_consent')
            """),
            "Document replay duplicated audit effects.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Document versioning damaged the audit chain.");

        Console.WriteLine(
            "M4_DOCUMENT_HISTORY_PASS");

        Console.WriteLine(
            "M4_DOCUMENT_AUTHORIZATION_ISOLATION_PASS");
    }
}