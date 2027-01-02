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

-- M7: append-only record of each audit export.
GRANT SELECT, INSERT ON audit_export_receipt
TO eisc_runtime;

-- Runtime cannot register its own signed evidence.
GRANT SELECT ON
    case_document_evidence, case_stage_evidence
TO eisc_runtime;

GRANT SELECT, INSERT ON staffing_action, stage_task_request, staffing_preference, staffing_delivery_report, staffing_timing_report
TO eisc_runtime;

-- M5: append-only evaluation responsibility.
-- No update, delete, truncate or ownership privilege.
GRANT SELECT, INSERT ON evaluation_followup_completion
TO eisc_runtime;

GRANT SELECT, INSERT ON evaluation_followup_assignment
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

-- R3.6: evaluation workspace reads immutable IFSP amendment
-- and recurring-review history. Writes remain function-only.
GRANT SELECT ON ifsp_amendment, recurring_review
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

-- Emergency grant history is retained permanently.
-- Only the guarded terminal disposition can be updated.
GRANT SELECT, INSERT ON emergency_access_grant
TO eisc_runtime;

GRANT UPDATE (disposition,disposition_at,disposition_by)
ON emergency_access_grant TO eisc_runtime;

-- M5: packet history is readable by the scoped runtime.
-- Intake and review functions are restricted to separately
-- provisioned, individually bound offline database logins.

GRANT SELECT ON staffing_report_review TO eisc_runtime;
GRANT SELECT, INSERT ON monthly_monitoring TO eisc_runtime;
GRANT SELECT, INSERT ON staffing_outreach TO eisc_runtime;

GRANT SELECT ON mde_packet_applicability
TO eisc_runtime;

GRANT SELECT ON mde_packet_intake, mde_packet_review
TO eisc_runtime;

DO $$
BEGIN
    IF to_regrole('eisc_packet_operator') IS NULL THEN
        CREATE ROLE eisc_packet_operator
            NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE
            NOREPLICATION NOBYPASSRLS;
    END IF;

    IF EXISTS (
        SELECT 1 FROM pg_roles
        WHERE rolname='eisc_packet_operator'
          AND (rolsuper OR rolcanlogin OR rolcreatedb
               OR rolcreaterole OR rolreplication OR rolbypassrls)
    ) THEN
        RAISE EXCEPTION 'Unsafe packet operator group';
    END IF;

    IF pg_has_role('eisc_runtime',
                   'eisc_packet_operator','MEMBER')
       OR pg_has_role('eisc_packet_operator',
                      'eisc_runtime','MEMBER')
    THEN
        RAISE EXCEPTION 'Packet and runtime roles must be independent';
    END IF;
END;
$$;

REVOKE ALL ON
    mde_packet_principal,
    mde_packet_intake,
    mde_packet_review,
    mde_packet_applicability
FROM eisc_packet_operator;

REVOKE ALL ON staffing_report_review FROM eisc_packet_operator;

GRANT EXECUTE ON FUNCTION
    eisc_staffing_review_source(text,text,text,text),
    eisc_staffing_review_decide(
        text,text,text,text,text,integer,text,
        text,bigint,text,text,text)
TO eisc_packet_operator;

-- PAPONE: authorized metadata projection only; no raw review table access.
GRANT EXECUTE ON FUNCTION eisc_papone_signing_projection(text,text) TO eisc_runtime;
REVOKE ALL ON FUNCTION eisc_papone_signing_projection(text,text) FROM eisc_packet_operator;
REVOKE ALL ON papone_signing_review FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION
    eisc_papone_signing_source(text,text),
    eisc_papone_signing_decide(text,text,text,integer,text,text,bigint,text,
        text,text,text,text,timestamptz,text,text,text,integer)
TO eisc_packet_operator;

REVOKE CREATE ON SCHEMA public FROM eisc_packet_operator;

GRANT USAGE ON SCHEMA public TO eisc_packet_operator;

GRANT EXECUTE ON FUNCTION
    eisc_mde_packet_applicability_version(text,text),
    eisc_mde_packet_applicability(
        text,text,text,integer,text,text,text,text)
TO eisc_packet_operator;

