using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EI.Agents;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM4DocumentationAsync(
        NpgsqlConnection admin,
        string password)
    {
        // This is an additional disposable synthetic event.
        // Do not replace or overwrite historical E01.
        // Run after the existing M2/M3 scenarios.

        await Execute(admin,
            """
            UPDATE user_account
            SET disabled_at = NULL,
                argon2_hash = 'DISPOSABLE-TEST-ONLY',
                totp_secret = 'DISPOSABLE-TEST-ONLY'
            WHERE id = 'OSC-001';
            """);

        try
        {
            using var key = RSA.Create(2048);

            var certificateRequest = new CertificateRequest(
                "CN=EISC M4 synthetic coordinator",
                key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            certificateRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature, true));

            var usages = new OidCollection();
            usages.Add(new Oid("1.3.6.1.5.5.7.3.2"));

            certificateRequest.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    usages, true));

            var now = DateTimeOffset.UtcNow;

            using var certificate =
                certificateRequest.CreateSelfSigned(
                    now.AddMinutes(-5),
                    now.AddHours(1));

            var map = new CertificateIdentityMap([
                new ClientCertificateBinding(
                    certificate.GetCertHashString(
                        HashAlgorithmName.SHA256),
                    "OSC-001")
            ]);

            var connection =
                Connection("eisc_m2_probe", password);

            var accounts = new ScopedAccountRepository(
                connection, Agency);

            var authenticator =
                new CallContextAuthenticator(map, accounts);

            var context = await authenticator.AuthenticateAsync(
                certificate,
                ToolPurpose.Coordination);

            Check(context.ActorId == "OSC-001",
                "Incorrect authenticated account.");

            Check(context.AgencyId == Agency,
                "Incorrect agency context.");

            await Reject<UnauthorizedAccessException>(
                () => authenticator.AuthenticateAsync(
                    certificate, ToolPurpose.Billing));

            var repository =
                new ScopedEventRepository(connection, Agency);

            var start = new DateTimeOffset(
                2026, 11, 2, 14, 0, 0, TimeSpan.Zero);

            var due = start.AddDays(1);

            var request = new AppendEventRequest(
                CaseId,
                "service_coordination",
                null,
                "live_phone",
                start,
                start.AddMinutes(9),
                [
                    new ConfirmedFact(
                        "F-M4",
                        "Coordinator commits to calling back tomorrow.",
                        "osc")
                ],
                null,
                start,
                null);

            var command = new DocumentationCommand(
                request,
                "M4-SYNTHETIC-FOLLOWUP",
                "new",
                new FollowupCommitment("F-M4", due));

            var eventsBefore = await Count(
                admin, "SELECT count(*) FROM event");

            var tasksBefore = await Count(
                admin, "SELECT count(*) FROM task");

            var original = await DocumentationAgent.ExecuteAsync(
                repository, context, command);

            Check(!original.Replayed,
                "First MAF operation was marked as replay.");

            Check(original.DerivedTaskId is not null,
                "MAF operation did not derive a task.");

            var replay = await DocumentationAgent.ExecuteAsync(
                repository, context, command);

            Check(replay.Replayed,
                "Exact MAF retransmission was not replayed.");

            Check(replay.Event.Id == original.Event.Id &&
                  replay.DerivedTaskId == original.DerivedTaskId,
                "MAF replay changed committed identities.");

            Check(await Count(
                    admin, "SELECT count(*) FROM event")
                  == eventsBefore + 1,
                "MAF operation duplicated the event.");

            Check(await Count(
                    admin, "SELECT count(*) FROM task")
                  == tasksBefore + 1,
                "MAF operation duplicated the task.");

            Check(await Scalar(
                admin,
                """
                SELECT count(*) = 1
                FROM task
                WHERE id = @task
                  AND case_id = 'DEMO-001'
                  AND owner_id = 'OSC-001'
                  AND kind = 'coordinator_followup'
                  AND status = 'open'
                  AND due_at = @due
                  AND deadline_basis = @basis
                """,
                ("task", original.DerivedTaskId!),
                ("due", due),
                ("basis",
                    "event_commitment:" +
                    original.Event.Id + ":F-M4"))
                is true,
                "Persisted follow-up task is incorrect.");

            Check(await Scalar(
                admin,
                """
                SELECT count(*) = 1
                FROM audit_event
                WHERE target_id = @task
                  AND action = 'derive_followup_task'
                  AND actor_id = 'OSC-001'
                  AND purpose = 'coordination'
                """,
                ("task", original.DerivedTaskId!))
                is true,
                "Follow-up audit evidence missing.");

            Check(await True(admin,
                "SELECT eisc_verify_audit_chain()"),
                "M4 workflow damaged the audit chain.");

            Console.WriteLine(
                "M4_MAF_DOCUMENTATION_PERSISTENCE_PASS");

            await VerifyM4DisabledWorkerAsync(
                admin, password, context, original.Event.Id);

            await VerifyM4HttpDocumentationAsync(
                admin, password);
        }
        finally
        {
            await Execute(admin,
                """
                UPDATE user_account
                SET disabled_at = clock_timestamp(),
                    argon2_hash = NULL,
                    totp_secret = NULL
                WHERE id = 'OSC-001';
                """);
        }
    }
}