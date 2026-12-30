using System.Text.Json;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Grants every assignment the closing test needs, as an administrator would.
    private static async Task VerifyCaseAccessAdministrationAsync(
        NpgsqlConnection admin, ScopedEventRepository repository, string caseId)
    {
        const string coordinator = "OSC-001", reviewer = "R34-REVIEWER";
        const string issuer = "R34-ACCESS-ADMIN", selfIssuer = "R34-ACCESS-SELF";

        await Execute(admin, $$"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES ('AGY-A','{{issuer}}-PERSON','staff',true,'Synthetic administrator','TEST',clock_timestamp());
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES ('AGY-A','{{issuer}}','{{issuer}}-PERSON','r34-access-admin',ARRAY['admin'],'synthetic','synthetic','TEST',clock_timestamp());
            -- A second account of the coordinator's own person.
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            SELECT 'AGY-A','{{selfIssuer}}',person_id,'r34-access-self',ARRAY['admin','supervisor'],'synthetic','synthetic','TEST',clock_timestamp()
            FROM user_account WHERE agency_id='AGY-A' AND id='{{coordinator}}';
            """);

        RepositoryIdentity As(string actor) => new("AGY-A", actor, "administration");
        string Id() => Guid.NewGuid().ToString("N");

        async Task<JsonElement> Grant(string scope, string account, string? id = null,
            string by = issuer, string target = "") =>
            JsonSerializer.Deserialize<JsonElement>(await repository.GrantCaseAccessAsync(
                As(by), target.Length == 0 ? caseId : target, id ?? Id(), scope, account));

        async Task<string?> Current(string scope, string target)
        {
            var view = JsonSerializer.Deserialize<JsonElement>(
                await repository.ReadCaseAccessAsync(As(issuer), target));
            return view.GetProperty("assignments").EnumerateArray()
                .Where(a => a.GetProperty("scope").GetString() == scope)
                .Select(a => a.GetProperty("id").GetString()).SingleOrDefault();
        }

        // Only an independent administrator, only these scopes, only eligible accounts.
        await Reject<UnauthorizedAccessException>(() => repository.ReadCaseAccessAsync(As(coordinator), caseId));
        await Reject<UnauthorizedAccessException>(() => Grant("transition", coordinator, by: coordinator));
        await Reject<UnauthorizedAccessException>(() => Grant("transition", coordinator, by: reviewer));
        await Reject<UnauthorizedAccessException>(() => Grant("transition", coordinator, by: selfIssuer));
        await Reject<UnauthorizedAccessException>(() => Grant("transition", coordinator, target: "R34-MISSING"));
        await Reject<ArgumentException>(() => Grant("events", coordinator));
        await Reject<InvalidOperationException>(() => Grant("consents", coordinator));
        await Reject<ArgumentException>(() => Grant("transition", coordinator, id: "not-an-id"));
        await Reject<InvalidOperationException>(() => Grant("transition", reviewer));
        await Reject<InvalidOperationException>(() => Grant("documents_review", coordinator));
        await Reject<InvalidOperationException>(() => Grant("documents_review", selfIssuer));
        await Reject<InvalidOperationException>(() => Grant("coordination_assignment", coordinator));
        await Reject<InvalidOperationException>(() => Grant("coordination_assignment", selfIssuer));
        await Reject<InvalidOperationException>(() => Grant("audit_export", coordinator));
        await Reject<InvalidOperationException>(() => Grant("audit_export", selfIssuer));

        Check(await True(admin, """
            SELECT NOT has_table_privilege('eisc_runtime','assignment','UPDATE')
                AND NOT has_table_privilege('eisc_runtime','assignment','DELETE')
                AND NOT has_function_privilege('eisc_runtime','eisc_case_access_view(text,text,timestamptz)','EXECUTE')
                AND NOT has_function_privilege('eisc_packet_operator','eisc_case_access_grant(text,text,text,text,text)','EXECUTE')
                AND NOT EXISTS (SELECT 1 FROM assignment WHERE id LIKE 'access-%')
            """), "Unexpected case access privileges or rejected grant persisted.");

        // Grant once, repeat exactly, end once, then grant again.
        var first = Id();
        await Grant("transition", coordinator, first);
        await Grant("transition", coordinator, first);
        await Reject<InvalidOperationException>(() => Grant("staffing", coordinator, first));
        await Reject<InvalidOperationException>(() => Grant("transition", coordinator));
        Check(await Current("transition", caseId) == "access-" + first, "Case access was not granted.");

        await Reject<UnauthorizedAccessException>(() =>
            repository.EndCaseAccessAsync(As(coordinator), caseId, "access-" + first));
        for (var run = 0; run < 2; run++)
            await repository.EndCaseAccessAsync(As(issuer), caseId, "access-" + first);
        await Grant("transition", coordinator, first);
        Check(await Current("transition", caseId) is null, "A retry restored ended case access.");

        // A supervisor can also be given the consent dates of service starts.
        var consentAccess = Id();
        await Grant("consents", reviewer, consentAccess);
        Check(await Current("consents", caseId) == "access-" + consentAccess, "Consent evidence was not granted.");
        await repository.EndCaseAccessAsync(As(issuer), caseId, "access-" + consentAccess);

        // Other assignments, such as the coordinator's basic access, stay out of reach.
        var basic = (string)(await Scalar(admin, """
            SELECT id FROM assignment WHERE case_id=@case AND scope='events' AND role='coordinator' LIMIT 1
            """, ("case", caseId)))!;
        await Reject<UnauthorizedAccessException>(() =>
            repository.EndCaseAccessAsync(As(issuer), caseId, basic));

        await Grant("transition", coordinator);
        await Grant("staffing", coordinator);
        await Grant("transition", coordinator, target: "R34-AMBIG");
        foreach (var target in new[] { caseId, "R34-AMBIG" })
            if (await Current("documents_review", target) is null)
                await Grant("documents_review", reviewer, target: target);

        // Coverage and reassignment belong to an independent supervisor, and end the same way.
        var coverage = Id();
        await Grant("coordination_assignment", reviewer, coverage);
        Check(await Current("coordination_assignment", caseId) == "access-" + coverage,
            "Coverage and reassignment access was not granted.");
        await repository.EndCaseAccessAsync(As(issuer), caseId, "access-" + coverage);

        // A reviewer may export a closed case, which nothing else can be granted on.
        var export = Id();
        await Execute(admin, $"ALTER TABLE \"case\" DISABLE TRIGGER USER; UPDATE \"case\" SET status='closed' WHERE id='{caseId}'");
        await Reject<InvalidOperationException>(() => Grant("documents_review", ExportReviewer));
        await Reject<InvalidOperationException>(() => Grant("audit_export", coordinator));
        await Grant("audit_export", reviewer, export);
        await Execute(admin, $"UPDATE \"case\" SET status='open' WHERE id='{caseId}'; ALTER TABLE \"case\" ENABLE TRIGGER USER");
        Check(await Current("audit_export", caseId) == "access-" + export, "Export access was not granted.");
        await repository.EndCaseAccessAsync(As(issuer), caseId, "access-" + export);

        // Billing goes to an active biller, its review to an independent supervisor.
        await Execute(admin, """
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES ('AGY-A','R34-BILLER-PERSON','staff',true,'Synthetic biller','TEST',clock_timestamp());
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES ('AGY-A','R34-BILLER','R34-BILLER-PERSON','r34-biller',ARRAY['biller'],'synthetic','synthetic','TEST',clock_timestamp());
            """);
        await Reject<InvalidOperationException>(() => Grant("billing", reviewer));
        await Reject<InvalidOperationException>(() => Grant("billing", coordinator));
        await Reject<InvalidOperationException>(() => Grant("billing_review", coordinator));
        await Reject<InvalidOperationException>(() => Grant("billing_review", "R34-BILLER"));
        Check(JsonSerializer.Deserialize<JsonElement>(await repository.ReadCaseAccessAsync(As(issuer), caseId))
            .GetProperty("billers").EnumerateArray().Any(b => b.GetString() == "R34-BILLER"),
            "The biller is not offered.");
        foreach (var (scope, account) in new[] { ("billing", "R34-BILLER"), ("billing_review", reviewer) })
        {
            var id = Id();
            await Grant(scope, account, id);
            Check(await Current(scope, caseId) == "access-" + id, scope + " access was not granted.");
        }

        await VerifyEvaluationCaseAccessAsync(admin, repository, caseId, issuer, reviewer);

        Check(await True(admin, $"""
            SELECT count(*) FILTER (WHERE action='case_access_granted')
                    = (SELECT count(*) FROM assignment WHERE id LIKE 'access-%')
                AND count(*) FILTER (WHERE action='case_access_ended')=5
                AND (SELECT bool_and(approver_id='{issuer}' AND created_by='{issuer}')
                    FROM assignment WHERE id LIKE 'access-%')
                AND eisc_verify_audit_chain()
            FROM audit_event WHERE target_kind='case_assignment'
            """), "Case access audit is incomplete.");

        Console.WriteLine("M5_CASE_ACCESS_ADMINISTRATION_PASS");
    }

    // Evaluation goes to active evaluators other than the coordinator's own
    // person. The access opens and closes their queue.
    private static async Task VerifyEvaluationCaseAccessAsync(
        NpgsqlConnection admin, ScopedEventRepository repository, string caseId,
        string issuer, string reviewer)
    {
        const string evaluator = "R34-EVALUATOR", second = "R34-EVALUATOR-2";
        var administrator = new RepositoryIdentity("AGY-A", issuer, "administration");

        await Execute(admin, $"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            SELECT 'AGY-A',id||'-PERSON','staff',false,'Synthetic evaluator','TEST',clock_timestamp()
            FROM (VALUES ('{evaluator}'),('{second}'),('R34-EVAL-DISABLED')) x(id);
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,disabled_at,created_by,created_at)
            SELECT 'AGY-A',id,coalesce(person,id||'-PERSON'),lower(id),ARRAY['evaluator'],'synthetic','synthetic',
                CASE WHEN id='R34-EVAL-DISABLED' THEN clock_timestamp() END,'TEST',clock_timestamp()
            FROM (VALUES ('{evaluator}',NULL),('{second}',NULL),('R34-EVAL-DISABLED',NULL),
                ('R34-EVAL-SELF',(SELECT person_id FROM user_account WHERE agency_id='AGY-A' AND id='OSC-001'))) x(id,person);
            """);

        async Task<string> Grant(string account)
        {
            var id = Guid.NewGuid().ToString("N");
            await repository.GrantCaseAccessAsync(administrator, caseId, id, "evaluation", account);
            return "access-" + id;
        }

        async Task<bool> InQueue(string account) =>
            JsonSerializer.SerializeToElement(await repository.ReadEvaluationQueueAsync(
                    new RepositoryIdentity("AGY-A", account, "evaluation")))
                .GetProperty("cases").EnumerateArray()
                .Any(item => item.GetProperty("caseId").GetString() == caseId);

        foreach (var ineligible in new[] { "OSC-001", reviewer, "R34-EVAL-DISABLED",
                      "R34-EVAL-SELF", "R34-MISSING" })
            await Reject<InvalidOperationException>(() => Grant(ineligible));

        var offered = JsonSerializer.Deserialize<JsonElement>(
                await repository.ReadCaseAccessAsync(administrator, caseId))
            .GetProperty("evaluators").EnumerateArray().Select(item => item.GetString()).ToArray();
        Check(offered.Contains(evaluator) && offered.Contains(second) &&
            !offered.Any(item => item!.StartsWith("R34-EVAL-", StringComparison.Ordinal)),
            "The wrong evaluators are offered.");

        // An evaluation team can have several people, each with one assignment.
        Check(!await InQueue(evaluator), "Evaluation access existed before the grant.");
        var assignment = await Grant(evaluator);
        await Grant(second);
        await Reject<InvalidOperationException>(() => Grant(evaluator));
        Check(await InQueue(evaluator) && await InQueue(second), "Evaluation access was not granted.");

        await repository.EndCaseAccessAsync(administrator, caseId, assignment);
        Check(!await InQueue(evaluator) && await InQueue(second), "Evaluation access was not ended alone.");
    }
}
