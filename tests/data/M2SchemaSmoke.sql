\set ON_ERROR_STOP on

BEGIN;

-- This role exists only within this disposable test transaction.
-- Broad grants deliberately exercise the database's own protections.
CREATE ROLE eisc_schema_probe
    NOLOGIN NOSUPERUSER NOBYPASSRLS;

GRANT USAGE ON SCHEMA public TO eisc_schema_probe;

GRANT SELECT, INSERT, UPDATE, DELETE, TRUNCATE
ON ALL TABLES IN SCHEMA public TO eisc_schema_probe;

SET LOCAL ROLE eisc_schema_probe;

SELECT set_config('eisc.agency_id', 'AGY-A', true);

INSERT INTO agency
    (id, agency_id, name, iana_tz, singleton,
     created_by, created_at)
VALUES
    ('AGY-A', 'AGY-A', 'Synthetic schema probe',
     'America/New_York', true, 'TEST',
     '2026-09-01T12:00:00Z');

INSERT INTO person
    (agency_id, id, kind, verified_identity,
     created_by, created_at)
VALUES
    ('AGY-A', 'CHILD', 'child', true,
     'TEST', '2026-09-01T12:00:00Z'),
    ('AGY-A', 'PARENT', 'parent', true,
     'TEST', '2026-09-01T12:00:00Z'),
    ('AGY-A', 'STAFF', 'staff', true,
     'TEST', '2026-09-01T12:00:00Z');

INSERT INTO user_account
    (agency_id, id, person_id, username, roles,
     disabled_at, created_by, created_at)
VALUES
    ('AGY-A', 'OSC', 'STAFF', 'synthetic-disabled',
     ARRAY['coordinator'],
     '2026-09-01T12:00:00Z',
     'TEST', '2026-09-01T12:00:00Z');

INSERT INTO "case"
    (agency_id, id, child_id, referral_date,
     assigned_coordinator_id, status, created_by, created_at)
VALUES
    ('AGY-A', 'PROBE-CASE', 'CHILD', '2026-09-01',
     'OSC', 'open', 'TEST', '2026-09-01T12:00:00Z');

-- Metadata-only fixture; no claim that a native blob object exists.
INSERT INTO blob
    (agency_id, id, bucket, hash, length_bytes,
     content_type, created_by, created_at)
VALUES
    ('AGY-A', 'BLOB-PROBE', 'originals',
     repeat('0',64), 0, 'text/plain',
     'TEST', '2026-09-01T12:00:00Z');

INSERT INTO plan
    (agency_id, id, case_id, version, signed_at,
     effective_from, document_blob_id, created_by, created_at)
VALUES
    ('AGY-A', 'PLAN', 'PROBE-CASE', 1,
     '2026-10-12T12:00:00Z', '2026-10-12',
     'BLOB-PROBE', 'TEST', '2026-10-12T12:00:00Z');

INSERT INTO service
    (agency_id, id, case_id, plan_id, plan_version,
     discipline, frequency, duration_minutes, mode, location,
     status, created_by, created_at)
VALUES
    ('AGY-A', 'SPEECH', 'PROBE-CASE', 'PLAN', 1,
     'speech', '2x weekly', 30, 'home', 'home',
     'accepted_no_first_visit', 'TEST', '2026-10-12T12:00:00Z'),
    ('AGY-A', 'SI', 'PROBE-CASE', 'PLAN', 1,
     'special_instruction', '2x weekly', 60, 'home', 'home',
     'accepted_no_first_visit', 'TEST', '2026-10-12T12:00:00Z');

INSERT INTO "authorization"
    (agency_id, id, service_id, start_date, end_date,
     balance_units, version, created_by, created_at)
VALUES
    ('AGY-A', 'AUTH-SPEECH', 'SPEECH',
     '2026-10-12', '2027-01-31', 40, 1,
     'TEST', '2026-10-12T12:00:00Z'),
    ('AGY-A', 'AUTH-SPEECH', 'SPEECH',
     '2026-11-01', '2027-01-31', 20, 2,
     'TEST', '2026-10-28T12:00:00Z');

UPDATE service
SET authorization_id = 'AUTH-SPEECH',
    authorization_version = 1
WHERE id = 'SPEECH';

INSERT INTO consent
    (agency_id, id, case_id, service_id, purpose,
     recipients, fields, channel, signer_id, signed_at,
     version, evidence_blob_id, created_by, created_at)
VALUES
    ('AGY-A', 'CONSENT', 'PROBE-CASE', 'SPEECH',
     'synthetic-test',
     ARRAY['coordinator'], ARRAY['service-status'],
     'written', 'PARENT', '2026-10-12T12:00:00Z',
     1, 'BLOB-PROBE', 'TEST', '2026-10-12T12:00:00Z');

INSERT INTO event
    (agency_id, id, case_id, kind, author_id, channel,
     confirmed_facts, bt_effective_at, st_known_at,
     created_by, created_at)
VALUES
    ('AGY-A', 'ORIGINAL', 'PROBE-CASE', 'contact',
     'OSC', 'phone', '[]',
     '2026-10-26T12:00:00Z', '2026-10-26T13:00:00Z',
     'TEST', '2026-10-26T13:00:00Z');

