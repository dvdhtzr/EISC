using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class EventHistoryGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE agency ENABLE ROW LEVEL SECURITY;
                ALTER TABLE agency FORCE ROW LEVEL SECURITY;

                CREATE POLICY agency_scope ON agency
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    )
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    );

                ALTER TABLE person ENABLE ROW LEVEL SECURITY;
                ALTER TABLE person FORCE ROW LEVEL SECURITY;

                CREATE POLICY person_scope ON person
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    )
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    );

                ALTER TABLE "case" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "case" FORCE ROW LEVEL SECURITY;

                CREATE POLICY case_scope ON "case"
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    )
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    );

                ALTER TABLE event ENABLE ROW LEVEL SECURITY;
                ALTER TABLE event FORCE ROW LEVEL SECURITY;

                CREATE POLICY event_scope ON event
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    )
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    );

                ALTER TABLE task ENABLE ROW LEVEL SECURITY;
                ALTER TABLE task FORCE ROW LEVEL SECURITY;

                CREATE POLICY task_scope ON task
                    USING (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    )
                    WITH CHECK (
                        agency_id =
                        current_setting('eisc.agency_id', true)
                    );

                CREATE FUNCTION reject_event_mutation()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION
                        'Events are append-only; insert a correction'
                        USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER event_no_update_delete
                BEFORE UPDATE OR DELETE ON event
                FOR EACH ROW
                EXECUTE FUNCTION reject_event_mutation();

                CREATE TRIGGER event_no_truncate
                BEFORE TRUNCATE ON event
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_event_mutation();

                CREATE FUNCTION validate_event_correction()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    prior_known timestamptz;
                BEGIN
                    IF NEW.prev_event_id IS NULL THEN
                        RETURN NEW;
                    END IF;

                    SELECT prior.st_known_at
                      INTO prior_known
                      FROM event AS prior
                     WHERE prior.agency_id = NEW.agency_id
                       AND prior.case_id = NEW.case_id
                       AND prior.id = NEW.prev_event_id;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION
                            'Correction predecessor not visible'
                            USING ERRCODE = '23503';
                    END IF;

                    IF NEW.st_known_at <= prior_known THEN
                        RAISE EXCEPTION
                            'Correction must have later known time'
                            USING ERRCODE = '23514';
                    END IF;

                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER event_correction_known_order
                BEFORE INSERT ON event
                FOR EACH ROW
                EXECUTE FUNCTION validate_event_correction();

                CREATE FUNCTION effective_as_of(
                    p_case_id text,
                    p_known_at timestamptz
                )
                RETURNS SETOF event
                LANGUAGE sql
                STABLE
                SECURITY INVOKER
                AS $$
                    SELECT original.*
                      FROM event AS original
                     WHERE original.agency_id =
                           current_setting('eisc.agency_id', true)
                       AND original.case_id = p_case_id
                       AND original.st_known_at <= p_known_at
                       AND NOT EXISTS (
                           SELECT 1
                             FROM event AS successor
                            WHERE successor.agency_id =
                                  original.agency_id
                              AND successor.case_id =
                                  original.case_id
                              AND successor.prev_event_id =
                                  original.id
                              AND successor.st_known_at <=
                                  p_known_at
                       )
                     ORDER BY original.bt_effective_at,
                              original.id;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION effective_as_of(text, timestamptz);

                DROP TRIGGER event_correction_known_order
                    ON event;

                DROP FUNCTION validate_event_correction();

                DROP TRIGGER event_no_truncate ON event;
                DROP TRIGGER event_no_update_delete ON event;

                DROP FUNCTION reject_event_mutation();

                DROP POLICY task_scope ON task;
                ALTER TABLE task DISABLE ROW LEVEL SECURITY;

                DROP POLICY event_scope ON event;
                ALTER TABLE event DISABLE ROW LEVEL SECURITY;

                DROP POLICY case_scope ON "case";
                ALTER TABLE "case" DISABLE ROW LEVEL SECURITY;

                DROP POLICY person_scope ON person;
                ALTER TABLE person DISABLE ROW LEVEL SECURITY;

                DROP POLICY agency_scope ON agency;
                ALTER TABLE agency DISABLE ROW LEVEL SECURITY;
                """);
        }
    }
}
