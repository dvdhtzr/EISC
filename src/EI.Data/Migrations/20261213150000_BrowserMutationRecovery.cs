using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261213150000_BrowserMutationRecovery")]
public sealed class BrowserMutationRecovery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE browser_mutation_pending (
                agency_id text NOT NULL,
                actor_id text NOT NULL,
                request_key text NOT NULL,
                path text NOT NULL,
                expected_version text NOT NULL,
                payload text NOT NULL,
                state text NOT NULL DEFAULT 'prepared',
                attempt_count integer NOT NULL DEFAULT 0,
                status_code integer NULL,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,actor_id),

                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (actor_id=created_by),
                CHECK (length(request_key) BETWEEN 1 AND 200),
                CHECK (length(path) BETWEEN 1 AND 1024),
                CHECK (length(expected_version) BETWEEN 1 AND 200),
                CHECK (octet_length(payload)<=1048576),
                CHECK (jsonb_typeof(payload::jsonb)='object'),

                CHECK (
                    (state='prepared' AND attempt_count=0
                        AND status_code IS NULL)
                    OR
                    (state='attempted' AND attempt_count>=1
                        AND status_code IS NULL)
                    OR
                    (state='confirmed' AND attempt_count>=1
                        AND status_code=200)
                    OR
                    (state='rejected' AND attempt_count=1
                        AND status_code IN (400,403,409,415,428,429))
                )
            );

            ALTER TABLE browser_mutation_pending
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE browser_mutation_pending
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON browser_mutation_pending
                USING (
                    agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (
                    agency_id=current_setting('eisc.agency_id',true));

            CREATE FUNCTION eisc_guard_browser_mutation()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public
            AS $$
            BEGIN
                IF TG_OP='DELETE' THEN
                    IF OLD.state NOT IN ('confirmed','rejected') THEN
                        RAISE EXCEPTION 'Unresolved browser mutation'
                            USING ERRCODE='23514';
                    END IF;
                    RETURN OLD;
                END IF;

                IF (to_jsonb(OLD)-ARRAY[
                        'state','attempt_count','status_code'])
                    IS DISTINCT FROM
                    (to_jsonb(NEW)-ARRAY[
                        'state','attempt_count','status_code'])
                THEN
                    RAISE EXCEPTION 'Immutable recovery request'
                        USING ERRCODE='23514';
                END IF;

                IF OLD.state IN ('confirmed','rejected')
                    OR NOT (
                        (OLD.state IN ('prepared','attempted')
                         AND NEW.state='attempted'
                         AND NEW.attempt_count=OLD.attempt_count+1)
                        OR
                        (OLD.state='attempted'
                         AND NEW.state IN ('confirmed','rejected')
                         AND NEW.attempt_count=OLD.attempt_count)
                    )
                THEN
                    RAISE EXCEPTION 'Invalid recovery transition'
                        USING ERRCODE='23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER browser_mutation_guard
                BEFORE UPDATE OR DELETE ON browser_mutation_pending
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_guard_browser_mutation();

            CREATE TRIGGER browser_mutation_no_truncate
                BEFORE TRUNCATE ON browser_mutation_pending
                FOR EACH STATEMENT EXECUTE FUNCTION
                    eisc_reject_history_change();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE browser_mutation_pending;
            DROP FUNCTION eisc_guard_browser_mutation();
            """);
    }
}
