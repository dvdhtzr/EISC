using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class M4ComplianceGuards : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE administrative_boundary_receipt
                ADD CONSTRAINT administrative_effects_explicitly_disabled
                CHECK ((
                    jsonb_typeof(result_json) = 'object'
                    AND result_json->'PacketBuilt' = 'false'::jsonb
                    AND result_json->'Released' = 'false'::jsonb
                    AND result_json->'CorpusInstalled' = 'false'::jsonb
                    AND result_json->'AiEnabled' = 'false'::jsonb
                ) IS TRUE);

            CREATE FUNCTION eisc_guard_closed_case_authorization()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                IF EXISTS (
                    SELECT 1
                    FROM service s
                    JOIN "case" c
                      ON c.agency_id = s.agency_id
                     AND c.id = s.case_id
                    WHERE s.agency_id = NEW.agency_id
                      AND s.id = NEW.service_id
                      AND c.status = 'closed')
                THEN
                    RAISE EXCEPTION
                        'Closed case authorization insert rejected'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER closed_case_authorization_guard
                BEFORE INSERT ON "authorization"
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_closed_case_authorization();

            CREATE FUNCTION eisc_guard_closed_case_approval_receipt()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                IF EXISTS (
                    SELECT 1
                    FROM authorization_change_approval a
                    JOIN "case" c
                      ON c.agency_id = a.agency_id
                     AND c.id = a.case_id
                    WHERE a.agency_id = NEW.agency_id
                      AND a.id = NEW.approval_id
                      AND c.status = 'closed')
                THEN
                    RAISE EXCEPTION
                        'Closed case approval receipt rejected'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER closed_case_approval_receipt_guard
                BEFORE INSERT ON authorization_change_receipt
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_closed_case_approval_receipt();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER closed_case_approval_receipt_guard
                ON authorization_change_receipt;

            DROP FUNCTION eisc_guard_closed_case_approval_receipt();

            DROP TRIGGER closed_case_authorization_guard
                ON "authorization";

            DROP FUNCTION eisc_guard_closed_case_authorization();

            ALTER TABLE administrative_boundary_receipt
                DROP CONSTRAINT administrative_effects_explicitly_disabled;
            """);
    }
}