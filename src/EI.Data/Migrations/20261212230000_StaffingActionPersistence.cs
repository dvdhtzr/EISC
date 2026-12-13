using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class StaffingActionPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE staffing_action (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                revision integer NOT NULL,
                operation text NOT NULL,
                state text NOT NULL,
                provider_id text NULL,
                evidence_event_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,service_id,revision),

                UNIQUE (
                    agency_id,evidence_event_id),

                FOREIGN KEY (
                    agency_id,case_id,service_id)
                REFERENCES service(
                    agency_id,case_id,id),

                FOREIGN KEY (
                    agency_id,case_id,evidence_event_id)
                REFERENCES event(
                    agency_id,case_id,id),

                FOREIGN KEY (agency_id,provider_id)
                    REFERENCES person(agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (revision >= 1),

                CHECK (operation IN (
                    'open_search',
                    'record_offer',
                    'record_family_choice',
                    'open_replacement_search')),

                CHECK (state IN (
                    'searching',
                    'offer_reported',
                    'choice_reported',
                    'offer_declined',
                    'replacement_searching')),

                CHECK (
                    (
                        state IN (
                            'searching',
                            'replacement_searching')
                        AND provider_id IS NULL
                    )
                    OR (
                        state IN (
                            'offer_reported',
                            'choice_reported',
                            'offer_declined')
                        AND provider_id IS NOT NULL
                    )
                ),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            ALTER TABLE staffing_action
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE staffing_action
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON staffing_action
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON staffing_action
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON staffing_action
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
                    SELECT 1 FROM staffing_action)
                THEN
                    RAISE EXCEPTION
                        'Staffing history must be preserved';
                END IF;
            END;
            $$;

            DROP TABLE staffing_action;
            """);
    }
}