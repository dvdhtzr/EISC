using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class AuthorizationApprovalPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE authorization_change_approval (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                change_evidence_id text NOT NULL,
                authorization_id text NOT NULL,
                original_version integer NOT NULL,
                effective_on date NOT NULL,
                end_date date NOT NULL,
                replacement_units integer NOT NULL,
                approved_at timestamptz NOT NULL,
                approver_id text NOT NULL,
                approval_blob_id text NOT NULL,
                reviewer_id text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,authorization_id,original_version),

                FOREIGN KEY (
                    agency_id,case_id,service_id)
                REFERENCES service(agency_id,case_id,id),

                FOREIGN KEY (agency_id,change_evidence_id)
                    REFERENCES case_stage_evidence(agency_id,id),

                FOREIGN KEY (
                    agency_id,service_id,
                    authorization_id,original_version)
                REFERENCES "authorization"(
                    agency_id,service_id,id,version),

                FOREIGN KEY (agency_id,approval_blob_id)
                    REFERENCES blob(agency_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (original_version >= 1),
                CHECK (replacement_units >= 0),
                CHECK (end_date >= effective_on),
                CHECK (approved_at <= created_at),
                CHECK (length(trim(approver_id)) > 0),
                CHECK (created_by = reviewer_id)
            );

            CREATE TABLE authorization_change_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                approval_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,approval_id),

                FOREIGN KEY (agency_id,approval_id)
                    REFERENCES authorization_change_approval(
                        agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonb_typeof(result_json) = 'object')
            );

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'authorization_change_approval',
                    'authorization_change_receipt'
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

            CREATE FUNCTION eisc_guard_authorization_approval()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                THEN
                    RETURN NEW;
                END IF;

                IF NOT COALESCE(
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
                    FROM authorization_change_approval a
                    JOIN authorization_change_receipt r
                      ON r.agency_id = a.agency_id
                     AND r.approval_id = a.id
                    JOIN service s
                      ON s.agency_id = a.agency_id
                     AND s.case_id = a.case_id
                     AND s.id = a.service_id
                    WHERE a.agency_id = NEW.agency_id
                      AND a.authorization_id = NEW.id
                      AND a.service_id = NEW.service_id
                      AND a.original_version + 1 = NEW.version
                      AND a.effective_on = NEW.start_date
                      AND a.end_date = NEW.end_date
                      AND a.replacement_units = NEW.balance_units
                      AND s.authorization_id = a.authorization_id
                      AND s.authorization_version =
                          a.original_version
                      AND s.discipline IN (
                          'speech',
                          'special_instruction',
                          'physical_therapy',
                          'occupational_therapy')
                      AND r.actor_id = NEW.created_by
                      AND r.created_at = NEW.created_at
                      AND EXISTS (
                          SELECT 1
                          FROM review_transition_action w
                          WHERE w.agency_id = a.agency_id
                            AND w.case_id = a.case_id
                            AND w.service_id = a.service_id
                            AND w.evidence_id =
                                a.change_evidence_id
                            AND w.operation = 'route_to_eiod')
                )
                THEN
                    RAISE EXCEPTION
                        'Exact approved authorization required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER verified_authorization_guard
                BEFORE INSERT ON "authorization"
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_authorization_approval();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM authorization_change_approval)
                THEN
                    RAISE EXCEPTION
                        'Authorization approval history must be preserved';
                END IF;
            END;
            $$;

            DROP TRIGGER verified_authorization_guard
                ON "authorization";

            DROP FUNCTION eisc_guard_authorization_approval();
            DROP TABLE authorization_change_receipt;
            DROP TABLE authorization_change_approval;
            """);
    }
}