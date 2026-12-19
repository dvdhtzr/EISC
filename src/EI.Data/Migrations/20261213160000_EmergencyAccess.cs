using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261213160000_EmergencyAccess")]
public sealed class EmergencyAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE emergency_access_grant (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                recipient_id text NOT NULL,
                issued_by text NOT NULL,
                justification text NOT NULL,
                scope text NOT NULL DEFAULT 'coordination_summary',
                created_at timestamptz NOT NULL,
                expires_at timestamptz NOT NULL,
                duration_minutes integer NOT NULL,
                disposition text NULL,
                disposition_at timestamptz NULL,
                disposition_by text NULL,

                PRIMARY KEY (agency_id,id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,recipient_id)
                    REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,issued_by)
                    REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,disposition_by)
                    REFERENCES user_account(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{32}$'),
                CHECK (recipient_id <> issued_by),
                CHECK (scope = 'coordination_summary'),
                CHECK (length(btrim(justification)) BETWEEN 12 AND 500),
                CHECK (duration_minutes BETWEEN 1 AND 60),
                CHECK (expires_at =
                    created_at + duration_minutes * interval '1 minute'),
                CHECK (
                    (disposition IS NULL
                        AND disposition_at IS NULL
                        AND disposition_by IS NULL)
                    OR
                    (disposition IS NOT NULL
                        AND disposition IN (
                            'revoked','expired','account_invalidated')
                        AND disposition_at IS NOT NULL
                        AND disposition_by IS NOT NULL
                        AND disposition_at >= created_at)
                )
            );

            ALTER TABLE emergency_access_grant
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE emergency_access_grant
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON emergency_access_grant
                USING (
                    agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (
                    agency_id=current_setting('eisc.agency_id',true));

            CREATE INDEX emergency_active_recipient
                ON emergency_access_grant(agency_id,recipient_id,expires_at)
                WHERE disposition IS NULL;

            CREATE INDEX emergency_active_issuer
                ON emergency_access_grant(agency_id,issued_by)
                WHERE disposition IS NULL;

            CREATE FUNCTION eisc_guard_emergency_grant()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public
            AS $$
            BEGIN
                IF TG_OP='INSERT' THEN
                    IF NEW.disposition IS NOT NULL
                        OR NEW.created_at > clock_timestamp()
                        OR NEW.expires_at <= clock_timestamp()
                        OR NOT EXISTS (
                            SELECT 1 FROM user_account u
                            WHERE u.agency_id=NEW.agency_id
                                AND u.id=NEW.issued_by
                                AND u.disabled_at IS NULL
                                AND u.argon2_hash IS NOT NULL
                                AND u.totp_secret IS NOT NULL
                                AND 'admin'=ANY(u.roles))
                        OR NOT EXISTS (
                            SELECT 1 FROM user_account u
                            WHERE u.agency_id=NEW.agency_id
                                AND u.id=NEW.recipient_id
                                AND u.disabled_at IS NULL
                                AND u.argon2_hash IS NOT NULL
                                AND u.totp_secret IS NOT NULL
                                AND 'coordinator'=ANY(u.roles))
                        OR NOT EXISTS (
                            SELECT 1 FROM "case" c
                            WHERE c.agency_id=NEW.agency_id
                                AND c.id=NEW.case_id
                                AND c.status='open')
                    THEN
                        RAISE EXCEPTION 'Emergency grant denied'
                            USING ERRCODE='42501';
                    END IF;

                    RETURN NEW;
                END IF;

                IF OLD.disposition IS NOT NULL
                    OR NEW.disposition IS NULL
                    OR NEW.disposition_at > clock_timestamp()
                    OR
                        (to_jsonb(OLD)-ARRAY[
                            'disposition','disposition_at','disposition_by'])
                        IS DISTINCT FROM
                        (to_jsonb(NEW)-ARRAY[
                            'disposition','disposition_at','disposition_by'])
                THEN
                    RAISE EXCEPTION 'Immutable emergency grant'
                        USING ERRCODE='23514';
                END IF;

                IF NEW.disposition='expired' THEN
                    IF NEW.disposition_at < NEW.expires_at
                        OR NEW.disposition_by <> NEW.issued_by
                    THEN
                        RAISE EXCEPTION 'Invalid expiry disposition'
                            USING ERRCODE='23514';
                    END IF;
                ELSIF NEW.disposition='revoked' THEN
                    IF NEW.disposition_at >= NEW.expires_at
                        OR NOT EXISTS (
                            SELECT 1 FROM user_account u
                            WHERE u.agency_id=NEW.agency_id
                                AND u.id=NEW.disposition_by
                                AND u.disabled_at IS NULL
                                AND u.argon2_hash IS NOT NULL
                                AND u.totp_secret IS NOT NULL
                                AND 'admin'=ANY(u.roles))
                    THEN
                        RAISE EXCEPTION 'Emergency revocation denied'
                            USING ERRCODE='42501';
                    END IF;
                ELSIF NEW.disposition='account_invalidated' THEN
                    IF NEW.disposition_at >= NEW.expires_at
                        OR NEW.disposition_by NOT IN (
                            NEW.issued_by,NEW.recipient_id)
                    THEN
                        RAISE EXCEPTION 'Invalid account disposition'
                            USING ERRCODE='23514';
                    END IF;
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER emergency_grant_guard
                BEFORE INSERT OR UPDATE ON emergency_access_grant
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_emergency_grant();

            CREATE TRIGGER emergency_grant_no_delete
                BEFORE DELETE ON emergency_access_grant
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE TRIGGER emergency_grant_no_truncate
                BEFORE TRUNCATE ON emergency_access_grant
                FOR EACH STATEMENT EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE FUNCTION eisc_audit_emergency_grant()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public
            AS $$
            DECLARE
                audit_actor text;
                audit_action text;
                audit_purpose text;
                audit_creator text;
                audit_time timestamptz;
            BEGIN
                IF TG_OP='INSERT' THEN
                    audit_actor := NEW.issued_by;
                    audit_action := 'emergency_grant_created';
                    audit_purpose := 'administration';
                    audit_creator := NEW.issued_by;
                    audit_time := NEW.created_at;
                ELSE
                    audit_actor := NEW.disposition_by;
                    audit_time := NEW.disposition_at;

                    CASE NEW.disposition
                        WHEN 'expired' THEN
                            audit_action := 'emergency_grant_expired';
                            audit_purpose := 'automated_expiry';
                            audit_creator := current_user;
                        WHEN 'revoked' THEN
                            audit_action := 'emergency_grant_revoked';
                            audit_purpose := 'administration';
                            audit_creator := NEW.disposition_by;
                        WHEN 'account_invalidated' THEN
                            audit_action := 'emergency_grant_invalidated';
                            audit_purpose := 'account_lifecycle';
                            audit_creator := current_user;
                    END CASE;
                END IF;

                INSERT INTO audit_event(
                    agency_id,id,actor_id,purpose,action,
                    target_kind,target_id,"at",
                    request_hash,created_by,created_at)
                VALUES (
                    NEW.agency_id,
                    replace(gen_random_uuid()::text,'-',''),
                    audit_actor,audit_purpose,audit_action,
                    'emergency_grant',NEW.id,audit_time,
                    encode(sha256(convert_to(
                        to_jsonb(NEW)::text,'UTF8')),'hex'),
                    audit_creator,clock_timestamp());

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER emergency_grant_audit
                AFTER INSERT OR UPDATE ON emergency_access_grant
                FOR EACH ROW EXECUTE FUNCTION eisc_audit_emergency_grant();

            -- The existing browser-account lifecycle trigger
            -- acquires the agency authentication lock first.
            -- Emergency grants are permanently invalidated when
            -- either participating account changes credentials,
            -- identity, roles or enabled state.

            CREATE FUNCTION eisc_invalidate_emergency_grants()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public
            AS $$
            DECLARE
                observed_at timestamptz;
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

                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:browser-auth:' || NEW.agency_id,0));

                observed_at := clock_timestamp();

                UPDATE emergency_access_grant
                SET disposition =
                        CASE WHEN expires_at <= observed_at
                            THEN 'expired'
                            ELSE 'account_invalidated' END,
                    disposition_at=observed_at,
                    disposition_by =
                        CASE WHEN expires_at <= observed_at
                            THEN issued_by ELSE NEW.id END
                WHERE agency_id=NEW.agency_id
                    AND disposition IS NULL
                    AND NEW.id IN (recipient_id,issued_by);

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER emergency_account_lifecycle
                AFTER UPDATE OF disabled_at,argon2_hash,totp_secret,
                    roles,username,person_id ON user_account
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_invalidate_emergency_grants();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER emergency_account_lifecycle ON user_account;
            DROP FUNCTION eisc_invalidate_emergency_grants();
            DROP TABLE emergency_access_grant;
            DROP FUNCTION eisc_audit_emergency_grant();
            DROP FUNCTION eisc_guard_emergency_grant();
            """);
    }
}
