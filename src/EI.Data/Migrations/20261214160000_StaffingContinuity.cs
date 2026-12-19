using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214160000_StaffingContinuity")]
public sealed class StaffingContinuity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE staffing_delivery_report
                ALTER COLUMN offer_revision DROP NOT NULL,
                ALTER COLUMN provider_id DROP NOT NULL;

            ALTER TABLE staffing_delivery_report
                DROP CONSTRAINT staffing_delivery_report_operation_check;

            ALTER TABLE staffing_delivery_report
                ADD CONSTRAINT staffing_delivery_operation
                CHECK (operation IN (
                    'provider_commitment','plan_start',
                    'missed_start','reported_start',
                    'provider_departure','interruption',
                    'reported_resume'));

            ALTER TABLE staffing_delivery_report
                ADD CONSTRAINT staffing_delivery_scope
                CHECK (
                    (
                        offer_revision IS NULL AND
                        provider_id IS NULL AND
                        operation IN (
                            'provider_departure',
                            'interruption',
                            'reported_resume')
                    )
                    OR
                    (
                        offer_revision IS NOT NULL AND
                        provider_id IS NOT NULL AND
                        operation IN (
                            'provider_commitment',
                            'plan_start','missed_start',
                            'reported_start',
                            'provider_departure')
                    )
                );

            CREATE OR REPLACE FUNCTION eisc_guard_delivery_offer()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path=pg_catalog,public,pg_temp
                AS $$
                BEGIN
                    IF NEW.offer_revision IS NOT NULL
                       AND NOT EXISTS (
                        SELECT 1 FROM staffing_action a
                        WHERE a.agency_id=NEW.agency_id
                          AND a.case_id=NEW.case_id
                          AND a.service_id=NEW.service_id
                          AND a.revision=NEW.offer_revision
                          AND a.provider_id=NEW.provider_id
                          AND a.operation='record_offer'
                          AND a.offer_json IS NOT NULL
                    ) THEN
                        RAISE EXCEPTION 'Exact structured offer required';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM event e
                        WHERE e.agency_id=NEW.agency_id
                          AND e.case_id=NEW.case_id
                          AND e.id=NEW.evidence_event_id
                          AND e.kind='staffing_delivery_' || NEW.operation
                    ) THEN
                        RAISE EXCEPTION 'Matching delivery source required';
                    END IF;

                    RETURN NEW;
                END;
                $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Service continuity history must be retained.");
}
