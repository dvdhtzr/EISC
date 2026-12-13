using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class DraftWorkflowPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE draft_job (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                event_id text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                FOREIGN KEY (agency_id,case_id,event_id)
                    REFERENCES event(agency_id,case_id,id),

                FOREIGN KEY (agency_id,created_by)
                    REFERENCES user_account(agency_id,id),

                CHECK (length(id) BETWEEN 1 AND 200)
            );

            -- M4 records only terminal AI-disabled decisions.
            -- Admission rejection does not create a queue entry.
            CREATE TABLE draft_decision (
                agency_id text NOT NULL,
                id text NOT NULL,
                job_id text NULL,
                disposition text NOT NULL,
                reason text NOT NULL,
                request_hash text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (agency_id,job_id),

                FOREIGN KEY (agency_id,job_id)
                    REFERENCES draft_job(agency_id,id),

                FOREIGN KEY (agency_id,created_by)
                    REFERENCES user_account(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{64}$'),

                CHECK (request_hash ~ '^[0-9a-f]{64}$'),

                CHECK (reason = 'ai_disabled'),

                CHECK (
                    (disposition = 'admission_rejected'
                        AND job_id IS NULL)
                    OR
                    (disposition = 'dropped'
                        AND job_id IS NOT NULL)
                )
            );

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'draft_job','draft_decision'
                ]
                LOOP
                    EXECUTE format(
                        'ALTER TABLE %I ENABLE ROW LEVEL SECURITY',
                        relation_name);

                    EXECUTE format(
                        'ALTER TABLE %I FORCE ROW LEVEL SECURITY',
                        relation_name);

                    EXECUTE format(
                        'CREATE POLICY tenant_scope ON %I
                         USING (
                            agency_id = current_setting(
                                ''eisc.agency_id'', true))
                         WITH CHECK (
                            agency_id = current_setting(
                                ''eisc.agency_id'', true))',
                        relation_name);

                    EXECUTE format(
                        'CREATE TRIGGER history_no_update_delete
                         BEFORE UPDATE OR DELETE ON %I
                         FOR EACH ROW EXECUTE FUNCTION
                         eisc_reject_history_change()',
                        relation_name);

                    EXECUTE format(
                        'CREATE TRIGGER history_no_truncate
                         BEFORE TRUNCATE ON %I
                         FOR EACH STATEMENT EXECUTE FUNCTION
                         eisc_reject_history_change()',
                        relation_name);
                END LOOP;
            END;
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE draft_decision;
            DROP TABLE draft_job;
            """);
    }
}