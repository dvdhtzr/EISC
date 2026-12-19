using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

public partial class BrowserAccountLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_invalidate_browser_credentials()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF NEW.disabled_at IS NOT DISTINCT FROM OLD.disabled_at
                    AND NEW.argon2_hash IS NOT DISTINCT FROM OLD.argon2_hash
                    AND NEW.totp_secret IS NOT DISTINCT FROM OLD.totp_secret
                    AND NEW.roles IS NOT DISTINCT FROM OLD.roles
                    AND NEW.username IS NOT DISTINCT FROM OLD.username
                    AND NEW.person_id IS NOT DISTINCT FROM OLD.person_id
                THEN
                    RETURN NEW;
                END IF;

                IF NEW.agency_id IS DISTINCT FROM
                    current_setting('eisc.agency_id', true)
                THEN
                    RAISE EXCEPTION
                        'Account lifecycle agency context mismatch'
                        USING ERRCODE = '42501';
                END IF;

                -- Serialize lifecycle invalidation against
                -- challenge consumption and session creation.
                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:browser-auth:' || NEW.agency_id, 0));

                UPDATE browser_auth_challenge
                SET consumed_at =
                    greatest(clock_timestamp(),created_at)
                WHERE agency_id=NEW.agency_id
                    AND actor_id=NEW.id
                    AND consumed_at IS NULL;

                UPDATE browser_session
                SET revoked_at =
                    greatest(clock_timestamp(),created_at)
                WHERE agency_id=NEW.agency_id
                    AND actor_id=NEW.id
                    AND revoked_at IS NULL;

                -- Re-enablement must never resurrect an
                -- old session or pre-authentication challenge.
                -- Retain the accepted TOTP replay counter.
                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER browser_account_lifecycle_invalidation
                AFTER UPDATE OF
                    disabled_at,argon2_hash,totp_secret,
                    roles,username,person_id
                ON user_account
                FOR EACH ROW
                EXECUTE FUNCTION
                    eisc_invalidate_browser_credentials();

            CREATE INDEX browser_session_actor
                ON browser_session(agency_id,actor_id)
                WHERE revoked_at IS NULL;

            CREATE INDEX browser_challenge_actor
                ON browser_auth_challenge(agency_id,actor_id)
                WHERE consumed_at IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX browser_challenge_actor;
            DROP INDEX browser_session_actor;

            DROP TRIGGER
                browser_account_lifecycle_invalidation
                ON user_account;

            DROP FUNCTION eisc_invalidate_browser_credentials();
            """);
    }
}
