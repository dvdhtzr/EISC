using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScopedDataAccessGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE event_request ENABLE ROW LEVEL SECURITY;
                ALTER TABLE event_request FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenant_scope ON event_request
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true))
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true));

                CREATE TRIGGER history_no_update_delete
                    BEFORE UPDATE OR DELETE ON event_request
                    FOR EACH ROW
                    EXECUTE FUNCTION eisc_reject_history_change();

                CREATE TRIGGER history_no_truncate
                    BEFORE TRUNCATE ON event_request
                    FOR EACH STATEMENT
                    EXECUTE FUNCTION eisc_reject_history_change();

                CREATE FUNCTION eisc_runtime_event_time()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, public
                AS $$
                DECLARE
                    previous_known timestamptz;
                BEGIN
                    -- Administrative migrations and synthetic seeds
                    -- retain their supplied historical timestamps.
                    -- Normal runtime writers cannot backdate them.
                    -- Privileged offline migration and seed operations
                    -- preserve explicitly supplied historical times.
                    -- PostgreSQL superusers can satisfy membership tests
                    -- for roles they were never explicitly granted.
                    IF EXISTS (
                        SELECT 1 FROM pg_roles
                        WHERE rolname = current_user
                          AND rolsuper
                    ) THEN
                        RETURN NEW;
                    END IF;

                    IF to_regrole('eisc_runtime') IS NULL THEN
                        RETURN NEW;
                    END IF;

                    IF NOT pg_has_role(
                        current_user, 'eisc_runtime', 'MEMBER')
                    THEN
                        RETURN NEW;
                    END IF;

                    IF NEW.agency_id IS DISTINCT FROM
                        current_setting('eisc.agency_id', true)
                    THEN
                        RAISE EXCEPTION 'Agency context mismatch'
                            USING ERRCODE = '42501';
                    END IF;

                    PERFORM pg_advisory_xact_lock(
                        hashtextextended(
                            'eisc:history:' || NEW.agency_id, 0));

                    SELECT max(st_known_at)
                    INTO previous_known
                    FROM event
                    WHERE agency_id = NEW.agency_id;

                    NEW.st_known_at := clock_timestamp();
                    NEW.created_at := NEW.st_known_at;

                    IF previous_known IS NOT NULL
                       AND NEW.st_known_at <= previous_known
                    THEN
                        RAISE EXCEPTION
                            'System clock has not advanced'
                            USING ERRCODE = '23514';
                    END IF;

                    RETURN NEW;
                END;
                $$;

                -- PostgreSQL orders same-kind triggers by name.
                -- Assign the trusted timestamp before the existing
                -- correction-order trigger runs.
                CREATE TRIGGER event_00_runtime_known_time
                    BEFORE INSERT ON event
                    FOR EACH ROW
                    EXECUTE FUNCTION eisc_runtime_event_time();

                -- Synthetic scenario inputs and expected outcomes,
                -- not actual operational events or approved policies.
                CREATE TABLE synthetic_fixture (
                    agency_id text NOT NULL REFERENCES agency(id),
                    id text NOT NULL,
                    payload jsonb NOT NULL,
                    created_by text NOT NULL,
                    created_at timestamptz NOT NULL,
                    PRIMARY KEY (agency_id, id)
                );

                ALTER TABLE synthetic_fixture ENABLE ROW LEVEL SECURITY;
                ALTER TABLE synthetic_fixture FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenant_scope ON synthetic_fixture
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true))
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE synthetic_fixture;

                DROP TRIGGER event_00_runtime_known_time ON event;
                DROP FUNCTION eisc_runtime_event_time();

                DROP TRIGGER history_no_truncate ON event_request;
                DROP TRIGGER history_no_update_delete ON event_request;
                DROP POLICY tenant_scope ON event_request;
                ALTER TABLE event_request DISABLE ROW LEVEL SECURITY;
                """);
        }
    }
}
