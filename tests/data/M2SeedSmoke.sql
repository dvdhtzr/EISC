\set ON_ERROR_STOP on

SELECT set_config('eisc.agency_id', 'AGY-A', false);

DO $$
BEGIN
    IF (SELECT count(*) FROM "case"
        WHERE id = 'DEMO-001') <> 1
    THEN
        RAISE EXCEPTION 'DEMO-001 case missing';
    END IF;

    IF (SELECT count(*) FROM event
        WHERE id IN ('E01','E02','E03','E04','E05')) <> 5
    THEN
        RAISE EXCEPTION 'Contact fixture incomplete';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM service
        WHERE id = 'SVC-SPCH-001'
          AND first_visit_on IS NULL
          AND status = 'accepted_no_first_visit'
    ) THEN
        RAISE EXCEPTION 'Speech service state invalid';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM task
        WHERE id = 'TASK-SPCH-FIRST'
          AND status = 'open'
          AND closing_evidence_event_id IS NULL
    ) THEN
        RAISE EXCEPTION 'Speech first-visit task invalid';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM service
        WHERE id = 'SVC-SI-001'
          AND first_visit_on = '2026-10-15'
          AND status = 'in_progress'
    ) THEN
        RAISE EXCEPTION 'Special instruction state invalid';
    END IF;

    IF (SELECT paid_amount FROM billing_line
        WHERE id = 'L01') IS DISTINCT FROM 38.18::numeric
    THEN
        RAISE EXCEPTION 'Original payment fixture missing';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM billing_line
        WHERE id = 'L01-CORRECTION'
          AND previous_billing_line_id = 'L01'
          AND amount = 19.09
          AND hold_reason = 'correction_review'
    ) THEN
        RAISE EXCEPTION 'Correction fixture missing';
    END IF;

    IF (SELECT count(*) FROM blob) <> 4 THEN
        RAISE EXCEPTION 'Seed blob metadata incomplete';
    END IF;

    IF (SELECT count(*) FROM synthetic_fixture) <> 6 THEN
        RAISE EXCEPTION 'Scenario fixture set incomplete';
    END IF;

    IF EXISTS (
        SELECT 1 FROM user_account
        WHERE disabled_at IS NULL
    ) THEN
        RAISE EXCEPTION 'Synthetic account is enabled';
    END IF;

    IF NOT eisc_verify_audit_chain() THEN
        RAISE EXCEPTION 'Seed audit chain is invalid';
    END IF;
END;
$$;

SELECT 'M2_SEED_SMOKE_PASS';
