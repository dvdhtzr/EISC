\set ON_ERROR_STOP on

BEGIN;

SELECT set_config('eisc.agency_id','AGY-A',true);

-- All additional records in this probe are disposable.
-- They never become part of the operational seed.

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM policy_rule
        WHERE id = 'SYNTHETIC-SC-BILLING'
          AND version = 1
          AND activity = 'service_coordination_billing'
    ) THEN
        RAISE EXCEPTION 'Synthetic billing policy missing';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM policy_rule
        WHERE id = 'SYNTHETIC-RATE-V1'
          AND version = 1
          AND activity = 'service_coordination_rate'
          AND (rule_json->>'amountPerUnit')::numeric = 19.09
    ) THEN
        RAISE EXCEPTION 'Synthetic rate snapshot missing';
    END IF;
END;
$$;

-- A fresh authorization version with two units allows
-- testing real balance enforcement without assuming the
-- meaning of the preexisting synthetic paid balance.
INSERT INTO "authorization"
    (agency_id,id,service_id,start_date,end_date,
     balance_units,version,created_at,created_by)
VALUES
    ('AGY-A','AUTH-SC-001','SVC-SC-001',
     '2026-10-27','2027-01-31',
     2,2,clock_timestamp(),'SCHEMA-PROBE');

UPDATE service
SET authorization_version = 2
WHERE agency_id = 'AGY-A'
  AND id = 'SVC-SC-001';

INSERT INTO revenue_evidence
    (agency_id,id,case_id,service_id,
     source_blob_id,kind,payload,effective_at,
     created_at,created_by)
VALUES
    ('AGY-A','M3-PROBE-PAYMENT','DEMO-001',
     'SVC-SC-001','BLOB-CONTACT','payment',
     '{"schema_probe":true}',
     '2026-10-28T12:00:00Z',
     clock_timestamp(),'OSC-001');

SET LOCAL ROLE eisc_runtime;

DO $$
BEGIN
    IF has_table_privilege(
        current_user,'revenue_evidence','INSERT')
    THEN
        RAISE EXCEPTION 'Runtime can fabricate evidence';
    END IF;

    IF has_table_privilege(
        current_user,'authorization','UPDATE')
    THEN
        RAISE EXCEPTION 'Runtime can overwrite authorization';
    END IF;

    IF has_table_privilege(
        current_user,'policy_rule','INSERT')
    THEN
        RAISE EXCEPTION 'Runtime can fabricate policy';
    END IF;

    IF has_table_privilege(
        current_user,'billing_line','UPDATE')
    THEN
        RAISE EXCEPTION 'Runtime can overwrite billing history';
    END IF;

    IF has_table_privilege(
        current_user,'revenue_revision','UPDATE')
    THEN
        RAISE EXCEPTION 'Runtime can rewrite revenue history';
    END IF;
END;
$$;

INSERT INTO revenue_line
    (agency_id,id,case_id,child_id,service_id,
     authorization_id,authorization_version,
     service_date,policy_id,policy_version,
     rate_id,rate_version,created_at,created_by)
VALUES
    ('AGY-A','M3-LINE-1','DEMO-001','CHD-001',
     'SVC-SC-001','AUTH-SC-001',2,
     '2026-10-27','SYNTHETIC-SC-BILLING',1,
     'SYNTHETIC-RATE-V1',1,
     clock_timestamp(),'OSC-001'),
    ('AGY-A','M3-LINE-2','DEMO-001','CHD-001',
     'SVC-SC-001','AUTH-SC-001',2,
     '2026-10-28','SYNTHETIC-SC-BILLING',1,
     'SYNTHETIC-RATE-V1',1,
     clock_timestamp(),'OSC-001');

INSERT INTO revenue_revision
    (agency_id,line_id,revision,state,operation,
     units,amount,paid_amount,input_json,result_json,
     effective_at,created_at,created_by)
SELECT
    'AGY-A',
    line_id,
    revision,
    state,
    operation,
    2,
    38.18,
    0,
    '{"schema_probe":true}'::jsonb,
    '{"schema_probe":true}'::jsonb,
    '2026-10-28T11:00:00Z',
    clock_timestamp(),
    'OSC-001'
