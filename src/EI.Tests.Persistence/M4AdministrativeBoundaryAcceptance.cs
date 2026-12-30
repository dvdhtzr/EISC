using System.Net;
using System.Text.Json;
using EI.Api;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyAdministrativeBoundariesAsync(
        NpgsqlConnection admin,
        HttpClient supervisor,
        HttpClient administrator,
        HttpClient coordinator,
        HttpClient biller,
        HttpClient anonymous)
    {
        await Execute(admin, """
            INSERT INTO person (
                agency_id,id,kind,verified_identity,
                display_name,created_by,created_at)
            VALUES (
                'AGY-A','M4-BOUNDARY-ADMIN-PERSON',
                'staff',true,'Synthetic administrator',
                'TEST',clock_timestamp());

            INSERT INTO user_account (
                agency_id,id,person_id,username,
                roles,argon2_hash,totp_secret,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-BOUNDARY-ADMIN',
                'M4-BOUNDARY-ADMIN-PERSON',
                'M4-BOUNDARY-ADMIN',
                ARRAY['admin'],
                'DISPOSABLE-TEST-ONLY',
                'DISPOSABLE-TEST-ONLY',
                'TEST',clock_timestamp());
            """);

        const string auditPath =
            "/exports/audit-packet";

        const string corpusPath =
            "/admin/corpus/import";

        const string aiPath =
            "/admin/features/ai";

        var auditBody =
            new AuditPacketBody("DEMO-001", "payer_audit", "Synthetic payer");

        var noScope = await ApiPostAsync(
            supervisor, auditPath, auditBody,
            "M4-AUDIT-NO-SCOPE", "0");

        Check(noScope.Status == HttpStatusCode.Forbidden,
            "Supervisor role alone granted export access.");

        await Execute(admin, """
            INSERT INTO assignment (
                agency_id,id,case_id,agency_user_id,
                role,scope,"start",approver_id,
                created_by,created_at)
            VALUES (
                'AGY-A','M4-AUDIT-EXPORT-SCOPE',
                'DEMO-001','M3-REVIEWER',
                'supervisor','audit_export',
                clock_timestamp(),'M4-BOUNDARY-ADMIN',
                'TEST',clock_timestamp());
            """);

        var corpusBody = new CorpusImportBody(
            new string('a', 64));

        var aiEnable = new ConfigureAiBody(true);
        var aiDisable = new ConfigureAiBody(false);

        var probes = new[]
        {
            (
                Response: await ApiPostAsync(
                    anonymous, auditPath, auditBody,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 401
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, auditPath, auditBody,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    biller, auditPath, auditBody,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    administrator, auditPath, auditBody,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    supervisor, auditPath,
                    new AuditPacketBody("M3-CASE", "payer_audit", "Synthetic payer"),
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    supervisor, corpusPath, corpusBody,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    coordinator, aiPath, aiEnable,
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 403
            ),
            (
                Response: await ApiPostAsync(
                    supervisor, auditPath, auditBody,
                    null, "0"),
                Status: 400
            ),
            (
                Response: await ApiPostAsync(
                    administrator, corpusPath, corpusBody,
                    "M4-BOUNDARY-PROBE", null),
                Status: 428
            ),
            (
                Response: await ApiPostAsync(
                    administrator, aiPath, aiEnable,
                    "M4-BOUNDARY-PROBE", "1"),
                Status: 409
            ),
            (
                Response: await ApiPostAsync(
                    administrator, corpusPath,
                    new CorpusImportBody("../untrusted"),
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 400
            ),
            (
                Response: await ApiPostAsync(
                    administrator, aiPath,
                    new ConfigureAiBody(null),
                    "M4-BOUNDARY-PROBE", "0"),
                Status: 400
            )
        };

        foreach (var probe in probes)
            Check(
                (int)probe.Response.Status == probe.Status,
                $"Expected {probe.Status}; received " +
                $"{(int)probe.Response.Status}: " +
                probe.Response.Body);

        Check(await Count(admin,
            "SELECT count(*) FROM administrative_boundary_receipt")
            == 0,
            "Unauthorized request persisted a boundary receipt.");

        var policyBefore = await Scalar(admin, """
            SELECT jsonb_agg(
                to_jsonb(p) ORDER BY p.id,p.version
            )::text FROM policy_rule p
            """);

        var blobsBefore = await Count(
            admin, "SELECT count(*) FROM blob");

        var jobsBefore = await Count(
            admin, "SELECT count(*) FROM draft_job");

        var decisionsBefore = await Count(
            admin, "SELECT count(*) FROM draft_decision");

        var eventsBefore = await Count(
            admin, "SELECT count(*) FROM event");

        async Task<JsonElement> Apply(
            HttpClient client,
            string path,
            object body,
            string key,
            int expectedStatus,
            string expectedDisposition)
        {
            var before = await Count(admin,
                "SELECT count(*) FROM administrative_boundary_receipt");

            var responses = await Task.WhenAll(
                Enumerable.Range(0,4)
                    .Select(_ => ApiPostAsync(
                        client, path, body, key, "0")));

            Check(
                responses.All(
                    r => (int)r.Status == expectedStatus),
                "Boundary decision failed: " +
                string.Join(" | ", responses.Select(r =>
                    $"{(int)r.Status}:{r.Body}")));

            Check(
                responses.Select(r => r.Body)
                    .Distinct(StringComparer.Ordinal)
                    .Count() == 1,
                "Boundary replay changed the response.");

            Check(await Count(admin,
                "SELECT count(*) FROM administrative_boundary_receipt")
                == before + 1,
                "Boundary replay duplicated the receipt.");

            using var parsed = JsonDocument.Parse(
                responses[0].Body);

            var root = parsed.RootElement;

            Check(
                root.GetProperty("disposition").GetString()
                    == expectedDisposition &&
                !root.GetProperty("packetBuilt").GetBoolean() &&
                !root.GetProperty("released").GetBoolean() &&
                !root.GetProperty("corpusInstalled").GetBoolean() &&
                !root.GetProperty("aiEnabled").GetBoolean(),
                "Boundary incorrectly reported a deferred effect.");

            return root.Clone();
        }

        var audit = await Apply(
            supervisor,
            auditPath,
            auditBody,
            "M4-AUDIT-PACKET",
            501,
            "audit_export_deferred_m7");

        Check(audit.GetProperty("auditChainValid").GetBoolean(),
            "Audit integrity preflight failed.");

        await Apply(
            administrator,
            corpusPath,
            corpusBody,
            "M4-CORPUS-IMPORT",
            501,
            "corpus_installation_deferred");

        await Apply(
            administrator,
            aiPath,
            aiEnable,
            "M4-AI-ENABLE",
            409,
            "ai_enablement_blocked_m4");

        await Apply(
            administrator,
            aiPath,
            aiDisable,
            "M4-AI-DISABLE",
            200,
            "ai_disabled_confirmed");

        var changedCorpus = await ApiPostAsync(
            administrator,
            corpusPath,
            new CorpusImportBody(new string('b',64)),
            "M4-CORPUS-IMPORT",
            "0");

        var changedAi = await ApiPostAsync(
            administrator,
            aiPath,
            aiDisable,
            "M4-AI-ENABLE",
            "0");

        var crossOperation = await ApiPostAsync(
            administrator,
            aiPath,
            aiDisable,
            "M4-CORPUS-IMPORT",
            "0");

        Check(
            changedCorpus.Status == HttpStatusCode.Conflict &&
            changedAi.Status == HttpStatusCode.Conflict &&
            crossOperation.Status == HttpStatusCode.Conflict,
            "Conflicting administrative replay accepted.");

        // Reauthorize even an exact previously retained
        // request when its assignment has been withdrawn.
        await Execute(admin, """
            UPDATE assignment
            SET "end" = clock_timestamp()
            WHERE id = 'M4-AUDIT-EXPORT-SCOPE'
            """);

        var revoked = await ApiPostAsync(
            supervisor,
            auditPath,
            auditBody,
            "M4-AUDIT-PACKET",
            "0");

        Check(revoked.Status == HttpStatusCode.Forbidden,
            "Withdrawn audit assignment permitted replay.");

        using var status = await administrator.GetAsync(
            "/status");

        using var statusJson = JsonDocument.Parse(
            await status.Content.ReadAsStringAsync());

        Check(
            status.StatusCode == HttpStatusCode.OK &&
            !statusJson.RootElement
                .GetProperty("ai_enabled").GetBoolean() &&
            statusJson.RootElement
                .GetProperty("model_digest").ValueKind ==
                    JsonValueKind.Null,
            "Administrative request changed disabled AI state.");

        Check(
            Equals(policyBefore, await Scalar(admin, """
                SELECT jsonb_agg(
                    to_jsonb(p) ORDER BY p.id,p.version
                )::text FROM policy_rule p
                """)) &&
            blobsBefore == await Count(
                admin, "SELECT count(*) FROM blob") &&
            jobsBefore == await Count(
                admin, "SELECT count(*) FROM draft_job") &&
            decisionsBefore == await Count(
                admin, "SELECT count(*) FROM draft_decision") &&
            eventsBefore == await Count(
                admin, "SELECT count(*) FROM event"),
            "Deferred operation produced prohibited business effects.");

        Check(await True(admin, """
            SELECT count(*) = 4
            FROM administrative_boundary_receipt
            """),
            "Unexpected administrative receipt count.");

        Check(await True(admin, """
            SELECT count(*) = 1
            FROM audit_event
            WHERE action =
                'administrative_boundary_audit_export_deferred_m7'
              AND actor_id = 'M3-REVIEWER'
              AND purpose = 'audit'
              AND target_id = 'DEMO-001'
            """),
            "Audit preflight attribution incorrect.");

        Check(await True(admin, """
            SELECT count(*) = 3
            FROM audit_event
            WHERE actor_id = 'M4-BOUNDARY-ADMIN'
              AND purpose = 'administration'
              AND action IN (
                  'administrative_boundary_corpus_installation_deferred',
                  'administrative_boundary_ai_enablement_blocked_m4',
                  'administrative_boundary_ai_disabled_confirmed')
            """),
            "Administrative decision attribution incorrect.");

        Check(await True(admin, """
            SELECT
                NOT has_table_privilege(
                    'eisc_m2_probe',
                    'administrative_boundary_receipt','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe',
                    'administrative_boundary_receipt','DELETE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe',
                    'administrative_boundary_receipt','TRUNCATE')
            """),
            "Runtime can rewrite administrative history.");

        Check(await True(admin,
            "SELECT eisc_verify_audit_chain()"),
            "Administrative boundaries damaged audit chain.");

        // PostgreSQL CHECK expressions must reject NULL
        // as well as false for these mandatory invariants.
        await using var malformedRuntime =
            new NpgsqlConnection(
                Connection(
                    "eisc_m2_probe",
                    RequiredEnvironment(
                        "EISC_M2_DB_PASSWORD")));

        await malformedRuntime.OpenAsync();

        await Execute(malformedRuntime, """
            SELECT set_config(
                'eisc.agency_id','AGY-A',false)
            """);

        var malformedResults = new[]
        {
            "{}",
            """{"PacketBuilt":false,"Released":false}""",
            """
            {
                "PacketBuilt":false,
                "Released":false,
                "CorpusInstalled":false,
                "AiEnabled":null
            }
            """,
            """
            {
                "PacketBuilt":false,
                "Released":false,
                "CorpusInstalled":false,
                "AiEnabled":"false"
            }
            """,
            """
            {
                "PacketBuilt":false,
                "Released":true,
                "CorpusInstalled":false,
                "AiEnabled":false
            }
            """
        };

        foreach (var malformed in malformedResults)
        {
            try
            {
                await RevenueSql(
                    malformedRuntime,
                    """
                    INSERT INTO administrative_boundary_receipt (
                        agency_id,id,actor_id,
                        case_id,operation,request_hash,
                        result_json,created_by,created_at)
                    VALUES (
                        'AGY-A',repeat('c',64),
                        'M4-BOUNDARY-ADMIN',NULL,
                        'configure_ai',repeat('d',64),
                        CAST(@json AS jsonb),
                        'M4-BOUNDARY-ADMIN',
                        clock_timestamp())
                    """,
                    ("json", malformed));

                throw new InvalidOperationException(
                    "Malformed disabled-effect receipt accepted.");
            }
            catch (PostgresException ex)
                when (ex.SqlState == "23514")
            {
                // Database must reject every malformed case.
            }
        }

        Check(await Count(admin,
            "SELECT count(*) FROM administrative_boundary_receipt")
            == 4,
            "Malformed receipt probe changed history.");

        Console.WriteLine(
            "M4_ADMINISTRATIVE_JSON_GUARD_PASS");

        Console.WriteLine("M4_AUDIT_AGENT_BOUNDARY_PASS");
        Console.WriteLine("M4_ADMINISTRATIVE_BOUNDARIES_PASS");
        Console.WriteLine("M4_DEFERRED_EFFECT_ISOLATION_PASS");
        Console.WriteLine("M4_PRIVILEGED_REQUEST_REPLAY_PASS");
    }
}