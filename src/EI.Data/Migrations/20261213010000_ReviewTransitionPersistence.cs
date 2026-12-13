using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class ReviewTransitionPersistence : Migration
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

            CREATE TABLE review_transition_action (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                stream_id text NOT NULL,
                service_id text NULL,
                operation text NOT NULL,
                revision integer NOT NULL,
                evidence_id text NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,case_id,stream_id,revision),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,case_id,service_id)
                    REFERENCES service(agency_id,case_id,id),

                FOREIGN KEY (agency_id,evidence_id)
                    REFERENCES case_stage_evidence(agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (revision >= 1),

                CHECK (
                    (
                        operation IN (
                            'record_change_request',
                            'route_to_eiod')
                        AND service_id IS NOT NULL
                        AND evidence_id IS NOT NULL
                        AND stream_id = 'review:' || service_id
                    )
                    OR (
                        operation = 'plan_transition'
                        AND service_id IS NULL
                        AND evidence_id IS NULL
                        AND stream_id = 'transition'
                    )
                ),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            ALTER TABLE review_transition_action
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE review_transition_action
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON review_transition_action
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON review_transition_action
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON review_transition_action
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
                    SELECT 1 FROM review_transition_action)
                OR EXISTS (
                    SELECT 1 FROM case_stage_evidence
                    WHERE kind = 'verified_change_request')
                THEN
                    RAISE EXCEPTION
                        'Review and transition history must be preserved';
                END IF;
            END;
            $$;

            DROP TABLE review_transition_action;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check;

            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN (
                    'signed_health_evidence',
                    'written_opt_out',
                    'verified_first_visit'));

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
            """);
    }
}