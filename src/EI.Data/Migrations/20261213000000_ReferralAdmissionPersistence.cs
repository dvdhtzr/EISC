using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class ReferralAdmissionPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE referral_admission_evidence (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                child_id text NOT NULL,
                coordinator_id text NOT NULL,
                reviewer_id text NOT NULL,
                referral_date date NOT NULL,
                blob_id text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,case_id),
                UNIQUE (agency_id,child_id,referral_date),

                FOREIGN KEY (agency_id,child_id)
                    REFERENCES person(agency_id,id),

                FOREIGN KEY (agency_id,coordinator_id)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,blob_id)
                    REFERENCES blob(agency_id,id),

                CHECK (coordinator_id <> reviewer_id),
                CHECK (created_by = reviewer_id)
            );

            CREATE TABLE referral_admission_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                evidence_id text NOT NULL,
                actor_id text NOT NULL,
                request_hash text NOT NULL,
                result_json jsonb NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,evidence_id),

                FOREIGN KEY (agency_id,evidence_id)
                    REFERENCES referral_admission_evidence(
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
                    'referral_admission_evidence',
                    'referral_admission_receipt'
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

            CREATE FUNCTION eisc_guard_referral_case()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                -- Bootstrap and privileged fixture preparation
                -- precede runtime role provisioning.
                -- PostgreSQL superusers satisfy role-membership
                -- checks even without an explicit role grant.
                -- Administrative seed and migration operations
                -- must remain distinct from application runtime.
                IF EXISTS (
                    SELECT 1
                    FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                THEN
                    RETURN NEW;
                END IF;

                -- Bootstrap-safe role lookup. Once provisioned,
                -- nonprivileged runtime members must satisfy all
                -- verified referral and assignment checks below.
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
                    FROM referral_admission_evidence e
                    JOIN referral_admission_receipt r
                      ON r.agency_id = e.agency_id
                     AND r.evidence_id = e.id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.id
                      AND e.child_id = NEW.child_id
                      AND e.referral_date = NEW.referral_date
                      AND e.coordinator_id =
                          NEW.assigned_coordinator_id
                      AND r.actor_id = e.coordinator_id
                      AND r.actor_id = NEW.created_by
                      AND r.created_at = NEW.created_at
                      AND NEW.status = 'open'
                      AND NEW.ei_number IS NULL
                )
                THEN
                    RAISE EXCEPTION
                        'Exact verified referral required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE FUNCTION eisc_guard_initial_assignment()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                -- PostgreSQL superusers satisfy role-membership
                -- checks even without an explicit role grant.
                -- Administrative seed and migration operations
                -- must remain distinct from application runtime.
                IF EXISTS (
                    SELECT 1
                    FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                THEN
                    RETURN NEW;
                END IF;

                -- Bootstrap-safe role lookup. Once provisioned,
                -- nonprivileged runtime members must satisfy all
                -- verified referral and assignment checks below.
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
                    FROM referral_admission_evidence e
                    JOIN referral_admission_receipt r
                      ON r.agency_id = e.agency_id
                     AND r.evidence_id = e.id
                    JOIN "case" c
                      ON c.agency_id = e.agency_id
                     AND c.id = e.case_id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.case_id
                      AND e.coordinator_id =
                          NEW.agency_user_id
                      AND e.reviewer_id = NEW.approver_id
                      AND r.actor_id = NEW.created_by
                      AND r.actor_id = e.coordinator_id
                      AND r.created_at = NEW.created_at
                      AND r.created_at = NEW."start"
                      AND c.created_at = r.created_at
                      AND NEW."end" IS NULL
                      AND NEW.role = 'coordinator'
                      AND NEW.scope IN (
                          'events','intake','evaluation')
                      AND NEW.id =
                          'intake-' || r.id || '-' || NEW.scope
                )
                THEN
                    RAISE EXCEPTION
                        'Exact initial assignment required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER verified_referral_guard
                BEFORE INSERT ON "case"
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_referral_case();

            CREATE TRIGGER initial_assignment_guard
                BEFORE INSERT ON assignment
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_initial_assignment();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM referral_admission_evidence)
                THEN
                    RAISE EXCEPTION
                        'Referral admission history must be preserved';
                END IF;
            END;
            $$;

            DROP TRIGGER initial_assignment_guard ON assignment;
            DROP TRIGGER verified_referral_guard ON "case";

            DROP FUNCTION eisc_guard_initial_assignment();
            DROP FUNCTION eisc_guard_referral_case();

            DROP TABLE referral_admission_receipt;
            DROP TABLE referral_admission_evidence;
            """);
    }
}