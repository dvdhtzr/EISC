using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class AdministrativeBoundaryPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE administrative_boundary_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                actor_id text NOT NULL,
                case_id text NULL,
                operation text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),

                CHECK (
                    (
                        operation = 'audit_packet'
                        AND case_id IS NOT NULL
                    )
                    OR (
                        operation IN (
                            'corpus_import',
                            'configure_ai')
                        AND case_id IS NULL
                    )
                ),

                CHECK (
                    jsonb_typeof(result_json) = 'object'
                    AND result_json->'PacketBuilt' = 'false'::jsonb
                    AND result_json->'Released' = 'false'::jsonb
                    AND result_json->'CorpusInstalled' = 'false'::jsonb
                    AND result_json->'AiEnabled' = 'false'::jsonb
                )
            );

            ALTER TABLE administrative_boundary_receipt
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE administrative_boundary_receipt
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON administrative_boundary_receipt
                USING (
                    agency_id = current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id = current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON administrative_boundary_receipt
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE
                ON administrative_boundary_receipt
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_administrative_boundary()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            DECLARE
                required_role text;
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                required_role := CASE NEW.operation
                    WHEN 'audit_packet' THEN 'supervisor'
                    ELSE 'admin'
                END;

                IF NOT EXISTS (
                    SELECT 1 FROM user_account u
                    WHERE u.agency_id = NEW.agency_id
                      AND u.id = NEW.actor_id
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND required_role = ANY(u.roles)
                )
                THEN
                    RAISE EXCEPTION
                        'Administrative authorization required'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW.operation = 'audit_packet'
                   AND NOT EXISTS (
                       SELECT 1 FROM assignment a
                       WHERE a.agency_id = NEW.agency_id
                         AND a.case_id = NEW.case_id
                         AND a.agency_user_id = NEW.actor_id
                         AND a.role = 'supervisor'
                         AND a.scope = 'audit_export'
                         AND a."start" <= clock_timestamp()
                         AND (
                             a."end" IS NULL OR
                             a."end" > clock_timestamp())
                   )
                THEN
                    RAISE EXCEPTION
                        'Explicit case audit assignment required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER administrative_boundary_guard
                BEFORE INSERT
                ON administrative_boundary_receipt
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_administrative_boundary();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM administrative_boundary_receipt)
                THEN
                    RAISE EXCEPTION
                        'Administrative request history must be preserved';
                END IF;
            END;
            $$;

            DROP TRIGGER administrative_boundary_guard
                ON administrative_boundary_receipt;

            DROP FUNCTION eisc_guard_administrative_boundary();

            DROP TABLE administrative_boundary_receipt;
            """);
    }
}