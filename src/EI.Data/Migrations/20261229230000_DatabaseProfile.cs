using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Records inside each database whether it is for demos, tests or live data, so
// that a wrong connection string cannot mix them. No row means unclassified.
[DbContext(typeof(EiscDbContext))]
[Migration("20261229230000_DatabaseProfile")]
public sealed class DatabaseProfile : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE database_profile (
                singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
                profile text NOT NULL CHECK (profile IN ('demo','test','live')),
                set_by text NOT NULL DEFAULT session_user,
                set_at timestamptz NOT NULL DEFAULT clock_timestamp()
            );
            REVOKE ALL ON database_profile FROM PUBLIC;

            CREATE FUNCTION eisc_guard_database_profile() RETURNS trigger
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                -- One lock for both tables, so that a seed and a live label
                -- cannot pass each other's check at the same time.
                PERFORM pg_advisory_xact_lock(hashtext('eisc_database_profile'));

                IF TG_TABLE_NAME='synthetic_fixture' THEN
                    IF EXISTS (SELECT 1 FROM public.database_profile WHERE profile='live') THEN
                        RAISE EXCEPTION 'Synthetic data is not allowed in a live database' USING ERRCODE='23514';
                    END IF;
                    RETURN NEW;
                END IF;

                IF TG_OP<>'INSERT' THEN
                    RAISE EXCEPTION 'The database profile cannot be changed' USING ERRCODE='23514';
                END IF;
                IF NEW.profile='live' AND EXISTS (SELECT 1 FROM public.synthetic_fixture) THEN
                    RAISE EXCEPTION 'A database with synthetic data cannot become live' USING ERRCODE='23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_guard_database_profile() FROM PUBLIC;

            CREATE TRIGGER database_profile_guard BEFORE INSERT OR UPDATE OR DELETE
                ON database_profile FOR EACH ROW EXECUTE FUNCTION eisc_guard_database_profile();
            CREATE TRIGGER database_profile_no_truncate BEFORE TRUNCATE
                ON database_profile FOR EACH STATEMENT EXECUTE FUNCTION eisc_guard_database_profile();
            CREATE TRIGGER synthetic_fixture_not_live BEFORE INSERT
                ON synthetic_fixture FOR EACH ROW EXECUTE FUNCTION eisc_guard_database_profile();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("The database profile must be retained.");
}
