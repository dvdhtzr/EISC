using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261218130000_TransitionReadinessProjection")]
public sealed class TransitionReadinessProjection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_read_transition_readiness(
                p_actor text,p_case text,p_transition text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text; birth date; birthday date; referral date;
                    rows jsonb; holds jsonb; result jsonb;
            BEGIN
                IF NOT (pg_has_role(current_user,'eisc_packet_operator','member')
                    OR pg_has_role(current_user,'eisc_runtime','member'))
                THEN RAISE EXCEPTION 'Transition read role required' USING ERRCODE='42501'; END IF;
                SELECT agency_id INTO a FROM public.user_account
                WHERE id=p_actor AND disabled_at IS NULL LIMIT 1;
                IF a IS NULL THEN RAISE EXCEPTION 'Active transition actor required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',a,true);
                SELECT c.referral_date, p.birth_date INTO referral,birth
                FROM public."case" c JOIN public.person p
                  ON p.agency_id=c.agency_id AND p.id=c.child_id
                WHERE c.agency_id=a AND c.id=p_case AND p.kind='child';
                IF referral IS NULL OR birth IS NULL
                THEN RAISE EXCEPTION 'Verified case and child identity required' USING ERRCODE='23514'; END IF;
                birthday := (birth + INTERVAL '3 years')::date;
                IF p_transition IS NULL OR btrim(p_transition)='' THEN
                    SELECT x.transition_id INTO p_transition
                    FROM public.transition_closure_evidence x
                    WHERE x.agency_id=a AND x.case_id=p_case
                    ORDER BY x.created_at DESC
                    LIMIT 1;
                    IF p_transition IS NULL THEN
                        RETURN jsonb_build_object(
                            'caseId',p_case,'transitionId',NULL,
                            'referralDate',referral,'birthDate',birth,
                            'ageThreeOn',birthday,'lateReferral',false,
                            'writtenObjectionBlocksNotification',false,
                            'ready',true,'holds','[]'::jsonb,'evidence','[]'::jsonb,
                            'noAutomaticEffect',true,'aiEnabled',false);
                    END IF;
                END IF;
                SELECT coalesce(jsonb_agg(to_jsonb(x) ORDER BY x.created_at),'[]'::jsonb)
                  INTO rows
                FROM public.transition_closure_evidence x
                WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition;
                SELECT coalesce(jsonb_agg(reason ORDER BY ord),'[]'::jsonb) INTO holds
                FROM (VALUES
                    (1,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.status IN ('recorded','completed') AND x.evidence->>'ageThreeOn'=birthday::text) THEN 'age_three_calculation_hold' END),
                    (2,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.evidence ? 'potentialPreschoolEligibility') THEN 'potential_preschool_eligibility_hold' END),
                    (3,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='notification_window' AND x.status IN ('recorded','completed') AND x.evidence->>'windowStart'=(birthday-INTERVAL '9 months')::date::text AND x.evidence->>'windowEnd'=(birthday-INTERVAL '90 days')::date::text) THEN 'notification_window_hold' END),
                    (4,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='conference_window' AND x.status IN ('recorded','completed') AND x.evidence->>'windowStart'=(birthday-INTERVAL '9 months')::date::text AND x.evidence->>'windowEnd'=(birthday-INTERVAL '90 days')::date::text) THEN 'conference_window_hold' END),
                    (5,CASE WHEN referral > (birthday-INTERVAL '90 days')::date THEN 'late_referral_pathway_review' END),
                    (6,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.status='held') THEN 'eligibility_conflict_or_review_hold' END),
                    (7,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='written_objection' AND x.status='objected') THEN 'notification_blocked_by_written_objection' END),
                    (8,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='packet_transfer_receipt' AND x.status='unknown') AND NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence r JOIN public.transition_closure_evidence u ON u.agency_id=r.agency_id AND u.case_id=r.case_id AND u.transition_id=r.transition_id AND u.kind='packet_transfer_receipt' AND u.status='unknown' AND u.evidence->>'transferId'=r.evidence->>'transferId' WHERE r.agency_id=a AND r.case_id=p_case AND r.transition_id=p_transition AND r.kind='packet_transfer_receipt' AND r.status='reconciled') THEN 'unknown_transfer_requires_reconciliation' END),
                    (9,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='packet_transfer_authority' AND x.status IN ('recorded','completed')) THEN 'packet_transfer_authority_hold' END),
                    (10,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='packet_transfer_receipt' AND x.status='reconciled') THEN 'packet_transfer_receipt_hold' END),
                    (11,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.evidence->>'continuationRequired'='true') AND NOT (EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='district_eligibility' AND x.status IN ('recorded','completed') AND x.evidence->>'eligible'='true') AND EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='district_election' AND x.status IN ('recorded','completed') AND x.evidence->>'elected'='true')) THEN 'continuation_requires_verified_eligibility_and_election' END),
                    (12,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='district_response' AND x.status IN ('recorded','completed')) THEN 'district_response_hold' END),
                    (13,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='district_placement' AND x.status IN ('recorded','completed')) THEN 'district_placement_hold' END),
                    (14,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='preschool_start' AND x.status IN ('recorded','completed')) THEN 'preschool_start_hold' END),
                    (15,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='ei_exit' AND x.status IN ('recorded','completed')) THEN 'official_ei_exit_hold' END),
                    (16,CASE WHEN NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='responsibility' AND x.status IN ('recorded','completed') AND x.evidence ? 'clinicalResponsibility' AND x.evidence ? 'financialResponsibility') THEN 'responsibility_evidence_hold' END),
                    (17,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='responsibility' AND (x.evidence->>'financialOpen'='true' OR x.evidence->>'financialStatus' IN ('open','unresolved'))) THEN 'unresolved_financial_work_hold' END),
                    (18,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='responsibility' AND x.evidence->>'overlappingUnauthorizedServices'='true') THEN 'overlapping_unauthorized_services_hold' END),
                    (19,CASE WHEN EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.evidence->>'lateEligibility'='true') AND NOT EXISTS (SELECT 1 FROM public.transition_closure_evidence x WHERE x.agency_id=a AND x.case_id=p_case AND x.transition_id=p_transition AND x.kind='eligibility_calculation' AND x.evidence->>'lateEligibilityPathway' IS NOT NULL) THEN 'late_eligibility_pathway_hold' END)
                ) v(ord,reason) WHERE reason IS NOT NULL;
                result := jsonb_build_object(
                    'caseId',p_case,'transitionId',p_transition,'referralDate',referral,
                    'birthDate',birth,'ageThreeOn',birthday,'lateReferral',referral > (birthday-INTERVAL '90 days')::date,
                    'writtenObjectionBlocksNotification',holds ? 'notification_blocked_by_written_objection',
                    'ready',jsonb_array_length(holds)=0,'holds',holds,'evidence',rows,
                    'noAutomaticEffect',true,'aiEnabled',false);
                RETURN result;
            END; $$;
            REVOKE ALL ON FUNCTION eisc_read_transition_readiness(text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Transition readiness history cannot be downgraded.");
}
