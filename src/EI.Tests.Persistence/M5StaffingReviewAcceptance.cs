using System.Text;
using EI.Blobs;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5StaffingReviewAsync(
        NpgsqlConnection admin,string password,
        string timingSource,string deliverySource)
    {
        var reviewerPassword=Guid.NewGuid().ToString("N");

        var directory=Path.Combine(
            Path.GetTempPath(),
            "eisc-staffing-review-"+Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);

        try
        {
            // Dedicated, disposable synthetic reviewer login.
            // The existing independently enrolled supervisor is
            // reused; the report author is OSC-001.
            await Execute(admin,$"""
                CREATE ROLE eisc_staffing_review_probe LOGIN
                    NOSUPERUSER NOCREATEDB NOCREATEROLE
                    NOREPLICATION NOBYPASSRLS
                    PASSWORD '{reviewerPassword}';

                GRANT eisc_packet_operator
                    TO eisc_staffing_review_probe;

                INSERT INTO mde_packet_principal(
                    login_name,agency_id,actor_id)
                VALUES (
                    'eisc_staffing_review_probe',
                    'AGY-A','M5-EVAL-REVIEWER');
                """);

            using var store=new LocalBlobStore(
                new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),
                RequiredEnvironment("EISC_M2_BLOB_SECRET"));

            await store.ProvisionBucketsAsync();

            var reviewer=new PacketDocumentClient(
                Connection(
                    "eisc_staffing_review_probe",reviewerPassword),
                store);

            var runtime=new PacketDocumentClient(
                Connection("eisc_m2_probe",password),store);

            async Task Denied(Func<Task> action)
            {
                try
                {
                    await action();
                }
                catch (PostgresException error)
                    when (error.SqlState=="42501")
                {
                    return;
                }

                throw new InvalidOperationException(
                    "Independent review authorization bypass.");
            }

            var missing=Path.Combine(directory,"not-present.pdf");

            // Authorization is checked before opening
            // the supplied local source file.
            await Denied(()=>runtime.ReviewStaffingReportAsync(
                "DEMO-001","SVC-SPCH-001",timingSource,
                "parent_signature",Guid.NewGuid().ToString("N"),0,
                missing,Path.Combine(directory,"runtime-copy.pdf"),
                (_,_)=>throw new InvalidOperationException(
                    "Unauthorized reviewer callback.")));

            await Denied(()=>reviewer.ReviewStaffingReportAsync(
                "UNASSIGNED","SVC-SPCH-001",timingSource,
                "parent_signature",Guid.NewGuid().ToString("N"),0,
                missing,Path.Combine(directory,"wrong-case-copy.pdf"),
                (_,_)=>throw new InvalidOperationException(
                    "Cross-case reviewer callback.")));

            await Execute(admin,"""
                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,role,scope,
                    "start",approver_id,created_by,created_at)
                SELECT
                    'AGY-A','M5-STAFFING-REVIEW-CONSENT','DEMO-001',
                    'M5-EVAL-REVIEWER','supervisor','consents',
                    clock_timestamp(),'OSC-001',
                    'SYNTHETIC-TEST',clock_timestamp()
                WHERE NOT EXISTS (
                    SELECT 1 FROM assignment
                    WHERE agency_id='AGY-A'
                      AND case_id='DEMO-001'
                      AND agency_user_id='M5-EVAL-REVIEWER'
                      AND role='supervisor' AND scope='consents'
                      AND "start"<=clock_timestamp()
                      AND ("end" IS NULL OR "end">clock_timestamp()));
                """);

            async Task Review(
                string service,string target,string kind)
            {
                var source=Path.Combine(directory,kind+"-original.pdf");

                // Synthetic byte-integrity fixture only.
                // No actual clinical document is used.
                await File.WriteAllBytesAsync(source,
                    Encoding.UTF8.GetBytes(
                        "%PDF-1.4\n% Synthetic evidence: "+kind+"\n%%EOF\n"));

                var id=Guid.NewGuid().ToString("N");

                var result=await reviewer.ReviewStaffingReportAsync(
                    "DEMO-001",service,target,kind,id,0,
                    source,Path.Combine(directory,kind+"-copy.pdf"),
                    (report,hash)=>
                    {
                        Check(report.Contains(target,StringComparison.Ordinal) &&
                            hash.Length==64,
                            "Exact review target or source hash missing.");

                        return ("verified",
                            "Synthetic independent source review.");
                    });

                Check(result==id,"Independent review receipt changed.");

                var replay=await reviewer.ReviewStaffingReportAsync(
                    "DEMO-001",service,target,kind,id,0,
                    source,Path.Combine(directory,kind+"-replay.pdf"),
                    (_,_)=>("verified",
                        "Synthetic independent source review."));

                Check(replay==id,"Independent review replay changed.");
            }

            foreach (var kind in new[]
            {
                "parent_signature","written_consent",
                "projected_initiation","device_applicability"
            })
                await Review("SVC-SPCH-001",timingSource,kind);

            await Review("SVC-SI-001",deliverySource,"delivery");

            Check(await True(admin,"""
                SELECT
                    (SELECT count(*) FROM staffing_report_review
                     WHERE agency_id='AGY-A'
                       AND case_id='DEMO-001')=5
                    AND NOT has_table_privilege(
                        'eisc_runtime','staffing_report_review','INSERT')
                    AND NOT has_table_privilege(
                        'eisc_runtime','staffing_report_review','UPDATE')
                    AND NOT has_table_privilege(
                        'eisc_runtime','staffing_report_review','DELETE')
                    AND NOT has_table_privilege(
                        'eisc_runtime','staffing_report_review','TRUNCATE')
                    AND NOT has_table_privilege(
                        'eisc_staffing_review_probe',
                        'staffing_report_review','INSERT')
                """),
                "Independent review boundary or replay count changed.");

            Console.WriteLine("M5_R32D2_INDEPENDENT_REVIEW_PASS");
        }
        finally
        {
            await Execute(admin,"""
                DELETE FROM mde_packet_principal
                WHERE login_name='eisc_staffing_review_probe';

                DROP ROLE IF EXISTS eisc_staffing_review_probe;
                """);

            Directory.Delete(directory,true);
        }
    }
}