INSERT INTO event
    (agency_id, id, case_id, kind, author_id, channel,
     confirmed_facts, bt_effective_at, st_known_at,
     prev_event_id, created_by, created_at)
VALUES
    ('AGY-A', 'CORRECTION', 'PROBE-CASE', 'contact',
     'OSC', 'phone', '[]',
     '2026-10-26T12:00:00Z', '2026-10-26T14:00:00Z',
     'ORIGINAL', 'TEST', '2026-10-26T14:00:00Z');

INSERT INTO audit_event
    (agency_id, id, actor_id, purpose, action,
     target_kind, target_id, "at", request_hash,
     created_by, created_at)
VALUES
    ('AGY-A', 'AUDIT-1', 'OSC', 'synthetic-test', 'insert',
     'event', 'ORIGINAL', '2026-10-26T13:00:00Z',
     repeat('1',64), 'TEST', '2026-10-26T13:00:00Z'),
    ('AGY-A', 'AUDIT-2', 'OSC', 'synthetic-test', 'correct',
     'event', 'CORRECTION', '2026-10-26T14:00:00Z',
     repeat('2',64), 'TEST', '2026-10-26T14:00:00Z');

DO $$
BEGIN
    IF (SELECT array_agg(id ORDER BY id)
        FROM effective_as_of(
            'PROBE-CASE','2026-10-26T13:30:00Z'))
        IS DISTINCT FROM ARRAY['ORIGINAL']::text[]
    THEN
        RAISE EXCEPTION 'Historical version selection failed';
    END IF;

    IF (SELECT array_agg(id ORDER BY id)
        FROM effective_as_of(
            'PROBE-CASE','2026-10-26T14:30:00Z'))
        IS DISTINCT FROM ARRAY['CORRECTION']::text[]
    THEN
        RAISE EXCEPTION 'Current version selection failed';
    END IF;

    IF (SELECT count(*) FROM event) <> 2 THEN
        RAISE EXCEPTION 'Original event was not preserved';
    END IF;

    IF (SELECT balance_units FROM "authorization"
        WHERE id = 'AUTH-SPEECH' AND version = 1)
        IS DISTINCT FROM 40
    THEN
        RAISE EXCEPTION 'Original authorization changed';
    END IF;

    IF (SELECT authorization_version FROM service
        WHERE id = 'SPEECH') IS DISTINCT FROM 1
    THEN
        RAISE EXCEPTION 'Authorization changed prematurely';
    END IF;

    IF NOT eisc_verify_audit_chain() THEN
        RAISE EXCEPTION 'Audit chain verification failed';
    END IF;

    IF (SELECT prev_hash FROM audit_event
        WHERE id = 'AUDIT-2') IS DISTINCT FROM
       (SELECT entry_hash FROM audit_event
        WHERE id = 'AUDIT-1')
    THEN
        RAISE EXCEPTION 'Audit predecessor hash mismatch';
    END IF;

    BEGIN
        UPDATE event SET channel = 'tampered'
        WHERE id = 'ORIGINAL';

        RAISE EXCEPTION 'Event update unexpectedly succeeded';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        UPDATE "authorization" SET balance_units = 0
        WHERE id = 'AUTH-SPEECH' AND version = 1;

        RAISE EXCEPTION 'Authorization overwrite succeeded';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        DELETE FROM audit_event WHERE id = 'AUDIT-1';

        RAISE EXCEPTION 'Audit deletion unexpectedly succeeded';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        TRUNCATE audit_event;

        RAISE EXCEPTION 'Audit truncation unexpectedly succeeded';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        UPDATE service
        SET authorization_id = 'AUTH-SPEECH',
            authorization_version = 1
        WHERE id = 'SI';

        RAISE EXCEPTION 'Cross-service authorization succeeded';
    EXCEPTION
        WHEN foreign_key_violation THEN NULL;
    END;

    PERFORM set_config('eisc.agency_id','AGY-BOGUS',true);

    IF EXISTS (SELECT 1 FROM "case")
       OR EXISTS (SELECT 1 FROM event)
       OR EXISTS (SELECT 1 FROM consent)
       OR EXISTS (SELECT 1 FROM audit_event)
       OR EXISTS (
           SELECT 1 FROM effective_as_of(
               'PROBE-CASE','2026-10-27T00:00:00Z'))
    THEN
        RAISE EXCEPTION 'Cross-agency disclosure';
    END IF;

    BEGIN
        INSERT INTO person
            (agency_id,id,kind,verified_identity,
             created_by,created_at)
        VALUES
            ('AGY-A','UNAUTHORIZED','child',false,
             'TEST','2026-10-26T12:00:00Z');

        RAISE EXCEPTION 'Cross-agency insert succeeded';
    EXCEPTION
        WHEN insufficient_privilege THEN NULL;
    END;

    PERFORM set_config('eisc.agency_id','',true);

    IF EXISTS (SELECT 1 FROM person)
       OR EXISTS (SELECT 1 FROM service)
       OR EXISTS (SELECT 1 FROM blob)
    THEN
        RAISE EXCEPTION 'Missing agency context disclosed data';
    END IF;
END;
$$;

RESET ROLE;
ROLLBACK;

SELECT 'M2_POSTGRESQL_SCHEMA_SMOKE_PASS';
