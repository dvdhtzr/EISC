using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class SpecializedTaskPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                ADD COLUMN service_id text NULL;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (
                    kind IN (
                        'signed_health_evidence',
                        'written_opt_out',
                        'verified_first_visit')
                );

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_service_scope
                FOREIGN KEY (agency_id,case_id,service_id)
                REFERENCES service(agency_id,case_id,id);

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (
                    (
                        kind = 'verified_first_visit'
                        AND service_id IS NOT NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind <> 'verified_first_visit'
                        AND service_id IS NULL
                    )
                );

            ALTER TABLE task_close_receipt
                ADD COLUMN stage_evidence_id text NULL;

            ALTER TABLE task_close_receipt
                ADD CONSTRAINT task_close_stage_evidence_fk
                FOREIGN KEY (agency_id,stage_evidence_id)
                REFERENCES case_stage_evidence(agency_id,id);

            ALTER TABLE task_close_receipt
                ADD CONSTRAINT task_close_stage_evidence_unique
                UNIQUE (agency_id,stage_evidence_id);

            CREATE OR REPLACE FUNCTION eisc_guard_task_closure()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF OLD.kind NOT IN (
                       'coordinator_followup',
                       'confirm_first_visit',
                       'obtain_signed_health_evidence')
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
                    LEFT JOIN case_stage_evidence e
                      ON e.agency_id = r.agency_id
                     AND e.id = r.stage_evidence_id
                    LEFT JOIN event v
                      ON v.agency_id = r.agency_id
                     AND v.case_id = r.case_id
                     AND v.id = r.event_id
                    WHERE r.agency_id = OLD.agency_id
                      AND r.case_id = OLD.case_id
                      AND r.task_id = OLD.id
                      AND r.actor_id = OLD.owner_id
                      AND r.event_id =
                          NEW.closing_evidence_event_id
                      AND (
                          (
                              OLD.kind = 'coordinator_followup'
                              AND r.stage_evidence_id IS NULL
                          )
                          OR (
                              e.case_id = OLD.case_id
                              AND e.event_id = r.event_id
                              AND e.blob_id = v.source_blob_id
                              AND (
                                  (
                                      OLD.kind =
                                          'confirm_first_visit'
                                      AND e.kind =
                                          'verified_first_visit'
                                      AND e.service_id =
                                          OLD.service_id
                                      AND v.kind = 'first_visit'
                                  )
                                  OR (
                                      OLD.kind =
                                          'obtain_signed_health_evidence'
                                      AND e.kind =
                                          'signed_health_evidence'
                                      AND e.service_id IS NULL
                                      AND v.kind =
                                          'signed_health_evidence_received'
                                  )
                              )
                          )
                      )
                )
                THEN
                    RAISE EXCEPTION
                        'Exact task closure evidence required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // This migration cannot be rolled back after a
        // specialized closure without losing its history.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM task_close_receipt
                    WHERE stage_evidence_id IS NOT NULL
                ) OR EXISTS (
                    SELECT 1 FROM case_stage_evidence
                    WHERE kind = 'verified_first_visit'
                )
                THEN
                    RAISE EXCEPTION
                        'Specialized task history must be preserved';
                END IF;
            END;
            $$;

            CREATE OR REPLACE FUNCTION eisc_guard_task_closure()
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

            ALTER TABLE task_close_receipt
                DROP COLUMN stage_evidence_id;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                DROP COLUMN service_id;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (
                    kind IN (
                        'signed_health_evidence',
                        'written_opt_out')
                );
            """);
    }
}