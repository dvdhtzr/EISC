\set ON_ERROR_STOP on

BEGIN;

CREATE ROLE eisc_tenant_probe
    NOLOGIN NOSUPERUSER NOBYPASSRLS
    NOCREATEDB NOCREATEROLE;

GRANT USAGE ON SCHEMA public TO eisc_tenant_probe;

GRANT SELECT ON ALL TABLES IN SCHEMA public
TO eisc_tenant_probe;

SET LOCAL ROLE eisc_tenant_probe;

SELECT set_config('eisc.agency_id','AGY-A',true);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM "case" WHERE id = 'DEMO-001'
    ) THEN
        RAISE EXCEPTION 'Positive tenant control failed';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM event WHERE id = 'E01'
    ) THEN
        RAISE EXCEPTION 'Positive event control failed';
    END IF;
END;
$$;

SELECT setseed(0.7142);

DO $$
DECLARE
    i integer;
    bogus text;
    relation_name text;
    visible boolean;
    relations text[] := ARRAY[
        'agency','person','user_account','case',
        'consent','plan','service','authorization',
        'assignment','event','task','billing_line',
        'policy_rule','audit_event','blob',
        'event_request','synthetic_fixture',
        'revenue_evidence','revenue_line',
        'revenue_revision','revenue_request',
        'revenue_payment','revenue_unit_consumption',
        'draft_job','draft_decision','task_close_receipt',
        'case_document_evidence','case_document_receipt','case_stage_evidence','staffing_action','staffing_preference','staffing_delivery_report','staffing_timing_report','staffing_report_review','monthly_monitoring','staffing_outreach','stage_task_request',
        'referral_admission_evidence','referral_admission_receipt','review_transition_action',
        'authorization_change_approval','authorization_change_receipt','case_completion_action',
        'workflow_job','workflow_attempt','workflow_result','administrative_boundary_receipt'
    ];
BEGIN
    FOR i IN 1..1000 LOOP
        bogus := 'BOGUS-' || i::text || '-' ||
            md5(random()::text);

        PERFORM set_config('eisc.agency_id',bogus,true);

        FOREACH relation_name IN ARRAY relations LOOP
            EXECUTE format(
                'SELECT EXISTS (SELECT 1 FROM public.%I)',
                relation_name)
            INTO visible;

            IF visible THEN
                RAISE EXCEPTION
                    'Tenant leak in % for %',
                    relation_name,bogus;
            END IF;
        END LOOP;

        IF EXISTS (
            SELECT 1
            FROM effective_as_of(
                'DEMO-001',clock_timestamp())
        ) THEN
            RAISE EXCEPTION 'Historical query tenant leak';
        END IF;
    END LOOP;

    PERFORM set_config('eisc.agency_id','',true);

    FOREACH relation_name IN ARRAY relations LOOP
        EXECUTE format(
            'SELECT EXISTS (SELECT 1 FROM public.%I)',
            relation_name)
        INTO visible;

        IF visible THEN
            RAISE EXCEPTION
                'Missing agency context leaked %',
                relation_name;
        END IF;
    END LOOP;

    PERFORM set_config('eisc.agency_id','AGY-A',true);

    IF NOT EXISTS (
        SELECT 1 FROM event WHERE id = 'E01'
    ) THEN
        RAISE EXCEPTION 'Final positive control failed';
    END IF;
END;
$$;

RESET ROLE;
ROLLBACK;

SELECT 'M2_TENANT_FUZZ_PASS: 1000/1000';