GRANT EXECUTE ON FUNCTION
    eisc_mde_packet_admit(text,text),
    eisc_mde_packet_receive(
        text,text,text,text,text,bigint,text),
    eisc_mde_packet_source(text,text,text),
    eisc_mde_packet_decide(
        text,text,text,text,text,text)
TO eisc_packet_operator;

-- R3.4A: invoker-scoped identity hold check; no new table privileges.
GRANT EXECUTE ON FUNCTION eisc_referral_identity_clear(text,date) TO eisc_runtime;
GRANT SELECT ON referral_identity_review TO eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_referral_identity_number(text) TO eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_requires_decision_authority(text),
    eisc_decision_authority_version(text,text,text,text,timestamptz,timestamptz,text),
    eisc_consent_authority_status(text,text,integer,text,text) TO eisc_runtime;

-- R3.4B3B1: dedicated, independently assigned offline reviewers only.
REVOKE ALL ON decision_authority_review FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_decision_review_source(text,text,text,text),
    eisc_decision_review_decide(text,text,text,text,text,integer,text,text,bigint,text,text,text,timestamptz,timestamptz,text)
TO eisc_packet_operator;

-- R3.4B3B2: referral-specific offline reviewer boundary.
REVOKE ALL ON referral_identity_scope FROM eisc_runtime,eisc_packet_operator;
REVOKE ALL ON referral_identity_review FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_identity_review_source(text),
    eisc_identity_review_decide(text,text,integer,text,text,bigint,text,text,text,jsonb,text)
TO eisc_packet_operator;

COMMIT;

-- Operator provisions a separate, non-owner LOGIN principal and
-- grants it eisc_runtime membership using securely managed
-- credentials. No production password is stored in this script.

GRANT EXECUTE ON FUNCTION eisc_intake_completion_review(text,text,text) TO eisc_runtime;

-- R3.4C2B2: operator functions only; no direct review or stage-evidence writes.
REVOKE ALL ON intake_milestone_review FROM eisc_runtime,eisc_packet_operator;
REVOKE ALL ON case_stage_evidence FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_intake_review_source(text,text,text),
    eisc_intake_review_decide(text,text,text,text,integer,text,text,bigint,text,text,text)
TO eisc_packet_operator;

-- Closure evidence: registered only through the independent operator functions.
REVOKE ALL ON stage_evidence_review FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_stage_evidence_source(text,text,text),
    eisc_stage_evidence_decide(text,text,text,text,integer,text,text,bigint,text,text,text,timestamptz,timestamptz)
TO eisc_packet_operator;

-- R3.4C2B3A: uniqueness claims are maintained only by the receipt trigger.
REVOKE ALL ON task_close_event_claim FROM eisc_runtime,eisc_packet_operator;

-- R3.4C2B3B: immutable post-closure reconciliation, no task mutation.
REVOKE ALL ON intake_milestone_reconciliation FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_intake_reconciliation_source(text,text,text),
    eisc_intake_reconciliation_decide(text,text,text,text,integer,text,text,bigint,text,text,text)
TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_intake_reconciliation_projection(text,text,text) TO eisc_runtime;

-- R3.4D1B1: unverified reports only; no review or clock mutation privilege.
REVOKE ALL ON referral_exception_report FROM eisc_packet_operator;
GRANT SELECT, INSERT ON referral_exception_report TO eisc_runtime;

-- R3.4D1B2: only explicitly assigned independent operators can review.
REVOKE ALL ON referral_exception_review FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_referral_exception_review_source(text,text),
    eisc_referral_exception_review_decide(text,text,text,integer,text,text,bigint,text,text,text)
TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_referral_exception_review_projection(text,text) TO eisc_runtime;

-- R3.4D2B1: proposal-only supervisor boundary, not assignment authority.
DO $$
BEGIN
    IF to_regrole('eisc_coverage_operator') IS NULL THEN
        CREATE ROLE eisc_coverage_operator NOLOGIN NOSUPERUSER NOCREATEROLE
            NOCREATEDB NOREPLICATION NOBYPASSRLS;
    END IF;
    IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='eisc_coverage_operator'
        AND (rolcanlogin OR rolsuper OR rolcreaterole OR rolcreatedb OR rolreplication OR rolbypassrls))
        OR pg_has_role('eisc_coverage_operator','eisc_runtime','MEMBER')
        OR pg_has_role('eisc_runtime','eisc_coverage_operator','MEMBER')
        OR pg_has_role('eisc_coverage_operator','eisc_packet_operator','MEMBER')
        OR pg_has_role('eisc_packet_operator','eisc_coverage_operator','MEMBER')
    THEN RAISE EXCEPTION 'Unsafe coverage operator group'; END IF;
