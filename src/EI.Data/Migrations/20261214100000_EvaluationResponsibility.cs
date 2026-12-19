using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214100000_EvaluationResponsibility")]
public sealed class EvaluationResponsibility : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_followup_assignment (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                version integer NOT NULL,
                owner_id text NOT NULL,
                legacy_task_id text NULL,
                packet_due_date date NOT NULL,
                deadline_basis text NOT NULL,
                request_hash text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,case_id,version),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,owner_id)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,legacy_task_id)
                    REFERENCES task(agency_id,id),

                CHECK (version > 0),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (char_length(deadline_basis) > 0)
            );

            ALTER TABLE evaluation_followup_assignment
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE evaluation_followup_assignment
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON evaluation_followup_assignment
                USING (
                    agency_id=current_setting(
                        'eisc.agency_id',true))
                WITH CHECK (
                    agency_id=current_setting(
                        'eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON evaluation_followup_assignment
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE
                ON evaluation_followup_assignment
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_evaluation_assignment()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                prior evaluation_followup_assignment%ROWTYPE;
                checked_at timestamptz := clock_timestamp();
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM "case" c
                    WHERE c.agency_id=NEW.agency_id
                      AND c.id=NEW.case_id
                      AND c.status='open'
                ) THEN
                    RAISE EXCEPTION
                        'Open evaluation case required';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM assignment a
                    JOIN user_account u
                      ON u.agency_id=a.agency_id
                     AND u.id=a.agency_user_id
                    WHERE a.agency_id=NEW.agency_id
                      AND a.case_id=NEW.case_id
                      AND a.agency_user_id=NEW.owner_id
                      AND a.role='evaluator'
                      AND a.scope='evaluation'
                      AND a.created_at<=checked_at
                      AND a."start"<=checked_at
                      AND (
                          a."end" IS NULL
                          OR a."end">checked_at)
                      AND u.created_at<=checked_at
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'evaluator'=ANY(u.roles)
                ) THEN
                    RAISE EXCEPTION
                        'Current evaluation assignment required';
                END IF;

                IF NEW.legacy_task_id IS NOT NULL
                   AND NOT EXISTS (
                    SELECT 1 FROM task t
                    WHERE t.agency_id=NEW.agency_id
                      AND t.id=NEW.legacy_task_id
                      AND t.case_id=NEW.case_id
                      AND t.kind='obtain_signed_health_evidence'
                ) THEN
                    RAISE EXCEPTION
                        'Invalid legacy task reference';
                END IF;

                SELECT * INTO prior
                FROM evaluation_followup_assignment
                WHERE agency_id=NEW.agency_id
                  AND case_id=NEW.case_id
                ORDER BY version DESC
                LIMIT 1;

                IF FOUND THEN
                    IF NEW.version<>prior.version+1
                       OR NEW.packet_due_date<>
                          prior.packet_due_date
                       OR NEW.deadline_basis<>
                          prior.deadline_basis
                       OR NEW.legacy_task_id IS DISTINCT FROM
                          prior.legacy_task_id
                       OR NEW.created_at<prior.created_at
                    THEN
                        RAISE EXCEPTION
                            'Invalid responsibility successor';
                    END IF;

                    IF EXISTS (
                        SELECT 1
                        FROM assignment a
                        JOIN user_account u
                          ON u.agency_id=a.agency_id
                         AND u.id=a.agency_user_id
                        WHERE a.agency_id=prior.agency_id
                          AND a.case_id=prior.case_id
                          AND a.agency_user_id=prior.owner_id
                          AND a.role='evaluator'
                          AND a.scope='evaluation'
                          AND a.created_at<=checked_at
                          AND a."start"<=checked_at
                          AND (
                              a."end" IS NULL
                              OR a."end">checked_at)
                          AND u.disabled_at IS NULL
                          AND u.argon2_hash IS NOT NULL
                          AND u.totp_secret IS NOT NULL
                          AND 'evaluator'=ANY(u.roles)
                    ) THEN
                        RAISE EXCEPTION
                            'Current evaluator remains responsible';
                    END IF;
                ELSE
                    IF NEW.version<>1 THEN
                        RAISE EXCEPTION
                            'Initial responsibility version must be one';
                    END IF;
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER evaluation_assignment_guard
                BEFORE INSERT ON evaluation_followup_assignment
                FOR EACH ROW EXECUTE FUNCTION
                eisc_guard_evaluation_assignment();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException(
            "Evaluation responsibility history must be preserved.");
    }
}
