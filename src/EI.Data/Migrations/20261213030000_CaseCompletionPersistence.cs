using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class CaseCompletionPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN (
                    'signed_health_evidence',
                    'written_opt_out',
                    'verified_first_visit',
                    'verified_change_request',
                    'verified_prior_visit',
                    'verified_cpse_notification',
                    'verified_packet_transfer',
                    'verified_ei_closure'));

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
                        kind IN (
                            'signed_health_evidence',
                            'written_opt_out')
                        AND service_id IS NULL
                    )
                );

            CREATE TABLE case_completion_action (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                stream_id text NOT NULL,
                operation text NOT NULL,
                service_id text NULL,
                evidence_id text NOT NULL,
                event_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (agency_id,case_id,stream_id),
                UNIQUE (agency_id,evidence_id),
                UNIQUE (agency_id,event_id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (
                    agency_id,case_id,service_id)
                    REFERENCES service(
                        agency_id,case_id,id),

                FOREIGN KEY (
                    agency_id,case_id,event_id)
                    REFERENCES event(
                        agency_id,case_id,id),

                FOREIGN KEY (agency_id,evidence_id)
                    REFERENCES case_stage_evidence(
                        agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (
                    (
                        operation = 'link_prior_visit'
                        AND service_id IS NOT NULL
                        AND stream_id = 'visit:' || event_id
                    )
                    OR (
                        operation = 'record_packet_transfer'
                        AND service_id IS NOT NULL
                        AND stream_id = 'packet:' || service_id
                    )
                    OR (
                        operation IN (
                            'record_cpse_notification',
                            'close_ei')
                        AND service_id IS NULL
                        AND stream_id = operation
                    )
                ),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            ALTER TABLE case_completion_action
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE case_completion_action
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON case_completion_action
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON case_completion_action
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON case_completion_action
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE FUNCTION eisc_is_application_runtime()
            RETURNS boolean
            LANGUAGE sql
            STABLE
            SET search_path = pg_catalog, public
            AS $$
                SELECT NOT EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                AND COALESCE(
                    pg_has_role(
                        current_user,
                        to_regrole('eisc_runtime')::oid,
                        'MEMBER'),
                    false)
            $$;

            CREATE FUNCTION eisc_guard_completion_receipt()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM case_stage_evidence e
                    JOIN event v
                      ON v.agency_id = e.agency_id
                     AND v.case_id = e.case_id
                     AND v.id = e.event_id
                     AND v.source_blob_id = e.blob_id
                    JOIN "case" c
                      ON c.agency_id = e.agency_id
                     AND c.id = e.case_id
                    JOIN user_account u
                      ON u.agency_id = e.agency_id
                     AND u.id = e.reviewer_id
                    JOIN blob b
                      ON b.agency_id = e.agency_id
                     AND b.id = e.blob_id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.id = NEW.evidence_id
                      AND e.case_id = NEW.case_id
                      AND e.service_id IS NOT DISTINCT FROM
                          NEW.service_id
                      AND e.event_id = NEW.event_id
                      AND c.assigned_coordinator_id =
                          NEW.actor_id
                      AND e.reviewer_id <> NEW.actor_id
                      AND u.disabled_at IS NULL
                      AND 'supervisor' = ANY(u.roles)
                      AND b.bucket = 'originals'
                      AND b.superseded_at IS NULL
                      AND e.created_at <= NEW.created_at
                      AND v.st_known_at <= NEW.created_at
                      AND v.bt_effective_at <= NEW.created_at
                      AND e.kind = CASE NEW.operation
                          WHEN 'link_prior_visit'
                              THEN 'verified_prior_visit'
                          WHEN 'record_cpse_notification'
                              THEN 'verified_cpse_notification'
                          WHEN 'record_packet_transfer'
                              THEN 'verified_packet_transfer'
                          WHEN 'close_ei'
                              THEN 'verified_ei_closure'
                      END
                      AND v.kind = CASE NEW.operation
                          WHEN 'link_prior_visit'
                              THEN 'therapy_visit'
                          WHEN 'record_cpse_notification'
                              THEN 'cpse_notification_completed'
                          WHEN 'record_packet_transfer'
                              THEN 'cpse_packet_transferred'
                          WHEN 'close_ei'
                              THEN 'ei_closure_approved'
                      END
                      AND NOT EXISTS (
                          SELECT 1 FROM event successor
                          WHERE successor.agency_id = v.agency_id
                            AND successor.case_id = v.case_id
                            AND successor.prev_event_id = v.id)
                )
                THEN
                    RAISE EXCEPTION
                        'Exact independent completion evidence required'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW.operation <> 'link_prior_visit'
                   AND EXISTS (
                       SELECT 1 FROM "case" c
                       WHERE c.agency_id = NEW.agency_id
                         AND c.id = NEW.case_id
                         AND c.status <> 'open')
                THEN
                    RAISE EXCEPTION
                        'Case is not open'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER completion_evidence_guard
                BEFORE INSERT ON case_completion_action
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_completion_receipt();

            CREATE FUNCTION eisc_guard_case_closure()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                IF OLD.status <> 'open'
                   OR NEW.status <> 'closed'
                   OR (to_jsonb(OLD) - 'status')
                       IS DISTINCT FROM
                      (to_jsonb(NEW) - 'status')
                   OR NOT EXISTS (
                       SELECT 1
                       FROM case_completion_action r
                       JOIN case_stage_evidence e
                         ON e.agency_id = r.agency_id
                        AND e.id = r.evidence_id
                       WHERE r.agency_id = OLD.agency_id
                         AND r.case_id = OLD.id
                         AND r.operation = 'close_ei'
                         AND e.kind = 'verified_ei_closure'
                         AND e.case_id = OLD.id
                         AND r.actor_id =
                             OLD.assigned_coordinator_id)
                THEN
                    RAISE EXCEPTION
                        'Verified EI closure receipt required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER verified_case_closure_guard
                BEFORE UPDATE ON "case"
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_case_closure();

            CREATE FUNCTION eisc_guard_closed_case_write()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                -- Historical event corrections remain
                -- possible without reopening the case.
                IF TG_TABLE_NAME = 'event'
                   AND to_jsonb(NEW)->>'prev_event_id'
                       IS NOT NULL
                THEN
                    RETURN NEW;
                END IF;

                IF EXISTS (
                    SELECT 1 FROM "case" c
                    WHERE c.agency_id = NEW.agency_id
                      AND c.id = NEW.case_id
                      AND c.status = 'closed')
                THEN
                    RAISE EXCEPTION
                        'Closed case operational write rejected'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'event',
                    'task',
                    'plan',
                    'consent',
                    'assignment',
                    'staffing_action',
                    'stage_task_request',
                    'review_transition_action'
                ]
                LOOP
                    EXECUTE format(
                        'CREATE TRIGGER closed_case_write_guard
                         BEFORE INSERT ON %I
                         FOR EACH ROW EXECUTE FUNCTION
                         eisc_guard_closed_case_write()',
                        relation_name);
                END LOOP;
            END;
            $$;

            CREATE TRIGGER closed_case_task_update_guard
                BEFORE UPDATE ON task
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_closed_case_write();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Closure and visit history cannot be discarded.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM case_completion_action)
                OR EXISTS (
                    SELECT 1 FROM case_stage_evidence
                    WHERE kind IN (
                        'verified_prior_visit',
                        'verified_cpse_notification',
                        'verified_packet_transfer',
                        'verified_ei_closure'))
                THEN
                    RAISE EXCEPTION
                        'Case completion history must be preserved';
                END IF;
            END;
            $$;

            DROP TRIGGER closed_case_task_update_guard
                ON task;

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'event','task','plan','consent',
                    'assignment','staffing_action',
                    'stage_task_request',
                    'review_transition_action'
                ]
                LOOP
                    EXECUTE format(
                        'DROP TRIGGER closed_case_write_guard ON %I',
                        relation_name);
                END LOOP;
            END;
            $$;

            DROP TRIGGER verified_case_closure_guard
                ON "case";

            DROP TRIGGER completion_evidence_guard
                ON case_completion_action;

            DROP FUNCTION eisc_guard_closed_case_write();
            DROP FUNCTION eisc_guard_case_closure();
            DROP FUNCTION eisc_guard_completion_receipt();
            DROP FUNCTION eisc_is_application_runtime();

            DROP TABLE case_completion_action;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN (
                    'signed_health_evidence',
                    'written_opt_out',
                    'verified_first_visit',
                    'verified_change_request'));

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (
                    (
                        kind IN (
                            'verified_first_visit',
                            'verified_change_request')
                        AND service_id IS NOT NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind NOT IN (
                            'verified_first_visit',
                            'verified_change_request')
                        AND service_id IS NULL
                    )
                );
            """);
    }
}