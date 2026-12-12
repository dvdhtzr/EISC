using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class VerifiedDocumentPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Only the separately trusted evidence-registration
            -- boundary may insert these records. Runtime callers
            -- cannot assert that signatures were verified.
            CREATE TABLE case_document_evidence (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                kind text NOT NULL,
                record_id text NOT NULL,
                version integer NOT NULL,
                blob_id text NOT NULL,
                reviewer_id text NOT NULL,
                payload jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,case_id,kind,record_id,version),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,blob_id)
                    REFERENCES blob(agency_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (kind IN ('plan','consent')),
                CHECK (version >= 1),
                CHECK (jsonb_typeof(payload) = 'object'),
                CHECK (
                    payload->>'id' IS NOT DISTINCT FROM record_id
                ),
                CHECK (
                    payload->>'case_id' IS NOT DISTINCT FROM case_id
                ),
                CHECK (
                    payload->>'version'
                        IS NOT DISTINCT FROM version::text
                ),
                CHECK (
                    CASE kind
                        WHEN 'plan' THEN
                            payload->>'document_blob_id'
                                IS NOT DISTINCT FROM blob_id
                        ELSE
                            payload->>'evidence_blob_id'
                                IS NOT DISTINCT FROM blob_id
                    END
                )
            );

            CREATE TABLE case_document_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                evidence_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (agency_id,evidence_id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,evidence_id)
                    REFERENCES case_document_evidence(
                        agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (actor_id = created_by),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'case_document_evidence',
                    'case_document_receipt'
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
                                ''eisc.agency_id'',true))
                         WITH CHECK (
                            agency_id = current_setting(
                                ''eisc.agency_id'',true))',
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

            -- Independently bind runtime document inserts
            -- to the exact approved payload and receipt.
            -- Migration-owner/fixture setup remains separate.
            CREATE FUNCTION eisc_guard_verified_document()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                ) OR NOT COALESCE(
                    pg_has_role(
                        current_user,
                        to_regrole('eisc_runtime')::oid,
                        'MEMBER'),
                    false)
                THEN
                    RETURN NEW;
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM case_document_evidence e
                    JOIN case_document_receipt r
                      ON r.agency_id = e.agency_id
                     AND r.evidence_id = e.id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.case_id
                      AND r.case_id = NEW.case_id
                      AND e.kind = TG_TABLE_NAME
                      AND e.record_id = NEW.id
                      AND e.version = NEW.version
                      AND r.actor_id = NEW.created_by
                      AND r.created_at = NEW.created_at
                      AND e.payload = (
                          to_jsonb(NEW) -
                          ARRAY[
                              'agency_id',
                              'created_at',
                              'created_by'
                          ])
                )
                THEN
                    RAISE EXCEPTION
                        'Exact verified document evidence required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER verified_document_guard
                BEFORE INSERT ON plan
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_verified_document();

            CREATE TRIGGER verified_document_guard
                BEFORE INSERT ON consent
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_verified_document();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER verified_document_guard ON consent;
            DROP TRIGGER verified_document_guard ON plan;
            DROP FUNCTION eisc_guard_verified_document();
            DROP TABLE case_document_receipt;
            DROP TABLE case_document_evidence;
            """);
    }
}