END $$;
REVOKE CREATE ON SCHEMA public FROM eisc_coverage_operator;
GRANT USAGE ON SCHEMA public TO eisc_coverage_operator;
REVOKE ALL ON coordinator_coverage_principal, coordinator_coverage_proposal
    FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_submit_coverage_proposal(text,text,integer,text,text,text,timestamptz,text[],text[],text)
TO eisc_coverage_operator;

-- R3.4D2B2: supervisor planning and exact historical receipt inspection only.
REVOKE ALL ON FUNCTION eisc_inspect_coverage_proposal(text,text) FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_inspect_coverage_proposal(text,text) TO eisc_coverage_operator;

-- R3.4D2C1: explicit bounded temporary coverage, not general coordinator access.
REVOKE ALL ON coordinator_temporary_coverage,coordinator_temporary_coverage_revocation
FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_activate_temporary_coverage(text,text) TO eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_read_temporary_coverage(text,text) TO eisc_runtime;

-- R3.4D2C2: bounded factual delegated work and separate primary handoff.
REVOKE ALL ON coordinator_delegated_work,coordinator_delegated_work_handoff
FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_record_delegated_work(text,text,text,text,text,text,timestamptz,text,text,timestamptz,text),
    eisc_delegated_work_handoff(text,text,text,text,text) TO eisc_runtime;

-- R3.4D2C3: primary followup provenance only; no new event or closure capability.
REVOKE ALL ON coordinator_delegated_followup FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_delegated_primary_followup(text,text,text,text) TO eisc_runtime;

-- R3.4D2C4B: primary acknowledges exact independent historical reconciliation, not a new closure or review.
REVOKE ALL ON coordinator_delegated_followup_reconciliation FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_delegated_followup_reconciliation(text,text,text,text,text) TO eisc_runtime;

-- R3.4D2C5C2: current primary restricted report discovery; no ledger access.
GRANT EXECUTE ON FUNCTION eisc_delegated_primary_inbox(text,text,text) TO eisc_runtime;

-- R3.4D4: exact confirmed permanent handover via dedicated supervisor login only.
REVOKE ALL ON coordinator_permanent_reassignment FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
REVOKE ALL ON FUNCTION eisc_activate_permanent_reassignment(text,text) FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_activate_permanent_reassignment(text,text) TO eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_reassignment_owners_as_of(text,text,timestamptz) TO eisc_runtime;

-- Evaluation team plan: independent offline review; runtime is read-only.
GRANT SELECT ON evaluation_team_record TO eisc_runtime;
REVOKE ALL ON evaluation_team_record FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_team(text,text,text,jsonb,jsonb,text) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_evaluation_team(text,text,text,jsonb,jsonb,text) FROM eisc_runtime;

