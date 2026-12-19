using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214110000_EvaluationCompletion")]
public sealed class EvaluationCompletion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_followup_completion (
                agency_id text NOT NULL,
                id text NOT NULL,
                assignment_id text NOT NULL,
                source_blob_id text NOT NULL,
                request_hash text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,assignment_id,source_blob_id),

                FOREIGN KEY (agency_id,assignment_id)
                    REFERENCES evaluation_followup_assignment(agency_id,id),

                FOREIGN KEY (agency_id,source_blob_id)
                    REFERENCES blob(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$')
            );

            ALTER TABLE evaluation_followup_completion
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE evaluation_followup_completion
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON evaluation_followup_completion
                USING (
                    agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (
                    agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON evaluation_followup_completion
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE
                ON evaluation_followup_completion
                FOR EACH STATEMENT EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_evaluation_completion()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            DECLARE
                responsibility evaluation_followup_assignment%ROWTYPE;
                checked_at timestamptz := clock_timestamp();
                sufficient boolean;
            BEGIN
                SELECT * INTO responsibility
                FROM evaluation_followup_assignment
                WHERE agency_id=NEW.agency_id
                  AND id=NEW.assignment_id;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Responsibility unavailable'
                        USING ERRCODE='23514';
                END IF;

                IF NEW.created_at<responsibility.created_at
                   OR EXISTS (
                       SELECT 1
                       FROM evaluation_followup_assignment a
                       WHERE a.agency_id=NEW.agency_id
                         AND a.case_id=responsibility.case_id
                         AND a.version>responsibility.version
                   )
                   OR NOT EXISTS (
                       SELECT 1 FROM "case" c
                       WHERE c.agency_id=NEW.agency_id
                         AND c.id=responsibility.case_id
                         AND c.status='open'
                   )
                THEN
                    RAISE EXCEPTION 'Current responsibility required'
                        USING ERRCODE='23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM assignment a
                    JOIN user_account u
                      ON u.agency_id=a.agency_id
                     AND u.id=a.agency_user_id
                    WHERE a.agency_id=NEW.agency_id
                      AND a.case_id=responsibility.case_id
                      AND a.agency_user_id=responsibility.owner_id
                      AND a.role='evaluator'
                      AND a.scope='evaluation'
                      AND a.created_at<=checked_at
                      AND a."start"<=checked_at
                      AND (a."end" IS NULL OR a."end">checked_at)
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'evaluator'=ANY(u.roles)
                ) THEN
                    RAISE EXCEPTION 'Current evaluator required'
                        USING ERRCODE='42501';
                END IF;

                SELECT
                    count(DISTINCT e.blob_id)=1
                    AND min(e.blob_id)=NEW.source_blob_id
                INTO sufficient
                FROM case_stage_evidence e
                JOIN blob b
                  ON b.agency_id=e.agency_id
                 AND b.id=e.blob_id
                JOIN user_account u
                  ON u.agency_id=e.agency_id
                 AND u.id=e.reviewer_id
                WHERE e.agency_id=NEW.agency_id
                  AND e.case_id=responsibility.case_id
                  AND e.kind='signed_health_evidence'
                  AND e.created_at<=checked_at
                  AND b.bucket='originals'
                  AND b.superseded_at IS NULL
                  AND u.id<>responsibility.owner_id
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND 'supervisor'=ANY(u.roles)
                  AND EXISTS (
                      SELECT 1 FROM assignment a
                      WHERE a.agency_id=e.agency_id
                        AND a.case_id=e.case_id
                        AND a.agency_user_id=u.id
                        AND a.role='supervisor'
                        AND a.scope='documents_review'
                        AND a."start"<=checked_at
                        AND (a."end" IS NULL OR a."end">checked_at)
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM mde_packet_review r
                      JOIN mde_packet_intake successor
                        ON successor.agency_id=r.agency_id
                       AND successor.previous_id=r.intake_id
                      WHERE r.agency_id=e.agency_id
                        AND r.evidence_id=e.id
                        AND successor.created_at<=checked_at
                  );

                IF sufficient IS DISTINCT FROM true THEN
                    RAISE EXCEPTION 'Exact verified source required'
                        USING ERRCODE='23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER evaluation_completion_guard
                BEFORE INSERT ON evaluation_followup_completion
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_guard_evaluation_completion();

            REVOKE ALL ON FUNCTION
                eisc_guard_evaluation_completion()
            FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException(
            "Evaluation completion history must be preserved.");
    }
}
