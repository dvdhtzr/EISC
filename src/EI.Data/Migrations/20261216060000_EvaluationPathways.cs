using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216060000_EvaluationPathways")]
public sealed class EvaluationPathways : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check,
                DROP CONSTRAINT stage_evidence_visit_binding;

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN (
                    'signed_health_evidence',
                    'written_opt_out',
                    'verified_first_visit',
                    'verified_change_request',
                    'verified_prior_visit',
                    'verified_cpse_notification',
                    'verified_packet_transfer',
                    'verified_ei_closure',
                    'verified_initial_contact',
                    'verified_initial_appointment',
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'mde_report',
                    'mde_summary',
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment',
                    'screening_plan',
                    'screening_consent',
                    'screening_report',
                    'diagnosed_condition_pathway'));

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (
                    (
                        kind IN (
                            'verified_first_visit',
                            'verified_change_request',
                            'verified_prior_visit',
                            'verified_packet_transfer')
                        AND service_id IS NOT NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN (
                            'verified_cpse_notification',
                            'verified_ei_closure',
                            'verified_initial_contact',
                            'verified_initial_appointment')
                        AND service_id IS NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN (
                            'signed_health_evidence',
                            'written_opt_out',
                            'mde_submission_checklist',
                            'mde_signed_evaluation_consent',
                            'mde_eihub_summary',
                            'mde_report',
                            'mde_summary',
                            'mde_telehealth_consent',
                            'mde_delay_documentation',
                            'mde_outside_evaluation',
                            'mde_family_assessment',
                    'screening_plan',
                    'screening_consent',
                    'screening_report',
                    'diagnosed_condition_pathway')
                        AND service_id IS NULL
                    )
                );

            ALTER TABLE mde_packet_intake
                DROP CONSTRAINT mde_packet_intake_kind_check;

            ALTER TABLE mde_packet_intake
                ADD CONSTRAINT mde_packet_intake_kind_check
                CHECK (kind IN (
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'signed_health_evidence',
                    'mde_report',
                    'mde_summary',
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment',
                    'screening_plan',
                    'screening_consent',
                    'screening_report',
                    'diagnosed_condition_pathway'));

            CREATE OR REPLACE FUNCTION eisc_mde_packet_context(
                p_case text,p_kind text,p_review boolean)
            RETURNS public.mde_packet_principal
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                required_role text;
                required_scope text;
                v_packet_now timestamptz;
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname=session_user
                      AND rolcanlogin
                      AND NOT rolsuper
                      AND NOT rolcreatedb
                      AND NOT rolcreaterole
                      AND NOT rolbypassrls
                      AND NOT rolreplication
                )
                OR NOT pg_has_role(
                    session_user,'eisc_packet_operator','MEMBER')
                OR pg_has_role(
                    session_user,'eisc_runtime','MEMBER')
                THEN
                    RAISE EXCEPTION 'Packet principal denied'
                        USING ERRCODE='42501';
                END IF;

                SELECT * INTO m
                FROM public.mde_packet_principal
                WHERE login_name=session_user
                  AND revoked_at IS NULL;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active packet binding required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM set_config(
                    'eisc.agency_id',m.agency_id,true);

                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:'||m.agency_id,0));

                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:browser-auth:'||m.agency_id,0));

                v_packet_now:=clock_timestamp();

                required_role:=CASE WHEN p_review
                    THEN 'supervisor' ELSE 'evaluator' END;

                required_scope:=CASE WHEN p_review
                    THEN 'documents_review' ELSE 'evaluation' END;

                PERFORM 1 FROM public.user_account u
                WHERE u.agency_id=m.agency_id
                  AND u.id=m.actor_id
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND required_role=ANY(u.roles)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Current clinical role required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.mde_packet_principal p
                WHERE p.login_name=session_user
                  AND p.agency_id=m.agency_id
                  AND p.actor_id=m.actor_id
                  AND p.revoked_at IS NULL
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Packet binding invalidated'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind IS NULL OR p_kind NOT IN (
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'signed_health_evidence',
                    'mde_report',
                    'mde_summary',
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment',
                    'screening_plan',
                    'screening_consent',
                    'screening_report',
                    'diagnosed_condition_pathway')
                THEN
                    RAISE EXCEPTION 'Invalid packet classification'
                        USING ERRCODE='22023';
                END IF;

                PERFORM 1 FROM public."case" c
                WHERE c.agency_id=m.agency_id
                  AND c.id=p_case AND c.status='open'
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Open case required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.assignment a
                WHERE a.agency_id=m.agency_id
                  AND a.case_id=p_case
                  AND a.agency_user_id=m.actor_id
                  AND a.role=required_role
                  AND a.scope=required_scope
                  AND a."start"<=v_packet_now
                  AND (a."end" IS NULL OR a."end">v_packet_now)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Explicit packet assignment required'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind IN (
                    'mde_signed_evaluation_consent',
                    'mde_telehealth_consent',
                    'mde_family_assessment',
                    'screening_consent')
                THEN
                    PERFORM 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id
                      AND a.case_id=p_case
                      AND a.agency_user_id=m.actor_id
                      AND a.role=required_role
                      AND a.scope='consents'
                      AND a."start"<=v_packet_now
                      AND (a."end" IS NULL OR a."end">v_packet_now)
                    FOR SHARE;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Separate consent scope required'
                            USING ERRCODE='42501';
                    END IF;
                END IF;

                RETURN m;
            END;
            $$;

            -- New pathway decisions require distinct people, not merely distinct logins.
            CREATE FUNCTION eisc_guard_evaluation_pathway_review()
            RETURNS trigger LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.user_account submitter
                      ON submitter.agency_id=p.agency_id AND submitter.id=p.submitted_by
                    JOIN public.user_account reviewer
                      ON reviewer.agency_id=p.agency_id AND reviewer.id=NEW.reviewer_id
                    WHERE p.agency_id=NEW.agency_id AND p.id=NEW.intake_id
                      AND p.kind IN ('screening_plan','screening_consent',
                                     'screening_report','diagnosed_condition_pathway')
                      AND submitter.person_id=reviewer.person_id
                ) THEN
                    RAISE EXCEPTION 'Independent person required' USING ERRCODE='42501';
                END IF;
                RETURN NEW;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_guard_evaluation_pathway_review() FROM PUBLIC;
            CREATE TRIGGER evaluation_pathway_independent_review
                BEFORE INSERT ON mde_packet_review FOR EACH ROW
                EXECUTE FUNCTION eisc_guard_evaluation_pathway_review();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException(
            "Evaluation pathway evidence history cannot be downgraded.");
}