-- Evaluation accessibility and feasibility: independent offline review.
GRANT SELECT ON evaluation_access_record TO eisc_runtime;
REVOKE ALL ON evaluation_access_record FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_access(text,text,text,text,jsonb,text) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_evaluation_access(text,text,text,text,jsonb,text) FROM eisc_runtime;
GRANT SELECT ON evaluation_family_choice TO eisc_runtime;
REVOKE ALL ON evaluation_family_choice FROM eisc_packet_operator;
GRANT SELECT ON evaluation_domain_evidence TO eisc_runtime;
GRANT SELECT ON evaluation_source_evidence TO eisc_runtime;
GRANT SELECT ON evaluation_team_conclusion TO eisc_runtime;
GRANT SELECT ON evaluation_packet_receipt TO eisc_runtime;
REVOKE ALL ON evaluation_domain_evidence FROM eisc_packet_operator;
REVOKE ALL ON evaluation_source_evidence FROM eisc_packet_operator;
REVOKE ALL ON evaluation_team_conclusion FROM eisc_packet_operator;
REVOKE ALL ON evaluation_packet_receipt FROM eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_family_assessment_choice(text,text,text,text,text) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_family_assessment_choice(text,text,text,text,text) FROM eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_domain_evidence(text,text,text,text,text,text) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_evaluation_domain_evidence(text,text,text,text,text,text) FROM eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_source_evidence(text,text,text,text,text,text,jsonb) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_evaluation_source_evidence(text,text,text,text,text,text,jsonb) FROM eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_team_conclusion(text,text,text,text,text,text) TO eisc_packet_operator;
REVOKE ALL ON FUNCTION eisc_record_evaluation_team_conclusion(text,text,text,text,text,text) FROM eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_record_evaluation_packet_receipt(text,text,text,text,text,text,text,text) TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_ifsp_amendment(text,text,text,text,integer,text,text,text,text,text,text,text,integer,text) TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_recurring_review(text,text,text,text,integer,text,date,text,text,text,text,timestamptz,text) TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_record_transition_closure_evidence(text,text,text,text,text,text,jsonb,text) TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_read_transition_readiness(text,text,text) TO eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_read_transition_readiness(text,text,text) TO eisc_runtime;
GRANT SELECT ON transition_closure_evidence TO eisc_runtime;

-- Administrators grant and end only the case assignments that closing needs.
-- The functions check the administrator; assignment stays read-only otherwise.
GRANT EXECUTE ON FUNCTION eisc_case_access_read(text,text) TO eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_case_access_grant(text,text,text,text,text) TO eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_case_access_end(text,text,text) TO eisc_runtime;
REVOKE ALL ON FUNCTION eisc_record_evaluation_packet_receipt(text,text,text,text,text,text,text,text) FROM eisc_runtime;

-- Administrators manage accounts only through functions that check them.
-- Sign-in setup may read an open setup and store its challenge, nothing else.
REVOKE ALL ON account_setup,identity_verification FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT SELECT, UPDATE (challenge_hash,challenge_expires_at,pending_secret) ON account_setup TO eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_account_list(text),
    eisc_account_history(text,bigint),
    eisc_account_create(text,text,text,text,text),
    eisc_account_reset(text,text,text),
    eisc_account_set_disabled(text,text,boolean),
    eisc_account_set_role(text,text,text),
    eisc_account_end_sessions(text,text),
    eisc_account_verify_identity(text,text,boolean,text),
    eisc_account_complete_setup(text,text)
TO eisc_runtime;

-- M13: an assigned supervisor covers or reassigns a case in the browser. The
-- functions apply the offline operator's rules; the tables stay function-only.
GRANT EXECUTE ON FUNCTION eisc_supervision_case(text,text),
    eisc_supervision_assign(text,text,text,integer,text,text,text,timestamptz,text[],text),
    eisc_supervision_end_coverage(text,text,text),
    eisc_my_temporary_coverage(text)
TO eisc_runtime;

-- M14: an assigned supervisor records billing evidence in the browser. The
-- evidence table itself stays read-only for the web service.
GRANT EXECUTE ON FUNCTION eisc_billing_review_record(text,text,text,text,text,jsonb,text,text)
TO eisc_runtime;

-- M18: an assigned supervisor exports one case. The functions check the
-- supervisor and read tables that stay closed to the web service itself.
GRANT EXECUTE ON FUNCTION eisc_case_export_authorize(text,text),
    eisc_case_export_records(text,text)
TO eisc_runtime;

-- M19: administrators and supervisors propose policy values, and a supervisor who
-- is another person approves. The functions check that; the tables stay closed.
REVOKE ALL ON policy_proposal,policy_proposal_decision FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
REVOKE ALL ON FUNCTION eisc_case_export_case_records(text,text) FROM eisc_runtime;
GRANT EXECUTE ON FUNCTION eisc_policy_list(text),
    eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb),
    eisc_policy_decide(text,text,text,text)
TO eisc_runtime;

