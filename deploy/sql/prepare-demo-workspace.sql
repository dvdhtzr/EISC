\set ON_ERROR_STOP on

-- Demo Mode only. Extends the DEMO-001 seed so that the coordinator, billing,
-- evaluation and supervision screens have authorized synthetic work. Safe to run again: the
-- initializer runs it before and after calculating the demo billing line.
--
-- DEMO-001.sql stays unchanged because the acceptance suites assert its exact
-- facts. The credential values below are not valid Argon2id or TOTP material,
-- so password sign-in to these accounts remains impossible.
BEGIN;

DO $$
DECLARE
    known_at timestamptz := clock_timestamp();
BEGIN
    IF current_database() !~ '^(eisc_demo(_[a-z0-9_]+)?|eisc_accept_[0-9a-f]+)$' THEN
        RAISE EXCEPTION 'Demo preparation refused outside a disposable demo database';
    END IF;

    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    -- One demo identity works all four queues.
    UPDATE user_account
    SET disabled_at = NULL,
        argon2_hash = 'DEMO-MODE-NO-SIGN-IN',
        totp_secret = 'DEMO-MODE-NO-SIGN-IN',
        roles = ARRAY['coordinator','supervisor','biller','evaluator']
    WHERE agency_id = 'AGY-A'
      AND id = 'OSC-001'
      AND created_by = 'SYNTHETIC-SEED'
      AND (disabled_at IS NOT NULL
           OR NOT roles @> ARRAY['coordinator','supervisor','biller','evaluator']);

    IF NOT EXISTS (
        SELECT 1 FROM user_account
        WHERE agency_id = 'AGY-A' AND id = 'OSC-001'
          AND created_by = 'SYNTHETIC-SEED' AND disabled_at IS NULL
    ) THEN
        RAISE EXCEPTION 'The DEMO-001 synthetic coordinator is not seeded';
    END IF;

    -- A reviewer may approve only a calculation that already exists, so this
    -- takes effect on the first run after the billing line was calculated.
    INSERT INTO revenue_evidence
        (agency_id,id,case_id,service_id,event_id,source_blob_id,kind,payload,
         effective_at,created_at,created_by)
    SELECT 'AGY-A','DEMO-ELIGIBILITY','DEMO-001','SVC-DEMO-SC',NULL,
           'BLOB-DEMO-BILLING','eligibility',
           '{"lineId":"DEMO-LINE-001","day":"2026-10-27","authorizationVersion":1,"eventIds":["DEMO-CALL-PARENT","DEMO-CALL-STAFFING"],"approved":true,"credentialsVerified":true,"duplicateClear":true,"timingClear":true}',
           known_at,known_at,'DEMO-REVIEWER'
    FROM revenue_line
    WHERE agency_id = 'AGY-A' AND id = 'DEMO-LINE-001'
    ON CONFLICT DO NOTHING;

    -- The four separate checks that release needs, all passed.
    INSERT INTO revenue_evidence
        (agency_id,id,case_id,service_id,event_id,source_blob_id,kind,payload,
         effective_at,created_at,created_by)
    SELECT 'AGY-A','DEMO-CHECK-'||upper(c.kind),'DEMO-001','SVC-DEMO-SC',NULL,
           'BLOB-DEMO-BILLING','release_check',
           jsonb_build_object('lineId','DEMO-LINE-001','day','2026-10-27','authorizationVersion',1,
               'eventIds',jsonb_build_array('DEMO-CALL-PARENT','DEMO-CALL-STAFFING'),'check',c.kind,'result','passed'),
           known_at,known_at,'DEMO-REVIEWER'
    FROM revenue_line
    CROSS JOIN (VALUES ('credentials'),('order'),('signatures'),('notes')) c(kind)
    WHERE agency_id = 'AGY-A' AND id = 'DEMO-LINE-001'
    ON CONFLICT DO NOTHING;

    INSERT INTO revenue_evidence
        (agency_id,id,case_id,service_id,event_id,source_blob_id,kind,payload,
         effective_at,created_at,created_by)
    SELECT 'AGY-A','DEMO-SUBMISSION-APPROVAL','DEMO-001','SVC-DEMO-SC',NULL,
           'BLOB-DEMO-BILLING','submission',
           '{"lineId":"DEMO-LINE-001","submissionId":"DEMO-CLAIM-001","units":2,"amount":38.18,"authorizationVersion":1,"approved":true}',
           known_at,known_at,'DEMO-REVIEWER'
    FROM revenue_line
    WHERE agency_id = 'AGY-A' AND id = 'DEMO-LINE-001'
    ON CONFLICT DO NOTHING;

    IF EXISTS (SELECT 1 FROM user_account
               WHERE agency_id = 'AGY-A' AND id = 'DEMO-REVIEWER') THEN
        RETURN;
    END IF;

    -- Evidence must be reviewed by someone other than the person using it.
    INSERT INTO person
        (agency_id,id,kind,verified_identity,display_name,created_by,created_at)
    VALUES
        ('AGY-A','PERSON-DEMO-REVIEWER','staff',true,
         'Synthetic Reviewer','DEMO-SEED',known_at);

    INSERT INTO user_account
        (agency_id,id,person_id,username,roles,argon2_hash,totp_secret,
         created_by,created_at)
    VALUES
        ('AGY-A','DEMO-REVIEWER','PERSON-DEMO-REVIEWER','demo-reviewer',
         ARRAY['supervisor'],'DEMO-MODE-NO-SIGN-IN','DEMO-MODE-NO-SIGN-IN',
         'DEMO-SEED',known_at);

    INSERT INTO assignment
        (agency_id,id,case_id,agency_user_id,role,scope,"start",
         approver_id,created_by,created_at)
    SELECT 'AGY-A','DEMO-ASGN-' || upper(scope) || '-' || actor,'DEMO-001',
           actor,role,scope,known_at,'DEMO-REVIEWER','DEMO-SEED',known_at
    FROM (VALUES
        ('OSC-001','coordinator','staffing'),
        ('OSC-001','coordinator','evaluation'),
        ('OSC-001','biller','billing'),
        ('OSC-001','supervisor','coordination_assignment'),
        ('DEMO-REVIEWER','supervisor','documents_review')
    ) AS scopes(actor,role,scope);

    -- Reviewed evidence for the two open seeded tasks and for billing.
    INSERT INTO blob
        (agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
    SELECT 'AGY-A',id,'originals',
           encode(sha256(convert_to(content,'UTF8')),'hex'),
           octet_length(convert_to(content,'UTF8')),
           'text/plain','DEMO-REVIEWER',known_at
    FROM (VALUES
        ('BLOB-DEMO-VISIT','Synthetic confirmation of the first speech visit.'),
        ('BLOB-DEMO-HEALTH','Synthetic signed health evidence.'),
        ('BLOB-DEMO-BILLING','Synthetic billing evidence review.')
    ) AS documents(id,content);

    INSERT INTO event
        (agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,
         confirmed_facts,source_blob_id,bt_effective_at,st_known_at,
         created_by,created_at)
    VALUES
        ('AGY-A','DEMO-SPEECH-FIRST','DEMO-001','first_visit',
         'DEMO-REVIEWER','written',
         '2026-10-30T14:00:00Z','2026-10-30T14:30:00Z',
         '[{"id":"SVC-SPCH-001","text":"Synthetic first speech visit took place October 30.","attributedTo":"synthetic reviewer"}]',
         'BLOB-DEMO-VISIT','2026-10-30T14:00:00Z',known_at,
         'DEMO-REVIEWER',known_at),
        ('AGY-A','DEMO-HEALTH-RECEIVED','DEMO-001',
         'signed_health_evidence_received',
         'DEMO-REVIEWER','written',NULL,NULL,
         '[{"id":"health-document","text":"Synthetic signed health evidence received.","attributedTo":"synthetic reviewer"}]',
         'BLOB-DEMO-HEALTH','2026-10-30T15:00:00Z',known_at,
         'DEMO-REVIEWER',known_at);

    INSERT INTO case_stage_evidence
        (agency_id,id,case_id,kind,blob_id,event_id,service_id,reviewer_id,
         created_by,created_at)
    VALUES
        ('AGY-A','DEMO-VERIFIED-VISIT','DEMO-001','verified_first_visit',
         'BLOB-DEMO-VISIT','DEMO-SPEECH-FIRST','SVC-SPCH-001',
         'DEMO-REVIEWER','DEMO-REVIEWER',known_at),
        ('AGY-A','DEMO-VERIFIED-HEALTH','DEMO-001','signed_health_evidence',
         'BLOB-DEMO-HEALTH','DEMO-HEALTH-RECEIVED',NULL,
         'DEMO-REVIEWER','DEMO-REVIEWER',known_at);

    -- DEMO-001 already holds a paid claim for October 26, and that claim
    -- keeps its authorization in review. The demo billing line therefore uses
    -- its own service, authorization and day, with the T04 fixture's lengths.
    INSERT INTO service
        (agency_id,id,case_id,plan_id,plan_version,discipline,frequency,
         duration_minutes,mode,location,status,created_by,created_at)
    SELECT agency_id,'SVC-DEMO-SC',case_id,plan_id,plan_version,discipline,
           frequency,duration_minutes,mode,location,status,'DEMO-SEED',known_at
    FROM service
    WHERE agency_id = 'AGY-A' AND id = 'SVC-SC-001';

    INSERT INTO "authorization"
        (agency_id,id,version,service_id,start_date,end_date,balance_units,
         created_by,created_at)
    VALUES
        ('AGY-A','AUTH-DEMO-SC',1,'SVC-DEMO-SC','2026-10-12','2027-01-31',40,
         'DEMO-SEED',known_at);

    UPDATE service
    SET authorization_id = 'AUTH-DEMO-SC', authorization_version = 1
    WHERE agency_id = 'AGY-A' AND id = 'SVC-DEMO-SC';

    INSERT INTO event
        (agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,
         confirmed_facts,source_blob_id,bt_effective_at,st_known_at,
         created_by,created_at)
    SELECT 'AGY-A',id,'DEMO-001',kind,'OSC-001','live_phone',
           start_ts,end_ts,facts::jsonb,'BLOB-DEMO-BILLING',start_ts,known_at,
           'DEMO-SEED',known_at
    FROM (VALUES
        ('DEMO-CALL-PARENT','service_coordination',
         timestamptz '2026-10-27T13:02:00Z',timestamptz '2026-10-27T13:11:00Z',
         '[{"id":"F1","text":"Synthetic call back to the parent.","attributedTo":"osc"}]'),
        ('DEMO-CALL-STAFFING','staffing_call',
         timestamptz '2026-10-27T13:16:00Z',timestamptz '2026-10-27T13:23:00Z',
         '[{"id":"F1","text":"Synthetic staffing follow-up.","attributedTo":"osc"}]')
    ) AS calls(id,kind,start_ts,end_ts,facts);

    INSERT INTO revenue_evidence
        (agency_id,id,case_id,service_id,event_id,source_blob_id,kind,payload,
         effective_at,created_at,created_by)
    SELECT 'AGY-A',e.id || '-' || upper(source.kind),
           'DEMO-001','SVC-DEMO-SC',e.id,'BLOB-DEMO-BILLING',source.kind,
           CASE source.kind
               WHEN 'interval' THEN jsonb_build_object(
                   'start',e.start_ts,'end',e.end_ts)
               ELSE '{"numerator":1,"denominator":1}'::jsonb
           END,
           known_at,known_at,'DEMO-REVIEWER'
    FROM event e
    CROSS JOIN (VALUES ('interval'),('allocation')) AS source(kind)
    WHERE e.agency_id = 'AGY-A'
      AND e.id IN ('DEMO-CALL-PARENT','DEMO-CALL-STAFFING');
END;
$$;

-- Closing steps. The family opted out of the district notification. No approval
-- to close is seeded, so the demo can record the plan but DEMO-001 stays open.
DO $$
DECLARE
    known_at timestamptz := clock_timestamp();
BEGIN
    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    IF EXISTS (SELECT 1 FROM assignment
               WHERE agency_id = 'AGY-A'
                 AND id = 'DEMO-ASGN-TRANSITION-OSC-001') THEN
        RETURN;
    END IF;

    INSERT INTO assignment
        (agency_id,id,case_id,agency_user_id,role,scope,"start",
         approver_id,created_by,created_at)
    VALUES
        ('AGY-A','DEMO-ASGN-TRANSITION-OSC-001','DEMO-001','OSC-001',
         'coordinator','transition',known_at,'DEMO-REVIEWER','DEMO-SEED',known_at);

    INSERT INTO policy_rule
        (agency_id,id,jurisdiction,activity,source_doc_id,section,
         effective_from,rule_json,version,created_by,created_at)
    SELECT 'AGY-A','DEMO-TRANSITION','SYNTHETIC','transition',
           'SYNTHETIC-NOT-AUTHORITATIVE','demo','2026-01-01',
           '{"late_referral_days_before_birthday":45,
             "late_eligibility_days_before_birthday":90,
             "cpse_eligibility_bands":[{
                 "birth_start":"2024-01-01","birth_end":"2024-06-30",
                 "eligibility_start":"2027-01-02","eligibility_end":"2027-08-31"}]}',
           1,'DEMO-SEED',known_at
    WHERE NOT EXISTS (SELECT 1 FROM policy_rule
                      WHERE agency_id = 'AGY-A' AND activity = 'transition');

    -- The seeded family opt-out, verified by the independent reviewer.
    INSERT INTO case_stage_evidence
        (agency_id,id,case_id,kind,blob_id,event_id,reviewer_id,created_by,created_at)
    SELECT 'AGY-A','DEMO-VERIFIED-OPT-OUT','DEMO-001','written_opt_out',
           source_blob_id,id,'DEMO-REVIEWER','DEMO-REVIEWER',known_at
    FROM event
    WHERE agency_id = 'AGY-A' AND id = 'CPSE-OPTOUT';
