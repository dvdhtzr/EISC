using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

public partial class BrowserAuthenticationPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE browser_auth_throttle (
                agency_id text NOT NULL REFERENCES agency(id),
                bucket text NOT NULL,
                window_start timestamptz NOT NULL,
                attempts integer NOT NULL CHECK (attempts BETWEEN 1 AND 1000000),
                PRIMARY KEY (agency_id,bucket),
                CHECK (length(bucket) BETWEEN 1 AND 80)
            );

            CREATE TABLE browser_totp_replay (
                agency_id text NOT NULL,
                actor_id text NOT NULL,
                last_step bigint NOT NULL CHECK (last_step >= 0),
                PRIMARY KEY (agency_id,actor_id),
                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE browser_auth_challenge (
                agency_id text NOT NULL,
                token_hash text NOT NULL CHECK (token_hash ~ '^[0-9a-f]{64}$'),
                actor_id text NOT NULL,
                credential_stamp text NOT NULL CHECK (credential_stamp ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                expires_at timestamptz NOT NULL,
                consumed_at timestamptz NULL,
                PRIMARY KEY (agency_id,token_hash),
                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),
                CHECK (expires_at > created_at),
                CHECK (consumed_at IS NULL OR consumed_at >= created_at)
            );

            CREATE TABLE browser_session (
                agency_id text NOT NULL,
                token_hash text NOT NULL CHECK (token_hash ~ '^[0-9a-f]{64}$'),
                csrf_hash text NOT NULL CHECK (csrf_hash ~ '^[0-9a-f]{64}$'),
                actor_id text NOT NULL,
                credential_stamp text NOT NULL CHECK (credential_stamp ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                last_seen_at timestamptz NOT NULL,
                absolute_expires_at timestamptz NOT NULL,
                revoked_at timestamptz NULL,
                PRIMARY KEY (agency_id,token_hash),
                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id),
                CHECK (absolute_expires_at > created_at),
                CHECK (
                    last_seen_at >= created_at
                    AND last_seen_at < absolute_expires_at),
                CHECK (revoked_at IS NULL OR revoked_at >= created_at)
            );

            CREATE INDEX browser_challenge_expiry
                ON browser_auth_challenge(agency_id,expires_at);

            CREATE INDEX browser_session_expiry
                ON browser_session(agency_id,absolute_expires_at);

            DO $$
            DECLARE relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'browser_auth_throttle','browser_totp_replay',
                    'browser_auth_challenge','browser_session']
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
                                ''eisc.agency_id'', true))
                        WITH CHECK (
                            agency_id = current_setting(
                                ''eisc.agency_id'', true))',
                        relation_name);
                END LOOP;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE browser_session;
            DROP TABLE browser_auth_challenge;
            DROP TABLE browser_totp_replay;
            DROP TABLE browser_auth_throttle;
            """);
    }
}
