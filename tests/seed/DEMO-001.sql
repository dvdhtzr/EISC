\set ON_ERROR_STOP on

BEGIN;

SELECT set_config('eisc.agency_id', 'AGY-A', true);

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM agency) THEN
        RAISE EXCEPTION
            'DEMO-001 seed requires an empty synthetic database';
    END IF;
END;
$$;

INSERT INTO agency
    (id,agency_id,name,iana_tz,singleton,
     created_by,created_at)
VALUES
    ('AGY-A','AGY-A','Agency A (fictional)',
     'America/New_York',true,
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

INSERT INTO person
    (agency_id,id,kind,verified_identity,
     display_name,birth_date,created_by,created_at)
VALUES
    ('AGY-A','CHD-001','child',true,
     'Maya Example','2024-03-04',
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','PRN-001','parent',true,
     'Avery Example',NULL,
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','PERSON-OSC','staff',true,
     'Synthetic Coordinator',NULL,
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','AGY-A-STAFFER-001','staff',true,
     'Synthetic Staffer',NULL,
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

-- Seed users remain disabled. The isolated acceptance harness
-- may explicitly activate a fictional test account.
INSERT INTO user_account
    (agency_id,id,person_id,username,roles,
     disabled_at,created_by,created_at)
VALUES
    ('AGY-A','OSC-001','PERSON-OSC','synthetic-osc',
     ARRAY['coordinator'],'2026-09-01T12:00:00Z',
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

INSERT INTO "case"
    (agency_id,id,child_id,referral_date,
     assigned_coordinator_id,status,created_by,created_at)
VALUES
    ('AGY-A','DEMO-001','CHD-001','2026-09-01',
     'OSC-001','open',
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

INSERT INTO assignment
    (agency_id,id,case_id,agency_user_id,role,scope,
     "start",approver_id,created_by,created_at)
VALUES
    ('AGY-A','ASGN-001','DEMO-001','OSC-001',
     'coordinator','events','2026-09-01T12:00:00Z',
     'OSC-001','SYNTHETIC-SEED','2026-09-01T12:00:00Z');

-- These addresses are calculated from the actual seed files.
-- The acceptance harness must provision matching native blob objects.
INSERT INTO blob
    (agency_id,id,bucket,hash,length_bytes,
     content_type,created_by,created_at)
VALUES
    ('AGY-A','BLOB-PLAN','originals',
     '88855dbb59a9d3a1a02fb56a44b165358953902eea00072d2070effe97f32252',197,'text/plain',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','BLOB-CONSENT','originals',
     '441bc9f680fef3b5920f000a6b3b9463cde2df013262c91ec2b89574e1dc58cf',111,'text/plain',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','BLOB-OPTOUT','originals',
     'b811893f90d7f6826acb2f5c29f3768e1df2897406f14c0074654b8bebe457c5',121,'text/plain',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z'),
    ('AGY-A','BLOB-CONTACT','originals',
     'da3461fb0397e33f1d2e2c8578d00ac6b638095b527b411d5fcd4365265f68f6',133,'text/plain',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z');

INSERT INTO plan
    (agency_id,id,case_id,version,signed_at,
     effective_from,document_blob_id,created_by,created_at)
VALUES
    ('AGY-A','IFSP-001','DEMO-001',1,
     '2026-10-12T12:00:00Z','2026-10-12',
     'BLOB-PLAN','SYNTHETIC-SEED','2026-10-12T12:00:00Z');

INSERT INTO service
    (agency_id,id,case_id,plan_id,plan_version,
     discipline,frequency,duration_minutes,mode,location,
     status,created_by,created_at)
VALUES
    ('AGY-A','SVC-SPCH-001','DEMO-001','IFSP-001',1,
     'speech','2x weekly',30,'home','home',
     'accepted_no_first_visit',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','SVC-SI-001','DEMO-001','IFSP-001',1,
     'special_instruction','2x weekly',60,'home','home',
     'in_progress',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','SVC-SC-001','DEMO-001','IFSP-001',1,
     'service_coordination','as authorized',15,
     'coordination','agency',
     'in_progress',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z');

INSERT INTO "authorization"
    (agency_id,id,service_id,start_date,end_date,
     balance_units,version,created_by,created_at)
VALUES
    ('AGY-A','AUTH-SPCH-001','SVC-SPCH-001',
     '2026-10-12','2027-01-31',40,1,
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','AUTH-SI-001','SVC-SI-001',
     '2026-10-12','2027-01-31',40,1,
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z'),
    ('AGY-A','AUTH-SC-001','SVC-SC-001',
     '2026-10-12','2027-01-31',40,1,
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z');

UPDATE service
SET authorization_id =
    CASE id
        WHEN 'SVC-SPCH-001' THEN 'AUTH-SPCH-001'
        WHEN 'SVC-SI-001' THEN 'AUTH-SI-001'
        WHEN 'SVC-SC-001' THEN 'AUTH-SC-001'
    END,
    authorization_version = 1
WHERE id IN ('SVC-SPCH-001','SVC-SI-001','SVC-SC-001');

INSERT INTO consent
    (agency_id,id,case_id,service_id,purpose,
     recipients,fields,channel,signer_id,signed_at,
     version,evidence_blob_id,created_by,created_at)
VALUES
    ('AGY-A','CONSENT-SPCH','DEMO-001','SVC-SPCH-001',
     'synthetic-service-coordination',
     ARRAY['coordinator'],ARRAY['service-status'],
     'written','PRN-001','2026-10-12T12:00:00Z',
     1,'BLOB-CONSENT',
     'SYNTHETIC-SEED','2026-10-12T12:00:00Z');

-- Preserve the approved source fixture verbatim in queryable form.
INSERT INTO synthetic_fixture
    (agency_id,id,payload,created_by,created_at)
VALUES
    ('AGY-A','DEMO-001',
     '{
  "$schema_version": "0.1",
  "description": "Seed fixtures for the brief''s acceptance tests (pp. 22, 28). Fields are intentionally sparse in M0 and will be filled in as each milestone unblocks its tests.",
  "agency": {
    "id": "AGY-A",
    "name": "Agency A (fictional)",
    "iana_tz": "America/New_York"
  },
  "cases": [
    {
      "id": "DEMO-001",
      "child": {
        "id": "CHD-001",
        "name": "Maya Example",
        "dob": "2024-03-04"
      },
      "parent": {
        "id": "PRN-001",
        "name": "Avery Example",
        "preferred_contact_after": "15:00",
        "telehealth_speech_declined": true
      },
      "referral_date": "2026-09-01",
      "ifsp": {
        "id": "IFSP-001",
        "version": 1,
        "signed_at": "2026-10-12",
        "services": [
          {
            "id": "SVC-SPCH-001",
            "discipline": "speech",
            "frequency": "2x weekly",
            "duration_min": 30,
            "mode": "home",
            "authorization_id": "AUTH-SPCH-001",
            "status": "accepted_no_first_visit"
          },
          {
            "id": "SVC-SI-001",
            "discipline": "special_instruction",
            "frequency": "2x weekly",
            "duration_min": 60,
            "mode": "home",
            "authorization_id": "AUTH-SI-001",
            "status": "in_progress",
            "first_visit_on": "2026-10-15"
          }
        ]
      },
      "events": [
        {
          "id": "E01",
          "kind": "service_coordination",
          "channel": "live_phone",
          "start": "2026-10-26T09:02:00-04:00",
          "end":   "2026-10-26T09:11:00-04:00",
          "participant": "PRN-001",
          "facts": [
            { "id": "F1", "text": "Mother reports speech therapy has not started.", "by": "parent" },
            { "id": "F3", "text": "Mother reports special instruction began October 15.", "by": "parent" },
            { "id": "F4", "text": "OSC will check with the agency and call the parent back by October 27.", "by": "osc" }
          ]
        },
        {
          "id": "E02",
          "kind": "staffing_call",
          "channel": "live_phone",
          "start": "2026-10-26T09:16:00-04:00",
          "end":   "2026-10-26T09:23:00-04:00",
          "participant": "AGY-A-STAFFER-001",
          "facts": [
            { "id": "F1", "text": "No therapist assignment for speech yet.", "by": "staffer" }
          ]
        },
        { "id": "E03", "kind": "voicemail",     "start": "2026-10-26T09:27:00-04:00", "end": "2026-10-26T09:29:00-04:00", "excluded": true },
        { "id": "E04", "kind": "written_update","start": "2026-10-26T09:33:00-04:00", "end": "2026-10-26T09:37:00-04:00", "excluded": true },
        { "id": "E05", "kind": "filing",        "start": "2026-10-26T09:40:00-04:00", "end": "2026-10-26T09:45:00-04:00", "excluded": true }
      ]
    }
  ],
  "m1_scenarios": {
    "T01": { "consent_recorded_on": "2026-09-08" },
    "T03": {
      "followup_owner_id": "OSC-001",
      "health_evidence_signed": false,
      "health_evidence_verified": false
    },
    "T05": {
      "missing_end_event_id": "E02",
      "expected_hold_reason": "missing_or_invalid_interval"
    },
    "T07": {
      "written_opt_out_received": "2026-10-26T09:00:00-04:00",
      "notification_review_at": "2026-10-27T09:00:00-04:00",
      "evidence_blob_id": "SYNTHETIC-OPT-OUT"
    },
    "T10": {
      "authorization_id": "AUTH-SPCH-001",
      "service_id": "SVC-SPCH-001",
      "original_version": 1,
      "original_units": 40,
      "replacement_units": 20,
      "requested_frequency": "1x weekly",
      "parent_signed_at": "2026-10-26T09:00:00-04:00",
      "approval_at": "2026-10-28T09:00:00-04:00",
      "effective_on": "2026-11-01"
    }
  },
  "m3_scenarios": {
    "T06": {
      "description": "Synthetic signed correction of E02 to an excluded activity; not production policy.",
      "previous_event_id": "E02",
      "corrected_event_id": "E02-CORRECTED",
      "corrected_kind": "written_update",
      "signer_id": "PRN-001",
      "evidence_id": "SYNTHETIC-SIGNED-CORRECTION",
      "signed_at": "2026-10-28T12:00:00Z",
      "known_at": "2026-10-28T12:05:00Z",
      "signature_verified": true,
      "signer_authorized": true
    },
    "T04": {
      "local_day": "2026-10-26",
      "known_as_of": "2026-10-27T12:00:00Z",
      "policy": {
        "id": "SYNTHETIC-SC-BILLING",
        "version": 1,
        "effective_from": "2026-01-01",
        "terms": {
          "eligibleKinds": [
            "service_coordination",
            "staffing_call"
          ],
          "excludedKinds": [
            "voicemail",
            "written_update",
            "filing"
          ],
          "eligibleChannels": ["live_phone"],
          "splitAtLocalMidnight": true,
          "unitBands": [
            { "minimumMinutes": 6, "maximumMinutes": 15, "units": 1 },
            { "minimumMinutes": 16, "maximumMinutes": 30, "units": 2 },
            { "minimumMinutes": 31, "maximumMinutes": 45, "units": 3 }
          ]
        }
      },
      "rate": {
        "id": "SYNTHETIC-RATE-V1",
        "version": 1,
        "effective_from": "2026-01-01",
        "terms": {
          "currency": "USD",
          "amountPerUnit": 19.09
        }
      },
      "verification": [
        {
          "event_id": "E01",
          "start": "2026-10-26T09:02:00-04:00",
          "end": "2026-10-26T09:11:00-04:00",
          "evidence_id": "SYNTHETIC-VERIFIED-E01",
          "verified": true
        },
        {
          "event_id": "E02",
          "start": "2026-10-26T09:16:00-04:00",
          "end": "2026-10-26T09:23:00-04:00",
          "evidence_id": "SYNTHETIC-VERIFIED-E02",
          "verified": true
        }
      ],
      "allocations": [
        {
          "event_id": "E01",
          "numerator": 1,
          "denominator": 1,
          "evidence_id": "SYNTHETIC-ALLOCATION-E01",
          "verified": true
        },
        {
          "event_id": "E02",
          "numerator": 1,
          "denominator": 1,
          "evidence_id": "SYNTHETIC-ALLOCATION-E02",
          "verified": true
        }
      ]
    }
  },
  "expected_results": {
    "T01": { "referral_date": "2026-09-01", "day_45": "2026-10-15" },
    "T04": { "events_counted": 5, "eligible_minutes": 16, "sc_units": 2, "speech_visits": 0, "amount_usd": "38.18" },
    "T06": { "paid_preserved_usd": "38.18", "flagged_usd": "19.09" }
  }
}'::jsonb,
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z');

-- Populate the five October 26 contact/activity records from
-- the original acceptance fixture rather than retyping facts.
INSERT INTO event
    (agency_id,id,case_id,kind,author_id,participant_id,
     channel,start_ts,end_ts,confirmed_facts,source_blob_id,
     bt_effective_at,st_known_at,created_by,created_at)
SELECT
    'AGY-A',
    e->>'id',
    'DEMO-001',
    e->>'kind',
    'OSC-001',
    e->>'participant',
    coalesce(e->>'channel',e->>'kind'),
    (e->>'start')::timestamptz,
    (e->>'end')::timestamptz,
    coalesce((
        SELECT jsonb_agg(jsonb_build_object(
            'id',f->>'id',
            'text',f->>'text',
            'attributedTo',f->>'by'
        ))
        FROM jsonb_array_elements(
            coalesce(e->'facts','[]'::jsonb)) AS facts(f)
    ),'[]'::jsonb),
    CASE WHEN e->>'id' = 'E01'
         THEN 'BLOB-CONTACT' ELSE NULL END,
    (e->>'start')::timestamptz,
    (e->>'end')::timestamptz + interval '1 minute',
    'SYNTHETIC-SEED',
    (e->>'end')::timestamptz + interval '1 minute'
FROM synthetic_fixture sf
CROSS JOIN LATERAL jsonb_array_elements(
    sf.payload->'cases'->0->'events') AS events(e)
WHERE sf.id = 'DEMO-001';

INSERT INTO event
    (agency_id,id,case_id,kind,author_id,channel,
     confirmed_facts,source_blob_id,
     bt_effective_at,st_known_at,created_by,created_at)
VALUES
    ('AGY-A','SI-FIRST','DEMO-001','first_visit',
     'OSC-001','synthetic_fixture',
     '[{"id":"F1","text":"Special instruction began October 15.","attributedTo":"synthetic fixture"}]',
     NULL,
     '2026-10-15T13:00:00Z','2026-10-15T14:00:00Z',
     'SYNTHETIC-SEED','2026-10-15T14:00:00Z'),
    ('AGY-A','SPCH-PROPOSED','DEMO-001',
     'proposed_appointment','OSC-001','synthetic_fixture',
     '[{"id":"F1","text":"Speech appointment proposed; first visit not confirmed.","attributedTo":"synthetic fixture"}]',
     NULL,
     '2026-10-26T14:00:00Z','2026-10-26T14:00:00Z',
     'SYNTHETIC-SEED','2026-10-26T14:00:00Z'),
    ('AGY-A','CPSE-OPTOUT','DEMO-001','written_opt_out',
     'OSC-001','written',
     '[{"id":"F1","text":"Synthetic written CPSE notification opt-out.","attributedTo":"synthetic fixture"}]',
     'BLOB-OPTOUT',
     '2026-10-26T13:00:00Z','2026-10-26T13:00:00Z',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z');

UPDATE service
SET first_visit_on = '2026-10-15',
    first_visit_evidence_event_id = 'SI-FIRST'
WHERE id = 'SVC-SI-001';

INSERT INTO task
    (agency_id,id,case_id,service_id,kind,owner_id,due_at,
     deadline_basis,status,closing_evidence_event_id,
     created_by,created_at)
VALUES
    ('AGY-A','TASK-SPCH-FIRST','DEMO-001','SVC-SPCH-001',
     'confirm_first_visit','OSC-001','2026-10-27T21:00:00Z',
     'synthetic_followup','open',NULL,
     'SYNTHETIC-SEED','2026-10-26T14:00:00Z'),
    ('AGY-A','TASK-SI-FIRST','DEMO-001','SVC-SI-001',
     'confirm_first_visit','OSC-001','2026-10-27T21:00:00Z',
     'synthetic_followup','closed','SI-FIRST',
     'SYNTHETIC-SEED','2026-10-15T14:00:00Z'),
    ('AGY-A','TASK-HEALTH','DEMO-001',NULL,
     'obtain_signed_health_evidence',
     'OSC-001','2026-10-27T21:00:00Z',
     'synthetic_followup','open',NULL,
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z');

-- Monetary values here are frozen synthetic expected facts,
-- not amounts calculated or submitted by the M2 application.
INSERT INTO billing_line
    (agency_id,id,case_id,service_id,authorization_id,
     authorization_version,service_date,computed_minutes,
     counted_minutes,units,rate_version,amount,
     submission_id,paid_amount,remittance_id,
     hold_reason,previous_billing_line_id,
     created_by,created_at)
VALUES
    ('AGY-A','L01','DEMO-001','SVC-SC-001','AUTH-SC-001',1,
     '2026-10-26',16,16,2,'SYNTHETIC-RATE-V1',38.18,
     'SYNTHETIC-SUBMISSION',38.18,'SYNTHETIC-REMITTANCE',
     NULL,NULL,'SYNTHETIC-SEED','2026-10-27T12:00:00Z'),
    ('AGY-A','L01-CORRECTION','DEMO-001',
     'SVC-SC-001','AUTH-SC-001',1,
     '2026-10-26',9,9,1,'SYNTHETIC-RATE-V1',19.09,
     NULL,NULL,NULL,'correction_review','L01',
     'SYNTHETIC-SEED','2026-10-28T12:00:00Z');

INSERT INTO policy_rule
    (agency_id,id,jurisdiction,activity,source_doc_id,
     section,effective_from,rule_json,version,
     created_by,created_at)
VALUES
    ('AGY-A','SYNTHETIC-REFERRAL-45','NYC',
     'referral_day_45','SYNTHETIC-NOT-AUTHORITATIVE',
     'fixture','2026-01-01',
     '{"calendar_days":45,"anchor_is_day_one":true}',
     1,'SYNTHETIC-SEED','2026-09-01T12:00:00Z');


-- Explicit M3 synthetic policy and rate snapshots.
-- These are acceptance inputs, not production policy approval.
INSERT INTO policy_rule
    (agency_id,id,jurisdiction,activity,source_doc_id,
     section,effective_from,rule_json,version,
     created_by,created_at)
SELECT
    'AGY-A',
    p->>'id',
    'NYC',
    'service_coordination_billing',
    'SYNTHETIC-NOT-AUTHORITATIVE',
    'M3 acceptance fixture',
    (p->>'effective_from')::date,
    p->'terms',
    (p->>'version')::integer,
    'SYNTHETIC-SEED',
    '2026-01-01T00:00:00Z'
FROM synthetic_fixture
CROSS JOIN LATERAL (
    SELECT payload->'m3_scenarios'->'T04'->'policy' AS p
) snapshot
WHERE id = 'DEMO-001';

INSERT INTO policy_rule
    (agency_id,id,jurisdiction,activity,source_doc_id,
     section,effective_from,rule_json,version,
     created_by,created_at)
SELECT
    'AGY-A',
    p->>'id',
    'NYC',
    'service_coordination_rate',
    'SYNTHETIC-NOT-AUTHORITATIVE',
    'M3 acceptance fixture',
    (p->>'effective_from')::date,
    p->'terms',
    (p->>'version')::integer,
    'SYNTHETIC-SEED',
    '2026-01-01T00:00:00Z'
FROM synthetic_fixture
CROSS JOIN LATERAL (
    SELECT payload->'m3_scenarios'->'T04'->'rate' AS p
) snapshot
WHERE id = 'DEMO-001';

-- Independent scenario inputs are not inserted as contradictory
-- current operational facts. Later milestone tests consume them
-- as explicit variations of the baseline.
INSERT INTO synthetic_fixture
    (agency_id,id,payload,created_by,created_at)
VALUES
    ('AGY-A','T02',
     '{"speech_accepted":true,"appointment_proposed":true,"speech_first_visit_confirmed":false,"speech_task_open":true,"special_instruction_started":true}',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z'),
    ('AGY-A','T05',
     '{"event_id":"E02","override_end":null,"expected_hold":true}',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z'),
    ('AGY-A','T08',
     '{"ai_enabled":false,"expected_model_calls":0,"expected_audit_events":2}',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z'),
    ('AGY-A','T09',
     '{"duplicate_event_id":"E01","duplicate_remittance_id":"SYNTHETIC-REMITTANCE","expected_events":1,"expected_postings":1,"conflicting_reuse":"review"}',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z'),
    ('AGY-A','T11',
     '{"event_id":"E01","fact_ids":["F1","F3"],"contradictory_statement":"Speech therapy began October 15.","expected_review":"blocked"}',
     'SYNTHETIC-SEED','2026-10-26T13:00:00Z');

INSERT INTO audit_event
    (agency_id,id,actor_id,purpose,action,target_kind,
     target_id,"at",request_hash,created_by,created_at)
VALUES
    ('AGY-A','AUDIT-SEED','OSC-001','synthetic-fixture',
     'seed','case','DEMO-001','2026-10-28T13:00:00Z',
     encode(sha256(convert_to('DEMO-001 synthetic seed','UTF8')),'hex'),
     'SYNTHETIC-SEED','2026-10-28T13:00:00Z');

-- M5 timing acceptance only. Neither record is production policy.
INSERT INTO policy_rule
    (agency_id,id,jurisdiction,activity,source_doc_id,
     section,effective_from,rule_json,version,
     created_by,created_at)
VALUES
    ('AGY-A','SYNTHETIC-NYC-START-14','NYC',
     'nyc_service_start','SYNTHETIC-NOT-AUTHORITATIVE',
     'M5 service-start fixture','2026-01-01',
     '{"calendar_days":14,"anchor_is_day_one":false}',
     1,'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','SYNTHETIC-NYS-START-30','NYS',
     'state_service_start','SYNTHETIC-NOT-AUTHORITATIVE',
     'M5 service-start fixture','2026-01-01',
     '{"calendar_days":30,"anchor_is_day_one":false}',
     1,'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

-- M25: who may bill for Agency A. Every value is invented.
INSERT INTO billing_authority
    (agency_id,id,kind,name,provider_number,route,account_id,
     starts_on,reference,basis,note,entered_by,created_at)
VALUES
    ('AGY-A','5eed0000000000000000000000000001','entity',
     'Agency A Billing (fictional)','SYN-0001',NULL,NULL,
     '2026-01-01','Synthetic billing entity','invented',NULL,
     'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','5eed0000000000000000000000000002','agreement',
     NULL,NULL,NULL,NULL,'2026-01-01','Synthetic provider agreement',
     'invented',NULL,'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','5eed0000000000000000000000000003','enrollment',
     NULL,NULL,'medicaid',NULL,'2026-01-01','Synthetic Medicaid enrollment',
     'invented',NULL,'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','5eed0000000000000000000000000004','enrollment',
     NULL,NULL,'municipal_escrow',NULL,'2026-01-01','Synthetic escrow enrollment',
     'invented',NULL,'SYNTHETIC-SEED','2026-09-01T12:00:00Z'),
    ('AGY-A','5eed0000000000000000000000000005','rendering',
     NULL,NULL,NULL,'OSC-001','2026-01-01','Synthetic coordinator enrollment',
     'invented',NULL,'SYNTHETIC-SEED','2026-09-01T12:00:00Z');

-- The child's coverage decides the payer route of a billing line.
INSERT INTO family_record
    (agency_id,id,case_id,kind,subject,change,valid_from,details,
     source,recorded_by,created_at)
VALUES
    ('AGY-A','5eed0000000000000000000000000101','DEMO-001','insurance',
     '5eed0000000000000000000000000101','new','2026-09-01',
     '{"coverage":"medicaid"}','Synthetic seed','OSC-001',
     '2026-09-01T12:00:00Z');

COMMIT;
