\set ON_ERROR_STOP on

BEGIN;

DO $$
BEGIN
    IF to_regrole('eisc_runtime') IS NULL THEN
        CREATE ROLE eisc_runtime
            NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE
            NOREPLICATION NOBYPASSRLS;
    END IF;

    IF EXISTS (
        SELECT 1 FROM pg_roles
        WHERE rolname = 'eisc_runtime'
          AND (
              rolsuper OR rolbypassrls OR rolcreaterole
              OR rolcreatedb OR rolreplication OR rolcanlogin
          )
    ) THEN
        RAISE EXCEPTION 'Unsafe EISC runtime group';
    END IF;
END;
$$;

REVOKE CREATE ON SCHEMA public FROM eisc_runtime;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM eisc_runtime;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM eisc_runtime;

GRANT USAGE ON SCHEMA public TO eisc_runtime;

GRANT SELECT ON
    agency, person, user_account, "case", assignment,
    event, blob, audit_event, event_request
TO eisc_runtime;

-- Billing readers consume existing authoritative facts.
-- The runtime may not create its own verified evidence,
-- modify authorization history, or change policy snapshots.
GRANT SELECT ON
    service, "authorization", policy_rule, billing_line,
    revenue_evidence, revenue_line, revenue_revision,
    revenue_request, revenue_payment, revenue_unit_consumption
TO eisc_runtime;

GRANT INSERT ON
    revenue_line, revenue_revision, revenue_request,
    revenue_payment, revenue_unit_consumption
TO eisc_runtime;

GRANT INSERT ON event, audit_event, event_request
TO eisc_runtime;

-- M4: coordinator follow-up creation in the same transaction
-- as its source event. No general task modification privilege.
GRANT SELECT, INSERT ON task
TO eisc_runtime;

-- The database trigger independently requires the immutable
-- closure receipt and the exact open-to-closed transition.
GRANT UPDATE (status, closing_evidence_event_id) ON task
TO eisc_runtime;

GRANT SELECT, INSERT ON task_close_receipt
TO eisc_runtime;

-- Runtime cannot register its own signed evidence.
GRANT SELECT ON
    case_document_evidence, case_stage_evidence
TO eisc_runtime;

GRANT SELECT, INSERT ON staffing_action, stage_task_request
TO eisc_runtime;

GRANT SELECT ON referral_admission_evidence
TO eisc_runtime;

GRANT SELECT, INSERT ON referral_admission_receipt, review_transition_action
TO eisc_runtime;

GRANT SELECT ON authorization_change_approval
TO eisc_runtime;

GRANT SELECT, INSERT ON authorization_change_receipt
TO eisc_runtime;

GRANT SELECT, INSERT ON case_completion_action
TO eisc_runtime;

GRANT SELECT, INSERT ON
    workflow_job, workflow_attempt, workflow_result
TO eisc_runtime;

GRANT SELECT, INSERT ON administrative_boundary_receipt
TO eisc_runtime;

-- Only the guarded open-to-closed transition is allowed.
GRANT UPDATE (status) ON "case"
TO eisc_runtime;

-- Authorization inserts are constrained by the
-- independently verified approval trigger.
GRANT INSERT ON "authorization"
TO eisc_runtime;

-- Inserts are independently bound to the exact approved
-- referral and fixed initial assignment scopes.
GRANT INSERT ON "case", assignment
TO eisc_runtime;

GRANT SELECT, INSERT ON
    plan, consent, case_document_receipt
TO eisc_runtime;

-- M5: no account, role or assignment modification privilege.
-- Authentication tokens are immutable except for lifecycle transitions.
GRANT SELECT, INSERT ON browser_auth_throttle, browser_totp_replay,
    browser_auth_challenge, browser_session TO eisc_runtime;

GRANT UPDATE (window_start,attempts)
    ON browser_auth_throttle TO eisc_runtime;

GRANT UPDATE (last_step)
    ON browser_totp_replay TO eisc_runtime;

GRANT UPDATE (consumed_at)
    ON browser_auth_challenge TO eisc_runtime;

GRANT UPDATE (last_seen_at,revoked_at)
    ON browser_session TO eisc_runtime;

-- AI is disabled throughout M4.
-- Runtime code cannot enqueue or modify a model job.
GRANT SELECT ON draft_job, draft_decision
TO eisc_runtime;

GRANT INSERT ON draft_decision
TO eisc_runtime;

GRANT EXECUTE ON FUNCTION
    effective_as_of(text, timestamptz)
TO eisc_runtime;

-- Only sequences currently owned by audit_event are needed.
DO $$
DECLARE
    sequence_name text;
BEGIN
    sequence_name :=
        pg_get_serial_sequence('audit_event', 'sequence');

    IF sequence_name IS NOT NULL THEN
        EXECUTE format(
            'GRANT USAGE ON SEQUENCE %s TO eisc_runtime',
            sequence_name);
    END IF;
END;
$$;

-- M5: operational recovery journal, not clinical history.
GRANT SELECT, INSERT, DELETE ON browser_mutation_pending
TO eisc_runtime;

GRANT UPDATE (state, attempt_count, status_code)
ON browser_mutation_pending TO eisc_runtime;

COMMIT;

-- Operator provisions a separate, non-owner LOGIN principal and
-- grants it eisc_runtime membership using securely managed
-- credentials. No production password is stored in this script.