-- M19: the coordinator files and requests documents of a case, and a supervisor
-- who is another person decides on them. The functions check that; the tables stay closed.
REVOKE ALL ON case_document_upload,document_opening,document_review,document_request,document_request_step
    FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_document_list(text,text),
    eisc_document_cases(text),
    eisc_document_file(text,text,text,text,text,date,text,text,bigint,text),
    eisc_document_open(text,text,text),
    eisc_document_decide(text,text,text,text,text,text,text,text,text),
    eisc_document_request_add(text,text,text,text,text,text,date),
    eisc_document_request_record(text,text,text,text,date,text)
TO eisc_runtime;
REVOKE ALL ON browser_evidence_review FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_evidence_list(text,text),
    eisc_evidence_source(text,text,text,text,text),
    eisc_evidence_decide(text,text,text,text,text,text,text,integer,text,text,text,text,timestamptz,timestamptz,
        text,text,timestamptz,text,text,integer)
TO eisc_runtime;
REVOKE ALL ON document_person FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_evidence_person(text,text,text,text,text,text),
    eisc_evidence_authority_source(text,text,text,text,text),
    eisc_evidence_authority_decide(text,text,text,text,text,text,text,integer,text,text,text,text,date,date,text)
TO eisc_runtime;

-- M20: staff enter a referral and another person verifies who the child is. The functions check both.
REVOKE ALL ON referral_entry,referral_entry_opening,referral_entry_review
    FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_referral_entry_list(text),
    eisc_referral_entry_add(text,text,text,date,text,date,text,bigint,text),
    eisc_referral_entry_open(text,text),
    eisc_referral_entry_decide(text,text,text,text,text,text,text,text[],text),
    eisc_referral_entry_evidence(text,text)
TO eisc_runtime;
REVOKE ALL ON child_name_correction,child_name_correction_review,family_record,case_assignment_check FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_family_read(text,text),
    eisc_assignment_check_record(text,text,text,text,text,text),
    eisc_assignment_check_status(text,text),
    eisc_assignment_check_queue(text),
    eisc_family_plan_status(text,text),
    eisc_family_record(text,text,text,text,text,text,text,date,text,text),
    eisc_family_name_propose(text,text,text,text,text,text),
    eisc_family_name_decide(text,text,text,text,text,text)
TO eisc_runtime;

-- M21: the coordinator enters the signed plan and another person approves it. The functions check both.
REVOKE ALL ON plan_entry,plan_entry_review FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_plan_entry_read(text,text),
    eisc_plan_entry_add(text,text,text,text,date,date,date,text,text),
    eisc_plan_entry_decide(text,text,text,text,text,text)
TO eisc_runtime;

-- M21: consent for each service, and a first authorization that arrives after the plan.
REVOKE ALL ON consent_entry,consent_entry_review,authorization_entry,authorization_entry_review
FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_consent_entry_read(text,text),
    eisc_consent_entry_add(text,text,text,text,text,text,text,date,text[],text[],text),
    eisc_consent_entry_decide(text,text,text,text,text,text),
    eisc_consent_entry_limit(text,text,text,text,text,text,date,text),
    eisc_authorization_entry_add(text,text,text,text,text,text,date,date,integer),
    eisc_authorization_entry_decide(text,text,text,text,text,text)
TO eisc_runtime;

-- M21: what a therapist or agency offered before the plan.
REVOKE ALL ON early_offer,early_offer_end FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT EXECUTE ON FUNCTION eisc_early_offer_add(text,text,text,text,text,integer,integer,text,date,text,text),
    eisc_early_offer_finish(text,text,text,text,text,text)
TO eisc_runtime;

-- M21: the facts that a coordinator checks before a call. It only reads.
GRANT EXECUTE ON FUNCTION eisc_call_facts(text,text) TO eisc_runtime;

-- The evaluation packet in the browser. The offline commands share its rules.
REVOKE ALL ON mde_packet_opening FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_packet_read(text,text),
    eisc_packet_file(text,text,text,text,text,text,bigint,text),
    eisc_packet_open(text,text,text),
    eisc_packet_decide(text,text,text,text,text),
    eisc_packet_require(text,text,text,text,integer,text,text,text)
TO eisc_runtime;

