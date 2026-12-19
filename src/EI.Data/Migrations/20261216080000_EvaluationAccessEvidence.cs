using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216080000_EvaluationAccessEvidence")]
public sealed class EvaluationAccessEvidence : Migration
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
                    'diagnosed_condition_pathway','evaluation_team_plan','evaluation_access_plan'));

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
                    'diagnosed_condition_pathway','evaluation_team_plan','evaluation_access_plan')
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
                    'diagnosed_condition_pathway','evaluation_team_plan','evaluation_access_plan'));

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
                    'diagnosed_condition_pathway','evaluation_team_plan','evaluation_access_plan')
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
            CREATE OR REPLACE FUNCTION eisc_guard_evaluation_pathway_review()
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
                                     'screening_report','diagnosed_condition_pathway','evaluation_team_plan','evaluation_access_plan')
                      AND submitter.person_id=reviewer.person_id
                ) THEN
                    RAISE EXCEPTION 'Independent person required' USING ERRCODE='42501';
                END IF;
                RETURN NEW;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_guard_evaluation_pathway_review() FROM PUBLIC;


            CREATE TABLE evaluation_access_record (
                agency_id text NOT NULL,
                case_id text NOT NULL,
                document_id text NOT NULL,
                team_document_id text NOT NULL,
                reviewer_id text NOT NULL,
                source_hash text NOT NULL,
                plan jsonb NOT NULL,
                finding text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,document_id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,team_document_id) REFERENCES evaluation_team_record(agency_id,document_id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE evaluation_access_record ENABLE ROW LEVEL SECURITY;
            ALTER TABLE evaluation_access_record FORCE ROW LEVEL SECURITY;
            CREATE POLICY evaluation_access_scope ON evaluation_access_record
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER evaluation_access_no_mutation BEFORE UPDATE OR DELETE
                ON evaluation_access_record FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER evaluation_access_no_truncate BEFORE TRUNCATE
                ON evaluation_access_record FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_record_evaluation_access(
                p_case text,p_document text,p_team text,p_hash text,p_plan jsonb,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                saved public.evaluation_access_record%ROWTYPE;
                checked_at timestamptz;
                field text;
            BEGIN
                m:=public.eisc_mde_packet_context(p_case,'evaluation_access_plan',true);
                checked_at:=clock_timestamp();
                IF p_plan IS NULL OR jsonb_typeof(p_plan)<>'object'
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                THEN RAISE EXCEPTION 'Invalid access review' USING ERRCODE='22023'; END IF;
                IF (SELECT count(*) FROM jsonb_object_keys(p_plan))<>9
                THEN RAISE EXCEPTION 'Explicit access evidence fields required' USING ERRCODE='23514'; END IF;
                FOREACH field IN ARRAY ARRAY['preferredLanguage','evaluationLanguage','languageReference',
                    'specialistStatus','specialistReference','interpreterStatus','interpreterReference',
                    'feasibilityStatus','feasibilityReference']
                LOOP
                    IF coalesce(jsonb_typeof(p_plan->field),'')<>'string'
                        OR length(p_plan->>field)>140
                        OR p_plan->>field<>btrim(p_plan->>field)
                    THEN RAISE EXCEPTION 'Invalid access evidence field' USING ERRCODE='23514'; END IF;
                END LOOP;
                IF p_plan->>'specialistStatus' NOT IN ('confirmed','not_required','pending','undetermined')
                    OR p_plan->>'interpreterStatus' NOT IN ('confirmed','not_required','pending','undetermined')
                    OR p_plan->>'feasibilityStatus' NOT IN ('confirmed','hold','undetermined')
                    OR (p_plan->>'specialistStatus' IN ('confirmed','not_required') AND p_plan->>'specialistReference'='')
                    OR (p_plan->>'interpreterStatus' IN ('confirmed','not_required') AND p_plan->>'interpreterReference'='')
                    OR (p_plan->>'feasibilityStatus' IN ('confirmed','hold') AND p_plan->>'feasibilityReference'='')
                    OR (p_plan->>'interpreterStatus'='not_required'
                        AND (p_plan->>'preferredLanguage'='' OR p_plan->>'evaluationLanguage'=''
                            OR lower(p_plan->>'preferredLanguage')<>lower(p_plan->>'evaluationLanguage')))
                THEN RAISE EXCEPTION 'Unsupported access disposition' USING ERRCODE='23514'; END IF;

                SELECT * INTO saved FROM public.evaluation_access_record
                    WHERE agency_id=m.agency_id AND document_id=p_document;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.team_document_id=p_team AND saved.reviewer_id=m.actor_id
                        AND saved.source_hash=p_hash AND saved.plan=p_plan AND saved.finding=btrim(p_finding)
                    THEN RETURN saved.document_id; END IF;
                    RAISE EXCEPTION 'Immutable access review differs' USING ERRCODE='23505';
                END IF;

                IF NOT EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.case_stage_evidence e ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                        AND e.case_id=p.case_id AND e.kind=p.kind AND e.blob_id=p.blob_id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    WHERE p.agency_id=m.agency_id AND p.case_id=p_case AND p.id=p_document
                        AND p.kind='evaluation_access_plan' AND r.decision='verified'
                        AND r.reviewer_id=m.actor_id AND r.reviewed_hash=p_hash
                        AND p.created_at<=checked_at AND r.created_at<=checked_at
                        AND b.hash=p_hash AND b.bucket='originals' AND b.superseded_at IS NULL
                        AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s
                            WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                ) THEN RAISE EXCEPTION 'Current independently reviewed access plan required' USING ERRCODE='23514'; END IF;

                IF NOT EXISTS (
                    SELECT 1 FROM public.evaluation_team_record t
                    JOIN public.mde_packet_intake p ON p.agency_id=t.agency_id AND p.id=t.document_id
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=t.reviewer_id
                    WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.document_id=p_team
                      AND p.case_id=t.case_id AND p.kind='evaluation_team_plan' AND t.created_at<=checked_at
                      AND r.decision='verified' AND r.reviewer_id=t.reviewer_id AND r.reviewed_hash=t.source_hash
                      AND b.hash=t.source_hash AND b.bucket='originals' AND b.superseded_at IS NULL
                      AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                      AND 'supervisor'=ANY(u.roles)
                      AND EXISTS (SELECT 1 FROM public.assignment a WHERE a.agency_id=t.agency_id
                           AND a.case_id=t.case_id AND a.agency_user_id=u.id AND a.role='supervisor'
                           AND a.scope='documents_review' AND a.created_at<=checked_at AND a."start"<=checked_at
                           AND (a."end" IS NULL OR a."end">checked_at))
                      AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s
                           WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                      AND NOT EXISTS (
                         SELECT 1 FROM jsonb_each(t.person_bindings) binding WHERE NOT EXISTS (
                            SELECT 1 FROM public.user_account member
                            JOIN public.person person ON person.agency_id=member.agency_id AND person.id=member.person_id
                            JOIN public.assignment a ON a.agency_id=member.agency_id AND a.agency_user_id=member.id
                            WHERE member.agency_id=t.agency_id AND member.id=binding.key
                               AND member.person_id=(binding.value->>'personId') AND member.person_id<>u.person_id
                               AND member.disabled_at IS NULL AND member.argon2_hash IS NOT NULL
                               AND member.totp_secret IS NOT NULL AND 'evaluator'=ANY(member.roles)
                               AND person.verified_identity AND person.kind='staff'
                               AND a.case_id=t.case_id AND a.id=(binding.value->>'assignmentId')
                               AND a.role='evaluator' AND a.scope='evaluation' AND a.created_at<=checked_at
                               AND a."start"<=checked_at AND (a."end" IS NULL OR a."end">checked_at)
                         )
                      )
                ) THEN RAISE EXCEPTION 'Current independently reviewed team required' USING ERRCODE='23514'; END IF;

                INSERT INTO public.evaluation_access_record
                    VALUES (m.agency_id,p_case,p_document,p_team,m.actor_id,p_hash,p_plan,btrim(p_finding),checked_at);
                PERFORM public.eisc_mde_packet_audit(m.agency_id,m.actor_id,'evaluation_access_recorded',
                    p_document,jsonb_build_object('caseId',p_case,'teamDocumentId',p_team,
                        'sourceHash',p_hash,'plan',p_plan,'finding',btrim(p_finding)));
                RETURN p_document;
            END;
            $$;
            REVOKE ALL ON evaluation_access_record FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_evaluation_access(text,text,text,text,jsonb,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Evaluation access evidence cannot be downgraded.");
}
