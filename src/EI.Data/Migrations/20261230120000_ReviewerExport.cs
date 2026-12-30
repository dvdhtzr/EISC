using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an assigned supervisor export every record of one case for a named
// recipient and purpose, and lets an administrator give that assignment.
[DbContext(typeof(EiscDbContext))]
[Migration("20261230120000_ReviewerExport")]
public sealed class ReviewerExport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Exports made before this migration keep empty values, because their
            -- recipient and real purpose were never recorded.
            ALTER TABLE audit_export_receipt
                ADD COLUMN purpose text NULL,
                ADD COLUMN recipient text NULL,
                ADD COLUMN record_count integer NULL,
                ADD COLUMN records_bytes bigint NULL,
                ADD COLUMN manifest_bytes bigint NULL,
                ADD CONSTRAINT audit_export_release_check CHECK (
                    purpose IS NOT NULL AND purpose IN ('payer_audit','program_monitoring',
                        'internal_review','parent_inspection','legal_request')
                    AND recipient IS NOT NULL AND length(btrim(recipient)) BETWEEN 1 AND 200
                    AND record_count IS NOT NULL AND record_count>=0
                    AND records_bytes IS NOT NULL AND records_bytes>=0
                    AND manifest_bytes IS NOT NULL AND manifest_bytes>0) NOT VALID;

            CREATE OR REPLACE FUNCTION eisc_case_access_role(p_scope text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE WHEN p_scope IN ('transition','staffing') THEN 'coordinator'
                    WHEN p_scope IN ('documents_review','coordination_assignment','billing_review',
                        'audit_export') THEN 'supervisor'
                    WHEN p_scope='billing' THEN 'biller'
                    WHEN p_scope='evaluation' THEN 'evaluator' END;
            $$;

            -- Unchanged, except that a closed case can still be given to a reviewer.
            CREATE OR REPLACE FUNCTION public.eisc_case_access_grant(p_actor text, p_case text, p_id text, p_scope text, p_account text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; v_role text;
                c public."case"%ROWTYPE; retained public.assignment%ROWTYPE; assignment_key text;
            BEGIN
                v_role:=public.eisc_case_access_role(p_scope);
                IF v_role IS NULL OR p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Unsupported case assignment' USING ERRCODE='22023'; END IF;
                assignment_key:='access-'||p_id;
                SELECT * INTO c FROM public."case" WHERE agency_id=a AND id=p_case FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.user_account WHERE agency_id=a
                    AND id IN (p_actor,p_account,c.assigned_coordinator_id) FOR SHARE;
                PERFORM 1 FROM public.assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                v_now:=clock_timestamp();

                -- An exact retry changes nothing, even after the assignment was ended.
                SELECT * INTO retained FROM public.assignment WHERE agency_id=a AND id=assignment_key;
                IF FOUND THEN
                    IF ROW(retained.case_id,retained.agency_user_id,retained.scope,retained.approver_id)
                        IS DISTINCT FROM ROW(p_case,p_account,p_scope,p_actor)
                    THEN RAISE EXCEPTION 'Conflicting case assignment request' USING ERRCODE='23505'; END IF;
                    RETURN public.eisc_case_access_view(a,p_case,v_now);
                END IF;

                IF c.status<>'open' AND p_scope<>'audit_export' THEN RAISE EXCEPTION 'Open case required' USING ERRCODE='23514'; END IF;
                -- Nobody approves their own access, and a coordinator cannot choose their own reviewer.
                IF EXISTS (SELECT 1 FROM public.user_account issuer JOIN public.user_account other
                    ON other.agency_id=issuer.agency_id AND other.person_id=issuer.person_id
                    WHERE issuer.agency_id=a AND issuer.id=p_actor AND other.id IN (p_account,c.assigned_coordinator_id))
                THEN RAISE EXCEPTION 'Independent administrator required' USING ERRCODE='42501'; END IF;
                IF v_role='supervisor' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'reviewers' ? p_account,false)
                    OR v_role='biller' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'billers' ? p_account,false)
                    OR v_role='evaluator' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'evaluators' ? p_account,false)
                    OR v_role='coordinator' AND NOT EXISTS (SELECT 1 FROM public.user_account u
                        JOIN public.assignment e ON e.agency_id=u.agency_id AND e.agency_user_id=u.id AND e.case_id=p_case
                            AND e.role='coordinator' AND e.scope='events' AND e."start"<=v_now
                            AND (e."end" IS NULL OR e."end">v_now)
                        WHERE u.agency_id=a AND u.id=p_account AND u.id=c.assigned_coordinator_id
                          AND u.disabled_at IS NULL AND 'coordinator'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                THEN RAISE EXCEPTION 'Eligible account required' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=p_case
                    AND x.agency_user_id=p_account AND x.role=v_role AND x.scope=p_scope
                    AND (x."end" IS NULL OR x."end">v_now))
                THEN RAISE EXCEPTION 'Assignment already current' USING ERRCODE='23505'; END IF;

                INSERT INTO public.assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES(a,assignment_key,p_case,p_account,v_role,p_scope,v_now,p_actor,p_actor,v_now);
                PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_granted',assignment_key,
                    jsonb_build_object('case',p_case,'account',p_account,'role',v_role,'scope',p_scope));
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $function$;

            -- Every read, build, opening and download asks this again.
            CREATE FUNCTION eisc_case_export_authorize(p_actor text,p_case text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp();
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u JOIN public.assignment x
                        ON x.agency_id=u.agency_id AND x.agency_user_id=u.id
                    WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                      AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                      AND x.case_id=p_case AND x.role='supervisor' AND x.scope='audit_export'
                      AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                THEN RAISE EXCEPTION 'Current case export assignment required' USING ERRCODE='42501'; END IF;
                RETURN a;
            END $$;

            -- Reads tables that the web service itself cannot read, so it checks the
            -- reviewer first. Database logins, sign-in secrets and the identities of
            -- other children are left out.
            CREATE FUNCTION eisc_case_export_records(p_actor text,p_case text)
            RETURNS TABLE(section text,record_id text,record jsonb) LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            #variable_conflict use_column
            DECLARE a text:=public.eisc_case_export_authorize(p_actor,p_case);
            BEGIN
                RETURN QUERY
                WITH direct AS MATERIALIZED (
                        SELECT 'case'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public."case" x WHERE x.agency_id=a AND x.id=p_case
                        UNION ALL SELECT 'assignment'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.assignment x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'emergency_access'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.emergency_access_grant x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'referral_admission'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.referral_admission_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'referral_admission_receipt'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.referral_admission_receipt x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.referral_admission_evidence p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.evidence_id)
                        UNION ALL SELECT 'referral_identity_scope'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.referral_identity_scope x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.referral_admission_evidence p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.evidence_id)
                        UNION ALL SELECT 'referral_identity_review'::text AS section,(x.evidence_id)::text AS record_id,to_jsonb(x)-'distinct_peers' AS record FROM public.referral_identity_review x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.referral_admission_evidence p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.evidence_id)
                        UNION ALL SELECT 'referral_exception'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.referral_exception_report x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'referral_exception_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.referral_exception_review x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.referral_exception_report p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.report_id)
                        UNION ALL SELECT 'contact'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.event x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'contact_signing_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.papone_signing_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'task'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.task x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'task_closing'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.task_close_receipt x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'task_request'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.stage_task_request x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'intake_milestone_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.intake_milestone_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'intake_milestone_reconciliation'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.intake_milestone_reconciliation x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'consent'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.consent x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'decision_authority_review'::text AS section,(x.request_id)::text AS record_id,to_jsonb(x) AS record FROM public.decision_authority_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'case_document'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.case_document_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'case_document_receipt'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.case_document_receipt x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_followup'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_followup_assignment x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_followup_completion'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_followup_completion x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.evaluation_followup_assignment p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.assignment_id)
                        UNION ALL SELECT 'evaluation_packet_requirement'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.mde_packet_applicability x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_packet_document'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.mde_packet_intake x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_packet_review'::text AS section,(x.intake_id)::text AS record_id,to_jsonb(x) AS record FROM public.mde_packet_review x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.mde_packet_intake p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.intake_id)
                        UNION ALL SELECT 'evaluation_team'::text AS section,(x.document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_team_record x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_access'::text AS section,(x.document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_access_record x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_family_choice'::text AS section,(x.document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_family_choice x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_domain'::text AS section,(x.report_document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_domain_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_source'::text AS section,(x.report_document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_source_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_conclusion'::text AS section,(x.report_document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_team_conclusion x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'evaluation_packet_receipt'::text AS section,(x.report_document_id)::text AS record_id,to_jsonb(x) AS record FROM public.evaluation_packet_receipt x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'plan'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.plan x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'plan_amendment'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.ifsp_amendment x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'plan_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.recurring_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'service'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.service x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'authorization'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public."authorization" x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.service p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.service_id)
                        UNION ALL SELECT 'authorization_change_approval'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.authorization_change_approval x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'authorization_change_receipt'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.authorization_change_receipt x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.authorization_change_approval p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.approval_id)
                        UNION ALL SELECT 'staffing_action'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_action x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'staffing_preference'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_preference x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'staffing_outreach'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_outreach x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'staffing_timing'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_timing_report x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'staffing_delivery'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_delivery_report x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'staffing_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.staffing_report_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'monthly_monitoring'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.monthly_monitoring x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'coverage_proposal'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_coverage_proposal x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'temporary_coverage'::text AS section,(x.proposal_id)::text AS record_id,to_jsonb(x)-'login_name' AS record FROM public.coordinator_temporary_coverage x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.coordinator_coverage_proposal p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.proposal_id)
                        UNION ALL SELECT 'temporary_coverage_end'::text AS section,(x.proposal_id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_temporary_coverage_revocation x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.coordinator_coverage_proposal p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.proposal_id)
                        UNION ALL SELECT 'delegated_report'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_delegated_work x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'delegated_report_handoff'::text AS section,(x.report_id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_delegated_work_handoff x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.coordinator_delegated_work p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.report_id)
                        UNION ALL SELECT 'delegated_followup'::text AS section,(x.report_id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_delegated_followup x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'delegated_followup_reconciliation'::text AS section,(x.report_id)::text AS record_id,to_jsonb(x) AS record FROM public.coordinator_delegated_followup_reconciliation x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'reassignment'::text AS section,(x.proposal_id)::text AS record_id,to_jsonb(x)-'login_name' AS record FROM public.coordinator_permanent_reassignment x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'stage_evidence'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.case_stage_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'stage_evidence_review'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.stage_evidence_review x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'transition_action'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.review_transition_action x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'transition_closing'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'case_completion'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.case_completion_action x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_line'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_line x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_revision'::text AS section,(x.line_id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_revision x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.revenue_line p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.line_id)
                        UNION ALL SELECT 'billing_evidence'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_evidence x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_payment'::text AS section,(x.remittance_id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_payment x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_request'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_request x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_units'::text AS section,(x.line_id)::text AS record_id,to_jsonb(x) AS record FROM public.revenue_unit_consumption x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.revenue_line p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.line_id)
                        UNION ALL SELECT 'earlier_billing_line'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.billing_line x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'billing_policy'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.policy_rule x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.revenue_line p WHERE p.agency_id=a AND p.case_id=p_case AND (p.policy_id=x.id AND p.policy_version=x.version OR p.rate_id=x.id AND p.rate_version=x.version))
                        UNION ALL SELECT 'draft_job'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.draft_job x WHERE x.agency_id=a AND x.case_id=p_case
                        UNION ALL SELECT 'draft_decision'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.draft_decision x WHERE x.agency_id=a AND EXISTS (SELECT 1 FROM public.draft_job p WHERE p.agency_id=a AND p.case_id=p_case AND p.id=x.job_id)
                        UNION ALL SELECT 'earlier_export'::text AS section,(x.id)::text AS record_id,to_jsonb(x) AS record FROM public.audit_export_receipt x WHERE x.agency_id=a AND x.case_id=p_case
                ), audited AS MATERIALIZED (
                    SELECT 'audit_entry'::text AS section,lpad(e.sequence::text,12,'0') AS record_id,to_jsonb(e) AS record
                    FROM public.audit_event e WHERE e.agency_id=a AND e.target_kind<>'agency' AND e.target_id IN (
                        SELECT v FROM direct d CROSS JOIN LATERAL (VALUES (d.record->>'id'),(d.record->>'line_id')) k(v)
                        WHERE v IS NOT NULL)
                ), named AS MATERIALIZED (
                    -- Every text value in the records, to find the people and files they name.
                    SELECT DISTINCT v#>>'{}' AS value
                    FROM (SELECT record FROM direct UNION ALL SELECT record FROM audited) d
                    CROSS JOIN LATERAL jsonb_path_query(d.record,'$.**') v
                    WHERE jsonb_typeof(v)='string'
                ), accounts AS MATERIALIZED (
                    SELECT u.* FROM public.user_account u JOIN named n ON n.value=u.id WHERE u.agency_id=a
                ), people AS MATERIALIZED (
                    SELECT p.* FROM public.person p WHERE p.agency_id=a
                      AND (p.id IN (SELECT value FROM named) OR p.id IN (SELECT person_id FROM accounts))
                )
                SELECT * FROM direct
                UNION ALL SELECT * FROM audited
                UNION ALL SELECT 'account',u.id,jsonb_build_object('id',u.id,'person_id',u.person_id,
                    'roles',u.roles,'disabled_at',u.disabled_at,'created_at',u.created_at) FROM accounts u
                UNION ALL SELECT 'person',p.id,to_jsonb(p) FROM people p
                UNION ALL SELECT 'identity_verification',i.sequence::text,to_jsonb(i)
                    FROM public.identity_verification i WHERE i.agency_id=a AND i.person_id IN (SELECT id FROM people)
                UNION ALL SELECT 'document',b.id,to_jsonb(b)
                    FROM public.blob b JOIN named n ON n.value=b.id WHERE b.agency_id=a;
            END $$;

            REVOKE ALL ON FUNCTION eisc_case_export_authorize(text,text),
                eisc_case_export_records(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
