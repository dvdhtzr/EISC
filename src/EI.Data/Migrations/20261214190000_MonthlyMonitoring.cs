using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214190000_MonthlyMonitoring")]
public sealed class MonthlyMonitoring : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE monthly_monitoring (
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{64}$'),
                case_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                report_month date NOT NULL
                    CHECK (extract(day from report_month)=1),
                contact_outcome text NOT NULL CHECK (
                    contact_outcome IN ('conversation','attempt')),
                evidence_event_id text NOT NULL,
                request_hash text NOT NULL
                    CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL
                    CHECK (jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,case_id,version),
                UNIQUE (agency_id,evidence_event_id),
                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,case_id,evidence_event_id)
                    REFERENCES event(agency_id,case_id,id)
            );

            ALTER TABLE monthly_monitoring ENABLE ROW LEVEL SECURITY;
            ALTER TABLE monthly_monitoring FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON monthly_monitoring
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON monthly_monitoring
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON monthly_monitoring
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_monthly_monitoring()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path=pg_catalog,public,pg_temp
                AS $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM event e
                        WHERE e.agency_id=NEW.agency_id
                          AND e.case_id=NEW.case_id
                          AND e.id=NEW.evidence_event_id
                          AND e.kind='monthly_monitoring_' ||
                              NEW.contact_outcome
                    ) THEN
                        RAISE EXCEPTION
                            'Exact monthly monitoring source required';
                    END IF;

                    RETURN NEW;
                END;
                $$;

            CREATE TRIGGER monthly_monitoring_guard
                BEFORE INSERT ON monthly_monitoring
                FOR EACH ROW
                EXECUTE FUNCTION eisc_guard_monthly_monitoring();

            REVOKE ALL ON monthly_monitoring FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Monthly monitoring history must be retained.");
}
