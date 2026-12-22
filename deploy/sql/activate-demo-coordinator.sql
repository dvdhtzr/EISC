\set ON_ERROR_STOP on

-- Demo Mode only. DEMO-001.sql deliberately seeds OSC-001 disabled, and every
-- workspace read requires an active, credentialed account. The values below are
-- not valid Argon2id or TOTP material, so password sign-in as synthetic-osc
-- remains impossible.
BEGIN;

DO $$
BEGIN
    IF current_database() !~ '^eisc_demo(_[a-z0-9_]+)?$' THEN
        RAISE EXCEPTION 'Demo activation refused outside an eisc_demo database';
    END IF;

    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    UPDATE user_account
    SET disabled_at = NULL,
        argon2_hash = 'DEMO-MODE-NO-SIGN-IN',
        totp_secret = 'DEMO-MODE-NO-SIGN-IN'
    WHERE agency_id = 'AGY-A'
      AND id = 'OSC-001'
      AND created_by = 'SYNTHETIC-SEED'
      AND disabled_at IS NOT NULL;

    IF NOT EXISTS (
        SELECT 1 FROM user_account
        WHERE agency_id = 'AGY-A' AND id = 'OSC-001'
          AND created_by = 'SYNTHETIC-SEED' AND disabled_at IS NULL
    ) THEN
        RAISE EXCEPTION 'The DEMO-001 synthetic coordinator is not seeded';
    END IF;
END;
$$;

COMMIT;