-- What the supervisor read in the evaluation documents. The offline commands share its rules.
GRANT EXECUTE ON FUNCTION eisc_finding_read(text,text),eisc_finding_record(text,text,text,jsonb) TO eisc_runtime;

-- Evaluation visits and the details typed in from each report. The tables stay closed.
REVOKE ALL ON evaluation_visit,evaluation_visit_outcome,evaluation_report_detail FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_visit_read(text,text),eisc_visit_plan(text,text,jsonb),eisc_visit_record_outcome(text,text,text,text,jsonb),
    eisc_visit_record_details(text,text,jsonb) TO eisc_runtime;

-- From submission to the parent. The tables stay closed.
REVOKE ALL ON evaluation_submission_event,evaluation_report_delivery FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_submission_read(text,text),eisc_submission_record_event(text,text,jsonb),
    eisc_submission_record_delivery(text,text,jsonb) TO eisc_runtime;

-- Changes to the plan. The tables stay closed.
REVOKE ALL ON plan_change_request,plan_change_step FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_plan_change_read(text,text),eisc_plan_change_add(text,text,jsonb),
    eisc_plan_change_record(text,text,text,jsonb),eisc_plan_change_attention(text) TO eisc_runtime;
REVOKE ALL ON plan_change_official,plan_change_official_review,plan_change_effect,plan_change_billing_flag FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_plan_change_enter_official(text,text,text,jsonb),eisc_plan_change_review_official(text,text,text,jsonb),
    eisc_plan_change_put_in_effect(text,text,text) TO eisc_runtime;
REVOKE ALL ON plan_review_step,progress_report_request,progress_report_receipt,consent_withdrawal_follow_up FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_follow_up_read(text,text),eisc_follow_up_review(text,text,jsonb),eisc_follow_up_report(text,text,jsonb),
    eisc_follow_up_receipt(text,text,text,jsonb),eisc_follow_up_withdrawal(text,text,text,jsonb),eisc_follow_up_attention(text) TO eisc_runtime;
REVOKE ALL ON supplemental_authorization,supplemental_authorization_review,supplemental_evaluation_event FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_supplemental_enter(text,text,text,jsonb),eisc_supplemental_review(text,text,text,jsonb),
    eisc_supplemental_event(text,text,text,jsonb) TO eisc_runtime;
REVOKE ALL ON service_start_status,provider_leave,service_visit_missed,service_visit_make_up,service_resumption FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_service_visits_read(text,text),eisc_service_visits_start(text,text,jsonb),eisc_service_visits_leave(text,text,jsonb),
    eisc_service_visits_missed(text,text,jsonb),eisc_service_visits_make_up(text,text,text,jsonb),eisc_service_visits_resumed(text,text,jsonb),
    eisc_service_visits_delivered(text,text,jsonb),eisc_service_visits_caregiver_log(text,text,text,jsonb),eisc_service_visits_void(text,text,text,jsonb) TO eisc_runtime;
REVOKE ALL ON transition_notice,transition_objection FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_transition_read(text,text),eisc_transition_notice(text,text,jsonb),eisc_transition_objection(text,text,jsonb),
    eisc_transition_notification_gate(text) TO eisc_runtime;
REVOKE ALL ON transition_step FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_transition_step(text,text,jsonb) TO eisc_runtime;
REVOKE ALL ON transition_permission,transition_transfer,transition_receipt FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_transition_permission(text,text,jsonb),eisc_transition_transfer(text,text,jsonb),
    eisc_transition_receipt(text,text,jsonb) TO eisc_runtime;
REVOKE ALL ON case_closing_fact FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_closing_fact(text,text,jsonb),eisc_closing_gate(text) TO eisc_runtime;
REVOKE ALL ON billing_authority,billing_submission_authority FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_billing_authority_list(text),eisc_billing_authority_record(text,jsonb),
    eisc_billing_line_authority(text,date,text[]),eisc_billing_submission_authority(text,text,integer,text[]) TO eisc_runtime;

-- M25 part 2: the filing clock and relief. Release checks are billing review evidence.
REVOKE ALL ON billing_filing_relief FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_billing_line_filing(text),eisc_billing_filing_relief_record(text,jsonb) TO eisc_runtime;

