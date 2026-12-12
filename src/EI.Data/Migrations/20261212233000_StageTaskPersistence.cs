using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class StageTaskPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE stage_task_request (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                operation text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,case_id,operation),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (
                    operation IN (
                        'start_referral_clock',
                        'assign_health_followup')),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            ALTER TABLE stage_task_request
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE stage_task_request
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON stage_task_request
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON stage_task_request
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON stage_task_request
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM stage_task_request)
                THEN
                    RAISE EXCEPTION
                        'Stage task history must be preserved';
                END IF;
            END;
            $$;

            DROP TABLE stage_task_request;
            """);
    }
}