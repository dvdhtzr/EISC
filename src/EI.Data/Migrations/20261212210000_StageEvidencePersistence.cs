using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class StageEvidencePersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE case_stage_evidence (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                kind text NOT NULL,
                blob_id text NOT NULL,
                event_id text NULL,
                reviewer_id text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,blob_id)
                    REFERENCES blob(agency_id,id),

                FOREIGN KEY (agency_id,case_id,event_id)
                    REFERENCES event(agency_id,case_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (
                    kind IN (
                        'signed_health_evidence',
                        'written_opt_out')
                ),

                CHECK (
                    kind <> 'written_opt_out'
                    OR event_id IS NOT NULL
                ),

                CHECK (created_by = reviewer_id)
            );

            ALTER TABLE case_stage_evidence
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE case_stage_evidence
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON case_stage_evidence
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON case_stage_evidence
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON case_stage_evidence
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE case_stage_evidence;
            """);
    }
}