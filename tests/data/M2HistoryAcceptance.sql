\set ON_ERROR_STOP on

BEGIN;

SELECT set_config('eisc.agency_id','AGY-A',true);
SELECT setseed(0.4271);

INSERT INTO "case"
    (agency_id,id,child_id,referral_date,
     assigned_coordinator_id,status,
     created_by,created_at)
VALUES
    ('AGY-A','PROPERTY-CASE','CHD-001',
     '2026-09-01','OSC-001','open',
     'PROPERTY-TEST','2026-09-01T12:00:00Z');

-- Randomized independent business and system-known times.
-- Explicit historical inserts use the administrative fixture
-- boundary, not the normal runtime writing role.

CREATE TEMP TABLE property_inputs AS
SELECT
    n,
    floor(random() * 1000000)::integer AS original_value,
    floor(random() * 1000000)::integer AS corrected_value,
    timestamp with time zone '2026-10-01T00:00:00Z'
        + random() * interval '20 days' AS business_time,
    timestamp with time zone '2026-10-21T00:00:00Z'
        + random() * interval '2 days' AS original_known,
    timestamp with time zone '2026-10-25T00:00:00Z'
        + random() * interval '2 days' AS corrected_known
FROM generate_series(1,10000) AS s(n);

INSERT INTO event
    (agency_id,id,case_id,kind,author_id,channel,
     confirmed_facts,bt_effective_at,st_known_at,
     created_by,created_at)
SELECT
    'AGY-A',
    'PROP-O-' || n,
    'PROPERTY-CASE',
    'property_probe',
    'OSC-001',
    'synthetic',
    jsonb_build_array(jsonb_build_object(
        'id','F1',
        'text',original_value::text,
        'attributedTo','synthetic'
    )),
    business_time,
    original_known,
    'PROPERTY-TEST',
    original_known
FROM property_inputs
ORDER BY random();

-- Snapshot what was known at the release cutoff.
CREATE TEMP TABLE sent_version AS
SELECT *
FROM effective_as_of(
    'PROPERTY-CASE','2026-10-24T00:00:00Z');

DO $$
BEGIN
    IF (SELECT count(*) FROM sent_version) <> 10000 THEN
        RAISE EXCEPTION 'Original release snapshot incomplete';
    END IF;
END;
$$;

-- Correct every original with a later system-known timestamp.
-- Business-effective time remains independently represented.
INSERT INTO event
    (agency_id,id,case_id,kind,author_id,channel,
     confirmed_facts,bt_effective_at,st_known_at,
     prev_event_id,created_by,created_at)
SELECT
    'AGY-A',
    'PROP-C-' || n,
    'PROPERTY-CASE',
    'property_probe',
    'OSC-001',
    'synthetic',
    jsonb_build_array(jsonb_build_object(
        'id','F1',
        'text',corrected_value::text,
        'attributedTo','synthetic'
    )),
    business_time,
    corrected_known,
    'PROP-O-' || n,
    'PROPERTY-TEST',
    corrected_known
FROM property_inputs
ORDER BY random();

CREATE TEMP TABLE historical_readback AS
SELECT *
FROM effective_as_of(
    'PROPERTY-CASE','2026-10-24T00:00:00Z');

CREATE TEMP TABLE corrected_readback AS
SELECT *
FROM effective_as_of(
    'PROPERTY-CASE','2026-10-28T00:00:00Z');

DO $$
BEGIN
    IF EXISTS (
        SELECT * FROM sent_version
        EXCEPT ALL
        SELECT * FROM historical_readback
    ) OR EXISTS (
        SELECT * FROM historical_readback
        EXCEPT ALL
        SELECT * FROM sent_version
    ) THEN
        RAISE EXCEPTION 'Historical snapshot was changed';
    END IF;

    IF (SELECT count(*) FROM corrected_readback) <> 10000 THEN
        RAISE EXCEPTION 'Current snapshot incomplete';
    END IF;

    IF (SELECT count(*) FROM event
        WHERE case_id = 'PROPERTY-CASE') <> 20000
    THEN
        RAISE EXCEPTION 'History rows were lost';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM property_inputs p
        LEFT JOIN sent_version s
            ON s.id = 'PROP-O-' || p.n
        LEFT JOIN corrected_readback c
            ON c.id = 'PROP-C-' || p.n
        WHERE s.id IS NULL
           OR c.id IS NULL
           OR s.confirmed_facts->0->>'text'
                IS DISTINCT FROM p.original_value::text
           OR c.confirmed_facts->0->>'text'
                IS DISTINCT FROM p.corrected_value::text
           OR c.prev_event_id IS DISTINCT FROM s.id
           OR c.st_known_at <= s.st_known_at
           OR c.bt_effective_at
                IS DISTINCT FROM s.bt_effective_at
    ) THEN
        RAISE EXCEPTION 'Randomized pair invariant failed';
    END IF;

    IF (SELECT paid_amount FROM billing_line
        WHERE id = 'L01') IS DISTINCT FROM 38.18::numeric
    THEN
        RAISE EXCEPTION 'Frozen paid fixture changed';
    END IF;
END;
$$;

ROLLBACK;

SELECT 'M2_HISTORY_PROPERTY_PASS: 10000/10000';
