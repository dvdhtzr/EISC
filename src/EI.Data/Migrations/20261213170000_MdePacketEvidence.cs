using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261213170000_MdePacketEvidence")]
public sealed class MdePacketEvidence : Migration
{
    private const string OriginalKinds = """
        'signed_health_evidence',
        'written_opt_out',
        'verified_first_visit',
        'verified_change_request',
        'verified_prior_visit',
        'verified_cpse_notification',
        'verified_packet_transfer',
        'verified_ei_closure'
        """;

    private const string PacketKinds = """
        'mde_submission_checklist',
        'mde_signed_evaluation_consent',
        'mde_eihub_summary',
        'mde_report',
        'mde_summary'
        """;

    private static string Constraints(bool expanded)
    {
        var allKinds = OriginalKinds +
            (expanded ? "," + PacketKinds : "");

        var caseKinds =
            "'signed_health_evidence','written_opt_out'" +
            (expanded ? "," + PacketKinds : "");

        return $"""
            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN ({allKinds}));

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (
                    (
                        kind IN (
                            'verified_first_visit',
                            'verified_change_request',
                            'verified_prior_visit',
                            'verified_packet_transfer')
                        AND service_id IS NOT NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN (
                            'verified_cpse_notification',
                            'verified_ei_closure')
                        AND service_id IS NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN ({caseKinds})
                        AND service_id IS NULL
                    )
                );
            """;
    }

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql(Constraints(true));

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql(Constraints(false));
}
