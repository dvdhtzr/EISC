using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class DeterministicWorkflowPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE workflow_job (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                actor_id text NOT NULL,
                operation text NOT NULL,
                expected_version text NOT NULL,
                request_hash text NOT NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (operation IN (
                    'start_referral_clock',
                    'assign_health_followup',
                    'plan_transition')),

                CHECK (expected_version = '0'),
                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$')
            );

            CREATE TABLE workflow_attempt (
                agency_id text NOT NULL,
                job_id text NOT NULL,
                attempt_no integer NOT NULL,
                token text NOT NULL,
                worker_id text NOT NULL,
                claimed_at timestamptz NOT NULL,
                lease_until timestamptz NOT NULL,

                PRIMARY KEY (
                    agency_id,job_id,attempt_no),

                UNIQUE (agency_id,token),

                FOREIGN KEY (agency_id,job_id)
                    REFERENCES workflow_job(agency_id,id),

                FOREIGN KEY (agency_id,worker_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (attempt_no BETWEEN 1 AND 3),
                CHECK (lease_until > claimed_at),
                CHECK (
                    lease_until <=
                    claimed_at + interval '120 seconds')
            );

            CREATE TABLE workflow_result (
                agency_id text NOT NULL,
                job_id text NOT NULL,
                attempt_no integer NOT NULL,
                worker_id text NOT NULL,
                state text NOT NULL,
                result_json jsonb NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,job_id),

                FOREIGN KEY (
                    agency_id,job_id,attempt_no)
                    REFERENCES workflow_attempt(
                        agency_id,job_id,attempt_no),

                FOREIGN KEY (agency_id,worker_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (state IN (
                    'succeeded',
                    'rejected',
                    'needs_review')),

                CHECK (jsonb_typeof(result_json) = 'object')
            );

            CREATE INDEX workflow_job_pending_order
                ON workflow_job(
                    agency_id,created_at,id);

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'workflow_job',
                    'workflow_attempt',
                    'workflow_result'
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

            CREATE FUNCTION eisc_guard_workflow_admission()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            DECLARE
                required_scope text;
            BEGIN
                IF NOT eisc_is_application_runtime()
                THEN
                    RETURN NEW;
                END IF;

                required_scope := CASE NEW.operation
                    WHEN 'start_referral_clock'
                        THEN 'intake'
                    WHEN 'assign_health_followup'
                        THEN 'evaluation'
                    WHEN 'plan_transition'
                        THEN 'transition'
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM "case" c
                    JOIN user_account u
                      ON u.agency_id = c.agency_id
                     AND u.id = c.assigned_coordinator_id
                    WHERE c.agency_id = NEW.agency_id
                      AND c.id = NEW.case_id
                      AND c.status = 'open'
                      AND u.id = NEW.actor_id
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'coordinator' = ANY(u.roles)
                      AND EXISTS (
                          SELECT 1 FROM assignment a
                          WHERE a.agency_id = c.agency_id
                            AND a.case_id = c.id
                            AND a.agency_user_id = u.id
                            AND a.role = 'coordinator'
                            AND a.scope = 'events'
                            AND a."start" <= clock_timestamp()
                            AND (
                                a."end" IS NULL OR
                                a."end" > clock_timestamp()))
                      AND EXISTS (
                          SELECT 1 FROM assignment a
                          WHERE a.agency_id = c.agency_id
                            AND a.case_id = c.id
                            AND a.agency_user_id = u.id
                            AND a.role = 'coordinator'
                            AND a.scope = required_scope
                            AND a."start" <= clock_timestamp()
                            AND (
                                a."end" IS NULL OR
                                a."end" > clock_timestamp()))
                )
                THEN
                    RAISE EXCEPTION
                        'Current workflow authorization required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER workflow_admission_guard
                BEFORE INSERT ON workflow_job
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_workflow_admission();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM workflow_job)
                THEN
                    RAISE EXCEPTION
                        'Workflow execution history must be preserved';
                END IF;
            END;
            $$;

            DROP TRIGGER workflow_admission_guard
                ON workflow_job;

            DROP FUNCTION eisc_guard_workflow_admission();

            DROP TABLE workflow_result;
            DROP TABLE workflow_attempt;
            DROP TABLE workflow_job;
            """);
    }
}