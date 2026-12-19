using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214130000_StructuredStaffingReports")]
public sealed class StructuredStaffingReports : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE staffing_action ADD COLUMN offer_json jsonb;
            ALTER TABLE staffing_action ADD CONSTRAINT staffing_offer_shape
                CHECK (offer_json IS NULL OR
                    (operation='record_offer' AND jsonb_typeof(offer_json)='object'));

            CREATE TABLE staffing_preference (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                evidence_event_id text NOT NULL,
                request_hash text NOT NULL CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL CHECK (jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,service_id,version),
                UNIQUE (agency_id,evidence_event_id),
                FOREIGN KEY (agency_id,case_id,service_id)
                    REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY (agency_id,case_id,evidence_event_id)
                    REFERENCES event(agency_id,case_id,id),
                CHECK (id ~ '^[0-9a-f]{64}$')
            );
            ALTER TABLE staffing_preference ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staffing_preference FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON staffing_preference
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON staffing_preference
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON staffing_preference
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON staffing_preference FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Structured staffing history must be retained.");
}