-- M25 part 3: payer outcomes. Route reviews are billing review evidence.
REVOKE ALL ON billing_payer_outcome FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_billing_line_outcomes(text),eisc_billing_payer_outcome_record(text,jsonb) TO eisc_runtime;

-- M25 part 4: deposits and the remittances they hold.
REVOKE ALL ON billing_deposit,billing_deposit_match FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_billing_deposit_list(text),eisc_billing_deposit_record(text,jsonb),
    eisc_billing_line_deposits(text) TO eisc_runtime;

-- M26 part 3: evaluation claims, opened and withdrawn by the biller of the case.
REVOKE ALL ON evaluation_claim,evaluation_claim_void FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_claims_read(text,text),eisc_claims_evaluation(text,text,jsonb),
    eisc_claims_evaluation_void(text,text,text,jsonb) TO eisc_runtime;

-- M26 part 4: visit claims, opened and withdrawn by the biller of the case.
REVOKE ALL ON visit_claim,visit_claim_void FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_claims_visit(text,text,jsonb),eisc_claims_visit_void(text,text,text,jsonb) TO eisc_runtime;

-- M26 part 5: claim steps. A supervisor approves a claim; the biller releases it and records its submission.
REVOKE ALL ON claim_step FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_claims_step(text,text,jsonb),eisc_claims_queue(text,text) TO eisc_runtime;

-- M26 part 5: claim payments. The biller records the payer's decisions, remittances and filing relief; a supervisor
-- confirms each remittance. Confirmed remittances are matched to deposits through the deposit functions.
REVOKE ALL ON claim_payer_outcome,claim_remittance,claim_remittance_confirmation,claim_filing_relief,claim_deposit_match
    FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_claims_payment(text,text,jsonb) TO eisc_runtime;

-- M27 part 1: parent inspection requests, recorded by the coordinator or a supervisor with the audit export, and
-- delivered by that supervisor through a reviewer export.
REVOKE ALL ON inspection_request,inspection_delivery,inspection_dispute FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_inspection_read(text,text),eisc_inspection_record(text,text,jsonb),eisc_inspection_queue(text)
    TO eisc_runtime;

-- M27 part 2: retention dates and legal holds, placed and lifted by a supervisor with the audit export.
REVOKE ALL ON legal_hold,legal_hold_release FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_records_read(text,text),eisc_records_hold(text,text,jsonb) TO eisc_runtime;

-- M27 part 3a: amendment and destruction requests, and the administrator's approval of a disposal.
REVOKE ALL ON amendment_request,amendment_decision,destruction_request,disposal_approval FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_records_request(text,text,jsonb),eisc_disposal_approve(text,jsonb) TO eisc_runtime;

-- M27 part 3b: carrying out a disposal, and the administrator's list with the disposals a restore left outstanding.
REVOKE ALL ON disposal_record,disposal_removed_row FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_disposal_list(text,jsonb),eisc_disposal_carry_out(text,text,jsonb) TO eisc_runtime;

-- M27 part 4: the exposure record, and the stop on opening an exposed export.
REVOKE ALL ON exposure,exposure_access_stop,exposure_notification,exposure_receipt,exposure_closure FROM eisc_runtime,eisc_packet_operator;
GRANT EXECUTE ON FUNCTION eisc_exposure_list(text),eisc_exposure_read(text,text),eisc_exposure_record(text,jsonb),
    eisc_export_release_check(text) TO eisc_runtime;

-- M15: the runtime reads which kind of database this is and cannot change it.
-- Demo and acceptance databases are recognised by their reserved names. Any
-- other database stays unclassified until Set-EiscDatabaseProfile.ps1 labels it.
REVOKE ALL ON database_profile FROM eisc_runtime,eisc_packet_operator,eisc_coverage_operator;
GRANT SELECT ON database_profile TO eisc_runtime;
INSERT INTO database_profile(profile)
SELECT CASE WHEN current_database() ~ '^eisc_demo(_[a-z0-9_]+)?$' THEN 'demo' ELSE 'test' END
WHERE current_database() ~ '^(eisc_demo(_[a-z0-9_]+)?|eisc_accept_[0-9a-f]+|eisc_m2)$'
    AND NOT EXISTS (SELECT 1 FROM database_profile);
