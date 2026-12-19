using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215230000_CoordinatorCoverageInspection")]
public sealed class CoordinatorCoverageInspection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- A historical receipt is never evidence of current execution eligibility.
            -- NULL proposal ID requests a live, scoped planning snapshot only.
            CREATE FUNCTION eisc_inspect_coverage_proposal(p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.coordinator_coverage_principal%ROWTYPE;
                c public."case"%ROWTYPE; prior public.coordinator_coverage_proposal%ROWTYPE;
                v_now timestamptz; v_approver_person text; result jsonb; digest text;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_runtime','MEMBER')
                    OR pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                THEN RAISE EXCEPTION 'Dedicated coverage operator required' USING ERRCODE='42501'; END IF;

                SELECT * INTO m FROM public.coordinator_coverage_principal
                    WHERE login_name=session_user AND revoked_at IS NULL;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active coverage operator binding required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',m.agency_id,true);
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||m.agency_id,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||m.agency_id,0));
                PERFORM 1 FROM public.coordinator_coverage_principal WHERE login_name=session_user
                    AND agency_id=m.agency_id AND actor_id=m.actor_id AND revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Coverage binding invalidated' USING ERRCODE='42501'; END IF;
                SELECT person_id INTO v_approver_person FROM public.user_account
                    WHERE agency_id=m.agency_id AND id=m.actor_id AND disabled_at IS NULL
                      AND argon2_hash IS NOT NULL AND totp_secret IS NOT NULL AND 'supervisor'=ANY(roles) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                IF NOT EXISTS(SELECT 1 FROM public.assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                    AND a.agency_user_id=m.actor_id AND a.role='supervisor' AND a.scope='coordination_assignment'
                    AND a.created_at<=clock_timestamp() AND a."start"<=clock_timestamp()
                    AND (a."end" IS NULL OR a."end">clock_timestamp()))
                THEN RAISE EXCEPTION 'Dedicated current coverage approval scope required' USING ERRCODE='42501'; END IF;
                SELECT * INTO c FROM public."case" WHERE agency_id=m.agency_id AND id=p_case AND status='open' FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Open case required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM public.task WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                v_now:=clock_timestamp();
                IF c.created_at>v_now OR m.created_at>v_now OR NOT EXISTS (SELECT 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=m.actor_id
                      AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=v_now
                      AND a."start"<=v_now AND (a."end" IS NULL OR a."end">v_now))
                THEN RAISE EXCEPTION 'Dedicated current coverage approval scope required' USING ERRCODE='42501'; END IF;

                IF p_id IS NOT NULL THEN
                    SELECT * INTO prior FROM public.coordinator_coverage_proposal
                    WHERE agency_id=m.agency_id AND case_id=p_case AND id=p_id AND approver_id=m.actor_id;
                    IF NOT FOUND THEN RAISE EXCEPTION 'Exact authorized proposal required' USING ERRCODE='42501'; END IF;
                    result:=prior.result_json;
                    digest:=prior.request_hash;
                ELSE
                    result:=jsonb_build_object('status','planning_only','caseId',p_case,
                        'primaryId',c.assigned_coordinator_id,'originalReferralDate',c.referral_date,
                        'expectedVersion',(SELECT coalesce(max(version),0) FROM public.coordinator_coverage_proposal
                            WHERE agency_id=m.agency_id AND case_id=p_case),
                        'sourceAssignments',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',a.id,'scope',a.scope,
                            'startsAt',a."start",'endsAt',a."end") ORDER BY a.id),'[]'::jsonb)
                            FROM public.assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                              AND a.agency_user_id=c.assigned_coordinator_id AND a.role='coordinator'
                              AND a.created_at<=v_now AND ("end" IS NULL OR "end">v_now)),
                        'openTasks',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',t.id,'kind',t.kind,
                            'dueAt',t.due_at,'deadlineBasis',t.deadline_basis) ORDER BY t.id),'[]'::jsonb)
                            FROM public.task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case
                              AND t.owner_id=c.assigned_coordinator_id AND t.status='open' AND t.created_at<=v_now));
                    digest:=encode(sha256(convert_to(result::text,'UTF8')),'hex');
                END IF;
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',
                    CASE WHEN p_id IS NULL THEN 'coverage_candidates_inspected' ELSE 'coverage_proposal_inspected' END,
                    CASE WHEN p_id IS NULL THEN 'case' ELSE 'coverage_proposal' END,coalesce(p_id,p_case),
                    v_now,digest,m.actor_id,v_now);
                RETURN result;
            END $$;
            REVOKE ALL ON FUNCTION eisc_inspect_coverage_proposal(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Coverage inspection audit history must be retained.");
}