END;
$$;

-- Evaluation, first-visit and supervision work. A supervisor cannot decide on a
-- case they coordinate, so DEMO-002 belongs to another coordinator, and a second
-- one can cover it or take it over. Neither account can sign in.
DO $$
DECLARE
    known_at timestamptz := clock_timestamp();
BEGIN
    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    IF EXISTS (SELECT 1 FROM "case"
               WHERE agency_id = 'AGY-A' AND id = 'DEMO-002') THEN
        RETURN;
    END IF;

    -- Its first-visit task is opened from the screen, after the service-start
    -- dates are recorded.
    INSERT INTO service
        (agency_id,id,case_id,plan_id,plan_version,discipline,frequency,
         duration_minutes,mode,location,status,created_by,created_at)
    SELECT agency_id,'SVC-DEMO-OT',case_id,plan_id,plan_version,
           'occupational_therapy',frequency,duration_minutes,mode,location,
           'accepted_no_first_visit','DEMO-SEED',known_at
    FROM service
    WHERE agency_id = 'AGY-A' AND id = 'SVC-SPCH-001';

    INSERT INTO person
        (agency_id,id,kind,verified_identity,display_name,birth_date,
         created_by,created_at)
    VALUES
        ('AGY-A','PERSON-DEMO-COORD-A','staff',true,
         'Synthetic Coordinator A',NULL,'DEMO-SEED',known_at),
        ('AGY-A','PERSON-DEMO-COORD-B','staff',true,
         'Synthetic Coordinator B',NULL,'DEMO-SEED',known_at),
        ('AGY-A','CHD-DEMO-002','child',true,
         'Synthetic Child Two','2025-03-01','DEMO-SEED',known_at);

    INSERT INTO user_account
        (agency_id,id,person_id,username,roles,argon2_hash,totp_secret,
         created_by,created_at)
    SELECT 'AGY-A','DEMO-COORD-' || letter,'PERSON-DEMO-COORD-' || letter,
           'demo-coordinator-' || lower(letter),ARRAY['coordinator'],
           'DEMO-MODE-NO-SIGN-IN','DEMO-MODE-NO-SIGN-IN','DEMO-SEED',known_at
    FROM (VALUES ('A'),('B')) AS accounts(letter);

    INSERT INTO "case"
        (agency_id,id,child_id,referral_date,assigned_coordinator_id,status,
         created_by,created_at)
    VALUES
        ('AGY-A','DEMO-002','CHD-DEMO-002',(known_at - interval '20 days')::date,
         'DEMO-COORD-A','open','DEMO-SEED',known_at);

    -- M25: both coordinators may bill, and DEMO-002's coverage takes the escrow route.
    INSERT INTO billing_authority
        (agency_id,id,kind,account_id,starts_on,reference,basis,entered_by,created_at)
    SELECT 'AGY-A','5eed00000000000000000000000000' || code,'rendering','DEMO-COORD-' || letter,
           '2026-01-01','Synthetic coordinator enrollment','invented','DEMO-SEED',known_at
    FROM (VALUES ('A','0a'),('B','0b')) AS people(letter,code);

    INSERT INTO family_record
        (agency_id,id,case_id,kind,subject,change,valid_from,details,
         source,recorded_by,created_at)
    VALUES
        ('AGY-A','5eed0000000000000000000000000102','DEMO-002','insurance',
         '5eed0000000000000000000000000102','new','2026-09-01',
         '{"coverage":"commercial","insurer":"Synthetic Health Plan"}','Synthetic seed','DEMO-COORD-A',known_at);

    INSERT INTO assignment
        (agency_id,id,case_id,agency_user_id,role,scope,"start",
         approver_id,created_by,created_at)
    SELECT 'AGY-A','DEMO-ASGN-' || case_id || '-' || upper(scope) || '-' || role,
           case_id,actor,role,scope,known_at,'DEMO-REVIEWER','DEMO-SEED',known_at
    FROM (VALUES
        ('DEMO-001','OSC-001','evaluator','evaluation'),
        ('DEMO-002','DEMO-COORD-A','coordinator','events'),
        ('DEMO-002','DEMO-COORD-A','coordinator','intake'),
        ('DEMO-002','OSC-001','supervisor','coordination_assignment')
    ) AS scopes(case_id,actor,role,scope);

    INSERT INTO task
        (agency_id,id,case_id,kind,owner_id,due_at,deadline_basis,status,
         created_by,created_at)
    SELECT 'AGY-A','TASK-DEMO-002-' || label,'DEMO-002',kind,'DEMO-COORD-A',
           date_trunc('hour',known_at) + due,'synthetic_followup','open',
           'DEMO-SEED',known_at
    FROM (VALUES
        ('CONTACT','initial_contact',interval '-1 day'),
        ('APPOINTMENT','initial_appointment',interval '2 days'),
        ('DAY45','referral_day_45',interval '24 days')
    ) AS tasks(label,kind,due);
