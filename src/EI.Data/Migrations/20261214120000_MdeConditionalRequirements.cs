using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214120000_MdeConditionalRequirements")]
public sealed class MdeConditionalRequirements : Migration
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
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'mde_report',
                    'mde_summary',
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment'));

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
                            'verified_ei_closure')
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
                            'mde_family_assessment')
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
                    'mde_family_assessment'));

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
                    'mde_family_assessment')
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
                    'mde_family_assessment')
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

            CREATE TABLE mde_packet_applicability (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                kind text NOT NULL,
                version integer NOT NULL,
                decision text NOT NULL,
                checklist_id text NOT NULL,
                source_hash text NOT NULL,
                reviewer_id text NOT NULL,
                reason text NOT NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,case_id,kind,version),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,checklist_id)
                    REFERENCES mde_packet_intake(agency_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                CHECK (id ~ '^[0-9a-f]{32}$'),
                CHECK (version>0),
                CHECK (source_hash ~ '^[0-9a-f]{64}$'),
                CHECK (decision IN ('required','not_applicable')),
                CHECK (char_length(reason) BETWEEN 12 AND 500),
                CHECK (reason=btrim(reason)),

                CHECK (kind IN (
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment'))
            );

            ALTER TABLE mde_packet_applicability
                ENABLE ROW LEVEL SECURITY;

            ALTER TABLE mde_packet_applicability
                FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope
                ON mde_packet_applicability
                USING (
                    agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (
                    agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE
                ON mde_packet_applicability
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE
                ON mde_packet_applicability
                FOR EACH STATEMENT EXECUTE FUNCTION
                    eisc_reject_history_change();

            CREATE FUNCTION eisc_mde_packet_applicability_version(
                p_case text,p_kind text)
            RETURNS integer
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                result integer;
            BEGIN
                IF p_kind IS NULL OR p_kind NOT IN (
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment')
                THEN
                    RAISE EXCEPTION 'Conditional kind required'
                        USING ERRCODE='22023';
                END IF;

                m:=public.eisc_mde_packet_context(
                    p_case,p_kind,true);

                SELECT coalesce(max(version),0)
                INTO result
                FROM public.mde_packet_applicability
                WHERE agency_id=m.agency_id
                  AND case_id=p_case AND kind=p_kind;

                RETURN result;
            END;
            $$;

            CREATE FUNCTION eisc_mde_packet_applicability(
                p_case text,p_kind text,p_id text,
                p_expected integer,p_checklist text,
                p_hash text,p_decision text,p_reason text)
            RETURNS text
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                retained public.mde_packet_applicability%ROWTYPE;
                current_version integer;
                checked_at timestamptz;
            BEGIN
                IF p_kind IS NULL OR p_kind NOT IN (
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment')
                   OR p_id IS NULL
                   OR p_id !~ '^[0-9a-f]{32}$'
                   OR p_expected IS NULL
                   OR p_expected<0
                   OR p_expected=2147483647
                   OR p_checklist IS NULL
                   OR p_checklist !~ '^[0-9a-f]{32}$'
                   OR p_hash IS NULL
                   OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_decision IS NULL
                   OR p_decision NOT IN (
                       'required','not_applicable')
                   OR p_reason IS NULL
                   OR char_length(btrim(p_reason))
                       NOT BETWEEN 12 AND 500
                THEN
                    RAISE EXCEPTION 'Invalid applicability decision'
                        USING ERRCODE='22023';
                END IF;

                m:=public.eisc_mde_packet_context(
                    p_case,p_kind,true);

                checked_at:=clock_timestamp();

                SELECT * INTO retained
                FROM public.mde_packet_applicability
                WHERE agency_id=m.agency_id AND id=p_id;

                IF FOUND THEN
                    IF retained.case_id=p_case
                       AND retained.kind=p_kind
                       AND retained.version=p_expected+1
                       AND retained.checklist_id=p_checklist
                       AND retained.source_hash=p_hash
                       AND retained.decision=p_decision
                       AND retained.reason=btrim(p_reason)
                       AND retained.reviewer_id=m.actor_id
                    THEN
                        RETURN retained.decision;
                    END IF;

                    RAISE EXCEPTION 'Conflicting applicability request'
                        USING ERRCODE='23505';
                END IF;

                SELECT coalesce(max(version),0)
                INTO current_version
                FROM public.mde_packet_applicability
                WHERE agency_id=m.agency_id
                  AND case_id=p_case AND kind=p_kind;

                IF current_version<>p_expected THEN
                    RAISE EXCEPTION 'Applicability version changed'
                        USING ERRCODE='23514';
                END IF;

                -- The decision must use the exact independently
                -- reviewed current submission checklist.
                IF NOT EXISTS (
                    SELECT 1
                    FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r
                      ON r.agency_id=p.agency_id
                     AND r.intake_id=p.id
                    JOIN public.case_stage_evidence e
                      ON e.agency_id=r.agency_id
                     AND e.id=r.evidence_id
                     AND e.case_id=p.case_id
                     AND e.kind=p.kind
                     AND e.blob_id=p.blob_id
                    JOIN public.blob b
                      ON b.agency_id=p.agency_id
                     AND b.id=p.blob_id
                    JOIN public.user_account u
                      ON u.agency_id=r.agency_id
                     AND u.id=r.reviewer_id
                    WHERE p.agency_id=m.agency_id
                      AND p.case_id=p_case
                      AND p.id=p_checklist
                      AND p.kind='mde_submission_checklist'
                      AND p.submitted_by<>m.actor_id
                      AND p.submitted_by<>r.reviewer_id
                      AND p.created_at<=checked_at
                      AND r.created_at<=checked_at
                      AND r.decision='verified'
                      AND r.reviewed_hash=p_hash
                      AND b.hash=p_hash
                      AND b.bucket='originals'
                      AND b.superseded_at IS NULL
                      AND u.disabled_at IS NULL
                      AND u.argon2_hash IS NOT NULL
                      AND u.totp_secret IS NOT NULL
                      AND 'supervisor'=ANY(u.roles)
                      AND EXISTS (
                          SELECT 1 FROM public.assignment a
                          WHERE a.agency_id=p.agency_id
                            AND a.case_id=p.case_id
                            AND a.agency_user_id=u.id
                            AND a.role='supervisor'
                            AND a.scope='documents_review'
                            AND a.created_at<=checked_at
                            AND a."start"<=checked_at
                            AND (a."end" IS NULL
                                OR a."end">checked_at)
                      )
                      AND NOT EXISTS (
                          SELECT 1
                          FROM public.mde_packet_intake s
                          WHERE s.agency_id=p.agency_id
                            AND s.previous_id=p.id
                      )
                ) THEN
                    RAISE EXCEPTION
                        'Current independently verified checklist required'
                        USING ERRCODE='23514';
                END IF;

                INSERT INTO public.mde_packet_applicability (
                    agency_id,id,case_id,kind,version,
                    decision,checklist_id,source_hash,
                    reviewer_id,reason,created_at)
                VALUES (
                    m.agency_id,p_id,p_case,p_kind,
                    p_expected+1,p_decision,p_checklist,
                    p_hash,m.actor_id,btrim(p_reason),checked_at);

                PERFORM public.eisc_mde_packet_audit(
                    m.agency_id,m.actor_id,
                    'mde_packet_applicability_recorded',
                    p_id,jsonb_build_object(
                        'caseId',p_case,
                        'kind',p_kind,
                        'version',p_expected+1,
                        'decision',p_decision,
                        'checklistId',p_checklist,
                        'sourceHash',p_hash,
                        'reason',btrim(p_reason)));

                RETURN p_decision;
            END;
            $$;

            REVOKE ALL ON mde_packet_applicability FROM PUBLIC;

            REVOKE ALL ON FUNCTION
                eisc_mde_packet_context(text,text,boolean),
                eisc_mde_packet_applicability_version(text,text),
                eisc_mde_packet_applicability(
                    text,text,text,integer,text,text,text,text)
            FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException(
            "Conditional packet history must be preserved.");
    }
}
