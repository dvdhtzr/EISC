using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214150000_StaffingDeliveryReports")]
public sealed class StaffingDeliveryReports : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE staffing_delivery_report (
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{64}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                offer_revision integer NOT NULL CHECK (offer_revision>0),
                provider_id text NOT NULL,
                operation text NOT NULL CHECK (operation IN (
                    'provider_commitment','plan_start',
                    'missed_start','reported_start')),
                evidence_event_id text NOT NULL,
                request_hash text NOT NULL
                    CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL
                    CHECK (jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,service_id,version),
                UNIQUE (agency_id,evidence_event_id),
                FOREIGN KEY (agency_id,case_id,service_id)
                    REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY (agency_id,service_id,offer_revision)
                    REFERENCES staffing_action(agency_id,service_id,revision),
                FOREIGN KEY (agency_id,case_id,evidence_event_id)
                    REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY (agency_id,provider_id)
                    REFERENCES person(agency_id,id)
            );

            ALTER TABLE staffing_delivery_report ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staffing_delivery_report FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON staffing_delivery_report
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON staffing_delivery_report
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON staffing_delivery_report
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_delivery_offer()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path=pg_catalog,public,pg_temp
                AS $$
                BEGIN
                    IF NOT EXISTS (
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

            CREATE TRIGGER delivery_offer_guard
                BEFORE INSERT ON staffing_delivery_report
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_delivery_offer();

            REVOKE ALL ON staffing_delivery_report FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Delivery report history must be retained.");
}