END;
$$;

-- Billing and reconciliation work. Nobody may approve a claim they worked on, so
-- a second biller records the claims that the demo identity can only finish, and
-- the demo identity reviews DEMO-002, which that biller handles. The application
-- itself then calculates and records these lines (--prepare-demo-billing).
DO $$
DECLARE
    known_at timestamptz := clock_timestamp();
BEGIN
    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    IF EXISTS (SELECT 1 FROM user_account
               WHERE agency_id = 'AGY-A' AND id = 'DEMO-BILLER') THEN
        RETURN;
    END IF;

    INSERT INTO person
        (agency_id,id,kind,verified_identity,display_name,created_by,created_at)
    VALUES
        ('AGY-A','PERSON-DEMO-BILLER','staff',true,
         'Synthetic Biller','DEMO-SEED',known_at);

    INSERT INTO user_account
        (agency_id,id,person_id,username,roles,argon2_hash,totp_secret,
         created_by,created_at)
    VALUES
        ('AGY-A','DEMO-BILLER','PERSON-DEMO-BILLER','demo-biller',
         ARRAY['biller'],'DEMO-MODE-NO-SIGN-IN','DEMO-MODE-NO-SIGN-IN',
         'DEMO-SEED',known_at);

    INSERT INTO assignment
        (agency_id,id,case_id,agency_user_id,role,scope,"start",
         approver_id,created_by,created_at)
    SELECT 'AGY-A','DEMO-ASGN-' || case_id || '-' || upper(scope) || '-' || actor,
           case_id,actor,role,scope,known_at,'DEMO-REVIEWER','DEMO-SEED',known_at
    FROM (VALUES
        ('DEMO-001','DEMO-BILLER','biller','billing'),
        ('DEMO-002','DEMO-BILLER','biller','billing'),
        ('DEMO-001','DEMO-REVIEWER','supervisor','billing_review'),
        ('DEMO-002','OSC-001','supervisor','billing_review')
    ) AS scopes(case_id,actor,role,scope);

    INSERT INTO plan
        (agency_id,id,case_id,version,signed_at,effective_from,
         document_blob_id,created_by,created_at)
    SELECT agency_id,'IFSP-DEMO-002','DEMO-002',1,signed_at,effective_from,
           document_blob_id,'DEMO-SEED',known_at
    FROM plan
    WHERE agency_id = 'AGY-A' AND id = 'IFSP-001'
    ORDER BY version DESC LIMIT 1;

    INSERT INTO service
        (agency_id,id,case_id,plan_id,plan_version,discipline,frequency,
         duration_minutes,mode,location,status,created_by,created_at)
    SELECT agency_id,'SVC-DEMO-002-SC','DEMO-002','IFSP-DEMO-002',1,discipline,
           frequency,duration_minutes,mode,location,status,'DEMO-SEED',known_at
    FROM service
    WHERE agency_id = 'AGY-A' AND id = 'SVC-SC-001';

    INSERT INTO "authorization"
        (agency_id,id,version,service_id,start_date,end_date,balance_units,
         created_by,created_at)
    VALUES
        ('AGY-A','AUTH-DEMO-002-SC',1,'SVC-DEMO-002-SC','2026-10-12','2027-01-31',40,
         'DEMO-SEED',known_at);

    UPDATE service
    SET authorization_id = 'AUTH-DEMO-002-SC', authorization_version = 1
    WHERE agency_id = 'AGY-A' AND id = 'SVC-DEMO-002-SC';

    INSERT INTO event
        (agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,
         confirmed_facts,source_blob_id,bt_effective_at,st_known_at,
         created_by,created_at)
    SELECT 'AGY-A',id,case_id,kind,author,'live_phone',start_ts,
           start_ts + minutes * interval '1 minute',
           '[{"id":"F1","text":"Synthetic billable call.","attributedTo":"osc"}]'::jsonb,
           'BLOB-DEMO-BILLING',start_ts,known_at,'DEMO-SEED',known_at
    FROM (VALUES
        ('DEMO-CALL-1028-A','DEMO-001','service_coordination','OSC-001',timestamptz '2026-10-28T13:02:00Z',9),
        ('DEMO-CALL-1028-B','DEMO-001','staffing_call','OSC-001',timestamptz '2026-10-28T13:16:00Z',7),
        ('DEMO-CALL-1029-A','DEMO-001','service_coordination','OSC-001',timestamptz '2026-10-29T14:00:00Z',9),
        ('DEMO-CALL-1029-B','DEMO-001','staffing_call','OSC-001',timestamptz '2026-10-29T14:20:00Z',7),
        ('DEMO-CALL-1102-A','DEMO-001','service_coordination','OSC-001',timestamptz '2026-11-02T14:30:00Z',12),
        ('DEMO-CALL-1110-A','DEMO-002','service_coordination','DEMO-COORD-A',timestamptz '2026-11-10T15:00:00Z',9),
        ('DEMO-CALL-1110-B','DEMO-002','staffing_call','DEMO-COORD-A',timestamptz '2026-11-10T15:15:00Z',7),
        ('DEMO-CALL-1111-A','DEMO-002','service_coordination','DEMO-COORD-A',timestamptz '2026-11-11T15:00:00Z',14)
    ) AS calls(id,case_id,kind,author,start_ts,minutes);

    -- The calls of November 11 stay unconfirmed, for the billing review page.
    INSERT INTO revenue_evidence
        (agency_id,id,case_id,service_id,event_id,source_blob_id,kind,payload,
         effective_at,created_at,created_by)
    SELECT 'AGY-A',e.id || '-' || upper(source.kind),e.case_id,
           CASE e.case_id WHEN 'DEMO-001' THEN 'SVC-DEMO-SC' ELSE 'SVC-DEMO-002-SC' END,
           e.id,'BLOB-DEMO-BILLING',source.kind,
           CASE source.kind
               WHEN 'interval' THEN jsonb_build_object(
                   'start',e.start_ts,'end',e.end_ts)
               ELSE '{"numerator":1,"denominator":1}'::jsonb
           END,
           known_at,known_at,'DEMO-REVIEWER'
    FROM event e
    CROSS JOIN (VALUES ('interval'),('allocation')) AS source(kind)
    WHERE e.agency_id = 'AGY-A'
      AND e.id IN ('DEMO-CALL-1028-A','DEMO-CALL-1028-B','DEMO-CALL-1029-A',
                   'DEMO-CALL-1029-B','DEMO-CALL-1102-A','DEMO-CALL-1110-A',
                   'DEMO-CALL-1110-B');
END;
$$;

-- Reviewer exports. Kept apart from the blocks above, which skip a demo that was
-- prepared by an earlier version. An assignment that was ended stays ended.
DO $$
BEGIN
    PERFORM set_config('eisc.agency_id', 'AGY-A', true);

    INSERT INTO assignment
        (agency_id,id,case_id,agency_user_id,role,scope,"start",
         approver_id,created_by,created_at)
    SELECT 'AGY-A',id,case_id,'OSC-001','supervisor','audit_export',
           clock_timestamp(),'DEMO-REVIEWER','DEMO-SEED',clock_timestamp()
    FROM (VALUES
        ('DEMO-ASGN-AUDIT_EXPORT-OSC-001','DEMO-001'),
        ('DEMO-ASGN-DEMO-002-AUDIT_EXPORT-supervisor','DEMO-002')
    ) AS exports(id,case_id)
    WHERE NOT EXISTS (SELECT 1 FROM assignment a
                      WHERE a.agency_id = 'AGY-A' AND a.id = exports.id);
END;
$$;

COMMIT;
