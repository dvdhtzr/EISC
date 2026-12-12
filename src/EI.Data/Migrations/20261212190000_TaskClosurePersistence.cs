using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class TaskClosurePersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE task_close_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                task_id text NOT NULL,
                event_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (agency_id,task_id),
                UNIQUE (agency_id,event_id),

                FOREIGN KEY (agency_id,task_id)
                    REFERENCES task(agency_id,id),

                FOREIGN KEY (agency_id,case_id,event_id)
                    REFERENCES event(agency_id,case_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object'),
                CHECK (actor_id = created_by)
            );

            ALTER TABLE task_close_receipt
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE task_close_receipt
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON task_close_receipt
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id', true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id', true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON task_close_receipt
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON task_close_receipt
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();

            -- A task status may change only when its immutable
            -- closure receipt exists in the same transaction.
            CREATE FUNCTION eisc_guard_task_closure()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF OLD.kind <> 'coordinator_followup'
                   OR OLD.status <> 'open'
                   OR OLD.closing_evidence_event_id IS NOT NULL
                   OR NEW.status <> 'closed'
                   OR NEW.closing_evidence_event_id IS NULL
                   OR (
                       to_jsonb(OLD) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   ) IS DISTINCT FROM (
                       to_jsonb(NEW) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   )
                THEN
                    RAISE EXCEPTION
                        'Invalid task closure transition'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM task_close_receipt r
                    WHERE r.agency_id = OLD.agency_id
                      AND r.case_id = OLD.case_id
                      AND r.task_id = OLD.id
                      AND r.actor_id = OLD.owner_id
                      AND r.event_id =
                          NEW.closing_evidence_event_id
                )
                THEN
                    RAISE EXCEPTION
                        'Immutable closure receipt required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER task_closure_guard
                BEFORE UPDATE ON task
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_task_closure();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER task_closure_guard ON task;
            DROP FUNCTION eisc_guard_task_closure();
            DROP TABLE task_close_receipt;
            """);
    }
}