FROM (
    VALUES
        ('M3-LINE-1',1,'Calculated','calculate'),
        ('M3-LINE-1',2,'Validated','validate'),
        ('M3-LINE-1',3,'Released','release'),
        ('M3-LINE-1',4,'Submitted','submit'),
        ('M3-LINE-2',1,'Calculated','calculate'),
        ('M3-LINE-2',2,'Validated','validate'),
        ('M3-LINE-2',3,'Released','release'),
        ('M3-LINE-2',4,'Submitted','submit')
) AS probe(line_id,revision,state,operation)
ORDER BY line_id,revision;

INSERT INTO revenue_unit_consumption
    (agency_id,line_id,revision,units,
     created_at,created_by)
VALUES
    ('AGY-A','M3-LINE-1',4,2,
     clock_timestamp(),'OSC-001');

DO $$
BEGIN
    BEGIN
        INSERT INTO revenue_unit_consumption
            (agency_id,line_id,revision,units,
             created_at,created_by)
        VALUES
            ('AGY-A','M3-LINE-2',4,2,
             clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Authorization overspend accepted';
    EXCEPTION
        WHEN check_violation THEN NULL;
    END;

    IF (SELECT balance_units FROM "authorization"
        WHERE id = 'AUTH-SC-001' AND version = 2)
        IS DISTINCT FROM 2
    THEN
        RAISE EXCEPTION 'Authorization history changed';
    END IF;

    IF (SELECT sum(units)
        FROM revenue_unit_consumption)
        IS DISTINCT FROM 2::bigint
    THEN
        RAISE EXCEPTION 'Unexpected unit consumption';
    END IF;

    BEGIN
        INSERT INTO revenue_revision
            (agency_id,line_id,revision,state,operation,
             units,amount,paid_amount,input_json,result_json,
             effective_at,created_at,created_by)
        VALUES
            ('AGY-A','M3-LINE-1',7,'Reconciled','reconcile',
             2,38.18,38.18,'{}','{}',
             '2026-10-28T12:00:00Z',
             clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Revision gap accepted';
    EXCEPTION
        WHEN check_violation THEN NULL;
    END;

    BEGIN
        INSERT INTO revenue_line
            (agency_id,id,case_id,child_id,service_id,
             authorization_id,authorization_version,
             service_date,policy_id,policy_version,
             rate_id,rate_version,created_at,created_by)
        VALUES
            ('AGY-A','M3-DUPLICATE-DAY','DEMO-001',
             'CHD-001','SVC-SC-001','AUTH-SC-001',2,
             '2026-10-27','SYNTHETIC-SC-BILLING',1,
             'SYNTHETIC-RATE-V1',1,
             clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Duplicate original billing day accepted';
    EXCEPTION
        WHEN unique_violation THEN NULL;
    END;

    BEGIN
        INSERT INTO revenue_line
            (agency_id,id,case_id,child_id,service_id,
             authorization_id,authorization_version,
             service_date,policy_id,policy_version,
             rate_id,rate_version,created_at,created_by)
        VALUES
            ('AGY-A','M3-LEGACY-DAY','DEMO-001',
             'CHD-001','SVC-SC-001','AUTH-SC-001',1,
             '2026-10-26','SYNTHETIC-SC-BILLING',1,
             'SYNTHETIC-RATE-V1',1,
             clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Legacy billing day silently duplicated';
    EXCEPTION
        WHEN check_violation THEN NULL;
    END;
END;
$$;

INSERT INTO revenue_revision
    (agency_id,line_id,revision,state,operation,
     units,amount,paid_amount,input_json,result_json,
     effective_at,created_at,created_by)
VALUES
    ('AGY-A','M3-LINE-1',5,
     'RemittanceRecorded','post_payment',
     2,38.18,38.18,'{}','{}',
     '2026-10-28T12:00:00Z',
     clock_timestamp(),'OSC-001');

INSERT INTO revenue_payment
    (agency_id,remittance_id,case_id,service_id,
     line_id,revision,submission_id,evidence_id,
     amount,effective_at,created_at,created_by)
VALUES
    ('AGY-A','M3-REMITTANCE','DEMO-001','SVC-SC-001',
     'M3-LINE-1',5,'M3-SUBMISSION','M3-PROBE-PAYMENT',
     38.18,'2026-10-28T12:00:00Z',
     clock_timestamp(),'OSC-001');

INSERT INTO revenue_request
    (agency_id,id,actor_id,case_id,service_id,line_id,
     result_revision,idempotency_key,request_hash,
     outcome,result_json,created_at,created_by)
VALUES
    ('AGY-A','M3-RECEIPT','OSC-001',
     'DEMO-001','SVC-SC-001','M3-LINE-1',
     5,'M3-PAYMENT-KEY',repeat('1',64),
     'Applied','{}',clock_timestamp(),'OSC-001');

DO $$
DECLARE
    relation_name text;
    visible boolean;
BEGIN
    BEGIN
        INSERT INTO revenue_payment
            (agency_id,remittance_id,case_id,service_id,
             line_id,revision,submission_id,evidence_id,
             amount,effective_at,created_at,created_by)
        VALUES
            ('AGY-A','M3-REMITTANCE','DEMO-001',
             'SVC-SC-001','M3-LINE-1',5,
             'M3-SUBMISSION','M3-PROBE-PAYMENT',
             38.18,'2026-10-28T12:00:00Z',
             clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Duplicate payment posting accepted';
    EXCEPTION
        WHEN unique_violation THEN NULL;
    END;

    BEGIN
        INSERT INTO revenue_request
            (agency_id,id,actor_id,case_id,service_id,
             line_id,result_revision,idempotency_key,
             request_hash,outcome,result_json,
             created_at,created_by)
        VALUES
            ('AGY-A','M3-CONFLICT-RECEIPT','OSC-001',
             'DEMO-001','SVC-SC-001','M3-LINE-1',
             5,'M3-PAYMENT-KEY',repeat('2',64),
             'Applied','{}',clock_timestamp(),'OSC-001');

        RAISE EXCEPTION 'Duplicate request identity accepted';
    EXCEPTION
        WHEN unique_violation THEN NULL;
    END;

    IF (SELECT sum(amount) FROM revenue_payment)
        IS DISTINCT FROM 38.18::numeric
    THEN
        RAISE EXCEPTION 'Duplicate financial effect detected';
    END IF;

    PERFORM set_config(
        'eisc.agency_id','BOGUS-AGENCY',true);

    FOREACH relation_name IN ARRAY ARRAY[
        'revenue_evidence',
        'revenue_line',
        'revenue_revision',
        'revenue_request',
        'revenue_payment',
        'revenue_unit_consumption'
    ]
    LOOP
        EXECUTE format(
            'SELECT EXISTS (SELECT 1 FROM %I)',
            relation_name)
        INTO visible;

        IF visible THEN
            RAISE EXCEPTION 'Revenue tenant leak: %',
                relation_name;
        END IF;
    END LOOP;

    PERFORM set_config('eisc.agency_id','AGY-A',true);

    IF NOT EXISTS (
        SELECT 1 FROM revenue_payment
        WHERE remittance_id = 'M3-REMITTANCE'
    ) THEN
        RAISE EXCEPTION 'Revenue tenant positive control failed';
    END IF;
END;
$$;

RESET ROLE;

-- Verify database triggers independently of runtime grants.
DO $$
BEGIN
    BEGIN
        UPDATE revenue_revision
        SET amount = 0
        WHERE line_id = 'M3-LINE-1'
          AND revision = 4;

        RAISE EXCEPTION 'Revenue revision was overwritten';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        DELETE FROM revenue_payment
        WHERE remittance_id = 'M3-REMITTANCE';

        RAISE EXCEPTION 'Revenue payment was deleted';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    BEGIN
        UPDATE billing_line
        SET paid_amount = 0
        WHERE id = 'L01';

        RAISE EXCEPTION 'Original paid history was overwritten';
    EXCEPTION
        WHEN SQLSTATE '55000' THEN NULL;
    END;

    IF (SELECT paid_amount FROM billing_line
        WHERE id = 'L01')
        IS DISTINCT FROM 38.18::numeric
    THEN
        RAISE EXCEPTION 'Original payment was not preserved';
    END IF;

    IF NOT eisc_verify_audit_chain() THEN
        RAISE EXCEPTION 'Existing audit chain invalid';
    END IF;
END;
$$;

ROLLBACK;

SELECT 'M3_REVENUE_SCHEMA_ACCEPTANCE_PASS';
