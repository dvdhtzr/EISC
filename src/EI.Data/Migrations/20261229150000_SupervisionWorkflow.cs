using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an assigned supervisor cover or reassign a case from the browser, under
// the same rules as the offline coverage operator, and adds first-visit tasks.
[DbContext(typeof(EiscDbContext))]
[Migration("20261229150000_SupervisionWorkflow")]
public sealed class SupervisionWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- One set of rules, two ways in. The offline operator is identified by its
            -- database login. The browser names the signed-in supervisor through the
            -- restricted runtime, and its records keep no login name.
            ALTER TABLE coordinator_temporary_coverage ALTER COLUMN login_name DROP NOT NULL;
            ALTER TABLE coordinator_permanent_reassignment ALTER COLUMN login_name DROP NOT NULL;

            CREATE FUNCTION eisc_coverage_task_scope(p_kind text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN p_kind IN ('initial_contact','initial_appointment','referral_day_45','mde_packet') THEN 'intake'
                    WHEN p_kind='obtain_signed_health_evidence' THEN 'evaluation'
                    WHEN p_kind='confirm_first_visit' THEN 'staffing'
                    WHEN p_kind='coordinator_followup' THEN 'events' END;
            $$;

            CREATE FUNCTION eisc_coverage_operator_identity()
            RETURNS coordinator_coverage_principal LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.coordinator_coverage_principal%ROWTYPE;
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
                RETURN m;
            END $$;

            -- The runtime supplies an actor that it has already authenticated. Every rule
            -- below still checks that actor's current account, role and case assignment.
            CREATE FUNCTION eisc_coverage_browser_identity(p_actor text)
            RETURNS coordinator_coverage_principal LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.coordinator_coverage_principal%ROWTYPE;
            BEGIN
                m.agency_id:=public.eisc_delegated_work_runtime_agency();
                m.actor_id:=p_actor;
                m.created_at:='-infinity';
                RETURN m;
            END $$;

            CREATE FUNCTION public.eisc_coverage_submit(m coordinator_coverage_principal, p_case text, p_id text, p_expected integer, p_primary text, p_target text, p_mode text, p_end timestamp with time zone, p_sources text[], p_tasks text[], p_reason text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE
                c public."case"%ROWTYPE; prior public.coordinator_coverage_proposal%ROWTYPE;
                v_now timestamptz; payload jsonb; digest text; result jsonb;
                scopes text[]; grants jsonb; work jsonb; approval_ids text[]; v_count integer;
                v_temporary boolean; v_approver_person text; v_target_person text; v_primary_person text;
            BEGIN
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

                SELECT array_agg(a.id ORDER BY a.id) INTO approval_ids FROM public.assignment a
                    WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=m.actor_id
                      AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=v_now
                      AND a."start"<=v_now AND (a."end" IS NULL OR a."end">v_now);
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_expected>=2147483647 OR p_primary IS NULL OR p_target IS NULL
                    OR p_mode IS NULL OR p_mode NOT IN ('temporary_coverage','permanent_reassignment')
                    OR p_reason IS NULL OR length(btrim(p_reason)) NOT BETWEEN 1 AND 4000
                    OR p_sources IS NULL OR cardinality(p_sources)<1 OR cardinality(p_sources)>100
                    OR p_tasks IS NULL OR cardinality(p_tasks)>1000
                    OR cardinality(p_sources)<>(SELECT count(DISTINCT x) FROM unnest(p_sources) x)
                    OR cardinality(p_tasks)<>(SELECT count(DISTINCT x) FROM unnest(p_tasks) x)
                    OR EXISTS(SELECT 1 FROM unnest(p_sources||p_tasks) x WHERE length(btrim(x))=0)
                    OR (p_mode='temporary_coverage' AND (p_end IS NULL OR NOT isfinite(p_end)))
                    OR (p_mode='permanent_reassignment' AND p_end IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid exact coverage proposal' USING ERRCODE='22023'; END IF;
                v_temporary:=p_mode='temporary_coverage';
                payload:=jsonb_build_object('caseId',p_case,'id',p_id,'expectedVersion',p_expected,
                    'primaryId',p_primary,'targetId',p_target,'mode',p_mode,'endsAt',p_end,
                    'sourceAssignmentIds',to_jsonb(p_sources),'taskIds',to_jsonb(p_tasks),'reason',p_reason,
                    'approverId',m.actor_id);
                digest:=encode(sha256(convert_to(payload::text,'UTF8')),'hex');
                SELECT * INTO prior FROM public.coordinator_coverage_proposal WHERE agency_id=m.agency_id AND id=p_id;
                IF FOUND THEN
                    IF prior.request_hash IS DISTINCT FROM digest OR prior.approver_id<>m.actor_id
                    THEN RAISE EXCEPTION 'Conflicting coverage proposal request' USING ERRCODE='23505'; END IF;
                    INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                    VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination','coverage_proposal_replay',
                        'coverage_proposal',p_id,v_now,digest,m.actor_id,v_now);
                    RETURN prior.result_json;
                END IF;
                IF p_expected<>(SELECT coalesce(max(version),0) FROM public.coordinator_coverage_proposal
                    WHERE agency_id=m.agency_id AND case_id=p_case)
                THEN RAISE EXCEPTION 'Stale proposal version' USING ERRCODE='23514'; END IF;
                IF c.assigned_coordinator_id IS DISTINCT FROM p_primary OR p_primary=p_target
                    OR p_primary=m.actor_id OR p_target=m.actor_id
                    OR (v_temporary AND p_end<=v_now)
                THEN RAISE EXCEPTION 'Current primary and separate eligible coordinator required' USING ERRCODE='23514'; END IF;
                SELECT person_id INTO v_primary_person FROM public.user_account
                    WHERE agency_id=m.agency_id AND id=p_primary FOR SHARE;
                SELECT person_id INTO v_target_person FROM public.user_account
                    WHERE agency_id=m.agency_id AND id=p_target AND disabled_at IS NULL
                      AND argon2_hash IS NOT NULL AND totp_secret IS NOT NULL AND 'coordinator'=ANY(roles) FOR SHARE;
                IF NOT FOUND OR v_primary_person IS NULL OR v_primary_person=v_target_person
                    OR v_approver_person=v_target_person OR v_approver_person=v_primary_person
                THEN RAISE EXCEPTION 'Separate enrolled target coordinator required' USING ERRCODE='42501'; END IF;

                SELECT array_agg(a.scope ORDER BY a.scope),count(*),
                    coalesce(jsonb_agg(jsonb_build_object('priorAssignmentId',a.id,'scope',a.scope,
                      'previousOwnerId',a.agency_user_id,'delegateId',p_target,'originalStartsAt',a."start",
                      'originalEndsAt',a."end",'startsAt',v_now,'endsAt',CASE WHEN v_temporary THEN p_end ELSE a."end" END,
                      'endPriorAssignment',NOT v_temporary) ORDER BY a.scope),'[]'::jsonb)
                    INTO scopes,v_count,grants FROM public.assignment a
                    WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=p_primary
                      AND a.role='coordinator' AND a.id=ANY(p_sources) AND a.created_at<=v_now
                      AND a."start"<=v_now AND (a."end" IS NULL OR a."end">v_now)
                      AND a.scope IN ('events','intake','evaluation','staffing','plans','consents','transition','review')
                      AND (NOT v_temporary OR a."end" IS NULL OR a."end">=p_end);
                IF v_count<>cardinality(p_sources) OR NOT coalesce('events'=ANY(scopes),false)
                    OR cardinality(scopes)<>(SELECT count(DISTINCT x) FROM unnest(scopes) x)
                THEN RAISE EXCEPTION 'Current exact source scope required' USING ERRCODE='23514'; END IF;
                IF NOT v_temporary AND EXISTS (SELECT 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=p_primary
                      AND a.role='coordinator' AND a.created_at<=v_now
                      AND (a."end" IS NULL OR a."end">v_now)
                      AND (a."start">v_now OR NOT(a.id=ANY(p_sources))))
                THEN RAISE EXCEPTION 'Incomplete current or scheduled assignment handover' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.assignment a JOIN public.assignment b
                    ON b.agency_id=a.agency_id AND b.case_id=a.case_id AND b.scope=a.scope AND b.id=ANY(p_sources)
                    WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id<>p_primary
                      AND a.role='coordinator' AND a.created_at<=v_now AND (a."end" IS NULL OR a."end">v_now)
                      AND (CASE WHEN v_temporary THEN p_end ELSE b."end" END IS NULL OR
                         a."start"<CASE WHEN v_temporary THEN p_end ELSE b."end" END))
                THEN RAISE EXCEPTION 'Overlapping coordinator authority requires reconciliation' USING ERRCODE='23514'; END IF;

                -- Only known coordinator task types are admitted. Unknown scope mapping is held.
                SELECT count(*),coalesce(jsonb_agg(jsonb_build_object('taskId',t.id,'kind',t.kind,
                    'priorOwnerId',t.owner_id,'actingCoordinatorId',p_target,'originalDueAt',t.due_at,
                    'originalDeadlineBasis',t.deadline_basis,'expectedVersion',1,'transferOwnership',NOT v_temporary,
                    'status',t.status,'serviceId',t.service_id,'knownAt',t.created_at) ORDER BY t.id),'[]'::jsonb)
                    INTO v_count,work FROM public.task t
                    WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.owner_id=p_primary
                      AND t.id=ANY(p_tasks) AND t.status='open' AND t.created_at<=v_now
                      AND t.closing_evidence_event_id IS NULL AND length(btrim(t.deadline_basis))>0
                      AND NOT EXISTS (SELECT 1 FROM public.task_close_receipt r WHERE r.agency_id=t.agency_id AND r.task_id=t.id)
                      AND (public.eisc_coverage_task_scope(t.kind))=ANY(scopes);
                IF v_count<>cardinality(p_tasks) OR (NOT v_temporary AND EXISTS (SELECT 1 FROM public.task t
                    WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.owner_id=p_primary
                      AND t.status='open' AND t.created_at<=v_now AND NOT(t.id=ANY(p_tasks))))
                THEN RAISE EXCEPTION 'Exact current scoped open tasks required' USING ERRCODE='23514'; END IF;

                result:=jsonb_build_object('id',p_id,'version',p_expected+1,'status','proposal_only',
                    'caseId',p_case,'approverId',m.actor_id,'approvalAssignmentIds',to_jsonb(approval_ids),
                    'previousPrimaryId',p_primary,'targetId',p_target,
                    'mode',p_mode,'proposedPrimaryId',CASE WHEN v_temporary THEN p_primary ELSE p_target END,
                    'recordedAt',v_now,'endsAt',p_end,'reason',btrim(p_reason),
                    'originalReferralDate',c.referral_date,'scopes',grants,'tasks',work);
                INSERT INTO public.coordinator_coverage_proposal(agency_id,id,case_id,approver_id,target_id,primary_id,
                    version,request_hash,request_json,result_json,created_at)
                VALUES(m.agency_id,p_id,p_case,m.actor_id,p_target,p_primary,p_expected+1,digest,payload,result,v_now);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination','coverage_proposal_recorded',
                    'coverage_proposal',p_id,v_now,digest,m.actor_id,v_now);
                RETURN result;
            END $function$;

            CREATE OR REPLACE FUNCTION eisc_submit_coverage_proposal(p_case text,p_id text,p_expected integer,p_primary text,p_target text,
                p_mode text,p_end timestamptz,p_sources text[],p_tasks text[],p_reason text)
            RETURNS jsonb LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT eisc_coverage_submit(eisc_coverage_operator_identity(),p_case,p_id,p_expected,p_primary,p_target,
                    p_mode,p_end,p_sources,p_tasks,p_reason);
            $$;

            CREATE FUNCTION public.eisc_coverage_inspect(m coordinator_coverage_principal, p_case text, p_id text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE
                c public."case"%ROWTYPE; prior public.coordinator_coverage_proposal%ROWTYPE;
                v_now timestamptz; v_approver_person text; result jsonb; digest text;
            BEGIN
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
            END $function$;

            CREATE OR REPLACE FUNCTION eisc_inspect_coverage_proposal(p_case text,p_id text)
            RETURNS jsonb LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT eisc_coverage_inspect(eisc_coverage_operator_identity(),p_case,p_id);
            $$;

            CREATE OR REPLACE FUNCTION public.eisc_temporary_coverage_snapshot_current(p coordinator_coverage_proposal, p_login name, p_now timestamp with time zone)
             RETURNS boolean
             LANGUAGE plpgsql
             STABLE SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE ending timestamptz:=(p.result_json->>'endsAt')::timestamptz;
            BEGIN
                IF p.result_json->>'mode'<>'temporary_coverage' OR ending IS NULL
                    OR NOT isfinite(ending) OR ending<=p_now OR p.created_at>p_now
                    OR NOT EXISTS(
                        SELECT 1 FROM user_account u
                        JOIN user_account target ON target.agency_id=u.agency_id AND target.id=p.target_id
                        JOIN user_account primary_account ON primary_account.agency_id=u.agency_id AND primary_account.id=p.primary_id
                        WHERE u.agency_id=p.agency_id AND u.id=p.approver_id
                          AND (p_login IS NULL OR EXISTS(SELECT 1 FROM coordinator_coverage_principal m
                              WHERE m.login_name=p_login AND m.agency_id=p.agency_id AND m.actor_id=p.approver_id
                                AND m.revoked_at IS NULL AND m.created_at<=p.created_at))
                          AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                          AND target.disabled_at IS NULL AND 'coordinator'=ANY(target.roles)
                          AND target.argon2_hash IS NOT NULL AND target.totp_secret IS NOT NULL
                          AND u.person_id<>target.person_id AND primary_account.person_id<>target.person_id
                          AND u.person_id<>primary_account.person_id)
                    OR NOT EXISTS(SELECT 1 FROM "case" c WHERE c.agency_id=p.agency_id AND c.id=p.case_id
                        AND c.status='open' AND c.assigned_coordinator_id=p.primary_id
                        AND c.referral_date=(p.result_json->>'originalReferralDate')::date)
                    OR (SELECT coalesce(jsonb_agg(a.id ORDER BY a.id),'[]'::jsonb) FROM assignment a
                        WHERE a.agency_id=p.agency_id AND a.case_id=p.case_id AND a.agency_user_id=p.approver_id
                        AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=p_now
                        AND a."start"<=p_now AND (a."end" IS NULL OR a."end">p_now))
                        IS DISTINCT FROM p.result_json->'approvalAssignmentIds'
                THEN RETURN false; END IF;
                -- Withhold all clinical, document and consent authority. The
                -- selected nonclinical worklist never grants ordinary event access.
                IF jsonb_array_length(p.result_json->'scopes') NOT BETWEEN 1 AND 2
                    OR jsonb_array_length(p.result_json->'tasks')<1
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                        WHERE s->>'scope' NOT IN ('events','intake') OR NOT EXISTS(
                            SELECT 1 FROM assignment a WHERE a.agency_id=p.agency_id AND a.case_id=p.case_id
                              AND a.id=s->>'priorAssignmentId' AND a.agency_user_id=p.primary_id
                              AND a.role='coordinator' AND a.scope=s->>'scope'
                              AND a."start"=(s->>'originalStartsAt')::timestamptz
                              AND a."end" IS NOT DISTINCT FROM (s->>'originalEndsAt')::timestamptz
                              AND a.created_at<=p_now AND a."start"<=p_now AND (a."end" IS NULL OR a."end">=ending)))
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                        JOIN assignment a ON a.agency_id=p.agency_id AND a.case_id=p.case_id AND a.scope=s->>'scope'
                        WHERE a.role='coordinator' AND a.agency_user_id<>p.primary_id
                          AND a."start"<ending AND (a."end" IS NULL OR a."end">p_now))
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'tasks') w
                        WHERE w->>'kind' NOT IN ('initial_contact','initial_appointment','referral_day_45','coordinator_followup')
                          OR NOT EXISTS(SELECT 1 FROM task t WHERE t.agency_id=p.agency_id AND t.case_id=p.case_id
                              AND t.id=w->>'taskId' AND t.owner_id=p.primary_id AND t.kind=w->>'kind'
                              AND t.status='open' AND t.closing_evidence_event_id IS NULL
                              AND t.due_at=(w->>'originalDueAt')::timestamptz
                              AND t.deadline_basis=w->>'originalDeadlineBasis'
                              AND t.service_id IS NOT DISTINCT FROM w->>'serviceId'
                              AND t.created_at=(w->>'knownAt')::timestamptz AND t.created_at<=p_now
                              AND NOT EXISTS(SELECT 1 FROM task_close_receipt r WHERE r.agency_id=t.agency_id AND r.task_id=t.id)))
                THEN RETURN false; END IF;
                RETURN true;
            END $function$;

            CREATE FUNCTION public.eisc_coverage_activate(m coordinator_coverage_principal, p_case text, p_id text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE p coordinator_coverage_proposal%ROWTYPE;
                g coordinator_temporary_coverage%ROWTYPE; now_at timestamptz; ending timestamptz;
                result jsonb; event_action text;
            BEGIN
                SELECT * INTO p FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id
                    AND case_id=p_case AND id=p_id AND approver_id=m.actor_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact proposal required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM "case" WHERE agency_id=m.agency_id AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=m.agency_id AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM task WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF NOT eisc_temporary_coverage_snapshot_current(p,m.login_name,now_at)
                THEN RAISE EXCEPTION 'Temporary coverage snapshot or authority no longer eligible' USING ERRCODE='23514'; END IF;
                SELECT * INTO g FROM coordinator_temporary_coverage WHERE agency_id=m.agency_id AND proposal_id=p_id;
                IF FOUND THEN
                    IF g.login_name IS DISTINCT FROM m.login_name OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                        WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id)
                    THEN RAISE EXCEPTION 'Coverage activation revoked' USING ERRCODE='42501'; END IF;
                    result:=g.result_json;
                    event_action:='temporary_coverage_replay';
                ELSE
                    IF p.version<>(SELECT max(version) FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case)
                        OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage x JOIN coordinator_coverage_proposal q
                            ON q.agency_id=x.agency_id AND q.id=x.proposal_id
                            WHERE x.agency_id=m.agency_id AND q.case_id=p_case AND x.ends_at>now_at
                            AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                                WHERE r.agency_id=x.agency_id AND r.proposal_id=x.proposal_id))
                    THEN RAISE EXCEPTION 'Stale proposal or overlapping temporary coverage' USING ERRCODE='23514'; END IF;
                    ending:=(p.result_json->>'endsAt')::timestamptz;
                    result:=jsonb_build_object('status','temporary_coverage_activated','proposalId',p.id,'caseId',p.case_id,
                        'primaryId',p.primary_id,'targetId',p.target_id,'startsAt',now_at,'endsAt',ending,
                        'originalReferralDate',p.result_json->'originalReferralDate',
                        'tasks',p.result_json->'tasks','scopes',p.result_json->'scopes','access','selected_task_metadata_only');
                    INSERT INTO coordinator_temporary_coverage VALUES(m.agency_id,p.id,m.login_name,now_at,ending,result);
                    event_action:='temporary_coverage_activated';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',event_action,
                    'temporary_coverage',p.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),m.actor_id,now_at);
                RETURN result;
            END $function$;

            CREATE OR REPLACE FUNCTION eisc_activate_temporary_coverage(p_case text,p_id text)
            RETURNS jsonb LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT eisc_coverage_activate(eisc_coverage_operator_identity(),p_case,p_id);
            $$;

            CREATE FUNCTION public.eisc_coverage_reassign(m coordinator_coverage_principal, p_case text, p_id text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE p coordinator_coverage_proposal%ROWTYPE;
                c "case"%ROWTYPE; prior coordinator_permanent_reassignment%ROWTYPE;
                now_at timestamptz; sources text[]; work text[]; result jsonb;
                grants jsonb; tasks jsonb; action_name text; changed integer;
            BEGIN
                SELECT * INTO p FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case
                    AND id=p_id AND approver_id=m.actor_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact authorized proposal required' USING ERRCODE='42501'; END IF;
                SELECT * INTO c FROM "case" WHERE agency_id=m.agency_id AND id=p_case FOR UPDATE;
                PERFORM 1 FROM user_account WHERE agency_id=m.agency_id AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=m.agency_id AND case_id=p_case FOR UPDATE;
                PERFORM 1 FROM task WHERE agency_id=m.agency_id AND case_id=p_case FOR UPDATE;
                now_at:=clock_timestamp();
                IF m.created_at>p.created_at OR NOT EXISTS(SELECT 1 FROM user_account u
                    WHERE u.agency_id=m.agency_id AND u.id=m.actor_id AND u.disabled_at IS NULL
                    AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                    OR (SELECT coalesce(jsonb_agg(a.id ORDER BY a.id),'[]'::jsonb) FROM assignment a
                        WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=m.actor_id
                        AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=now_at
                        AND a."start"<=now_at AND (a."end" IS NULL OR a."end">now_at))
                        IS DISTINCT FROM p.result_json->'approvalAssignmentIds'
                THEN RAISE EXCEPTION 'Current original supervisory authority required' USING ERRCODE='42501'; END IF;
                SELECT * INTO prior FROM coordinator_permanent_reassignment WHERE agency_id=m.agency_id AND proposal_id=p_id;
                IF FOUND THEN
                    IF prior.login_name IS DISTINCT FROM m.login_name THEN RAISE EXCEPTION 'Exact original login required' USING ERRCODE='42501'; END IF;
                    result:=prior.result_json;
                    action_name:='permanent_reassignment_replay';
                ELSE
                    IF p.result_json->>'mode'<>'permanent_reassignment' OR p.created_at>now_at
                        OR c.status<>'open' OR c.assigned_coordinator_id IS DISTINCT FROM p.primary_id
                        OR c.referral_date IS DISTINCT FROM (p.result_json->>'originalReferralDate')::date
                        OR p.version<>(SELECT max(version) FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case)
                        OR NOT EXISTS(SELECT 1 FROM user_account u
                            JOIN user_account previous_account ON previous_account.agency_id=u.agency_id AND previous_account.id=p.primary_id
                            JOIN user_account supervisor ON supervisor.agency_id=u.agency_id AND supervisor.id=m.actor_id
                            WHERE u.agency_id=m.agency_id AND u.id=p.target_id AND u.disabled_at IS NULL
                            AND 'coordinator'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                            AND u.person_id<>previous_account.person_id AND u.person_id<>supervisor.person_id
                            AND previous_account.person_id<>supervisor.person_id)
                    THEN RAISE EXCEPTION 'Current exact permanent snapshot required' USING ERRCODE='23514'; END IF;
                    SELECT array_agg(s->>'priorAssignmentId' ORDER BY s->>'priorAssignmentId') INTO sources
                        FROM jsonb_array_elements(p.result_json->'scopes') s;
                    SELECT coalesce(array_agg(w->>'taskId' ORDER BY w->>'taskId'),ARRAY[]::text[]) INTO work
                        FROM jsonb_array_elements(p.result_json->'tasks') w;
                    IF sources IS NULL OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s WHERE s->>'scope'='events')
                        OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                            WHERE s->>'scope' NOT IN ('events','intake','evaluation','staffing','plans','consents','transition','review')
                            OR NOT EXISTS(SELECT 1 FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                                AND a.id=s->>'priorAssignmentId' AND a.agency_user_id=p.primary_id AND a.role='coordinator'
                                AND a.scope=s->>'scope' AND a."start"=(s->>'originalStartsAt')::timestamptz
                                AND a."end" IS NOT DISTINCT FROM (s->>'originalEndsAt')::timestamptz
                                AND a.created_at<=now_at AND a."start"<=now_at AND (a."end" IS NULL OR a."end">now_at)))
                        OR EXISTS(SELECT 1 FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                            AND a.role='coordinator' AND a.agency_user_id=p.primary_id AND (a."end" IS NULL OR a."end">now_at)
                            AND (a."start">now_at OR a.created_at>now_at OR NOT(a.id=ANY(sources))))
                        OR EXISTS(SELECT 1 FROM assignment a JOIN assignment b ON b.agency_id=a.agency_id AND b.case_id=a.case_id
                            AND b.id=ANY(sources) AND b.scope=a.scope
                            WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.role='coordinator' AND a.agency_user_id<>p.primary_id
                            AND (a."end" IS NULL OR a."end">now_at) AND (b."end" IS NULL OR a."start"<b."end"))
                        OR EXISTS(SELECT 1 FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.owner_id=p.primary_id
                            AND t.status='open' AND (t.created_at>now_at OR NOT(t.id=ANY(work))))
                        OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'tasks') w
                            WHERE NOT EXISTS(SELECT 1 FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case
                                AND t.id=w->>'taskId' AND t.owner_id=p.primary_id AND t.status='open'
                                AND t.closing_evidence_event_id IS NULL AND t.kind=w->>'kind'
                                AND t.due_at=(w->>'originalDueAt')::timestamptz AND t.deadline_basis=w->>'originalDeadlineBasis'
                                AND t.service_id IS NOT DISTINCT FROM w->>'serviceId' AND t.created_at=(w->>'knownAt')::timestamptz
                                AND t.created_at<=now_at AND NOT EXISTS(SELECT 1 FROM task_close_receipt r WHERE r.agency_id=t.agency_id AND r.task_id=t.id)
                                AND EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s WHERE s->>'scope'=
                                    public.eisc_coverage_task_scope(t.kind))))
                    THEN RAISE EXCEPTION 'Assignment or task snapshot changed' USING ERRCODE='23514'; END IF;
                    -- No silent abandonment of active delegated work, unresolved browser outcomes
                    -- or historical primary-specific reporting/review rights.
                    IF EXISTS(SELECT 1 FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                        ON q.agency_id=g.agency_id AND q.id=g.proposal_id WHERE g.agency_id=m.agency_id AND q.case_id=p_case
                        AND g.ends_at>now_at AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                            WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id))
                        OR EXISTS(SELECT 1 FROM coordinator_delegated_work d WHERE d.agency_id=m.agency_id AND d.case_id=p_case)
                        OR EXISTS(SELECT 1 FROM referral_exception_report r WHERE r.agency_id=m.agency_id AND r.case_id=p_case)
                        OR EXISTS(SELECT 1 FROM browser_mutation_pending b WHERE b.agency_id=m.agency_id
                            AND b.actor_id IN(p.primary_id,p.target_id))
                    THEN RAISE EXCEPTION 'Outstanding or primary-specific evidence requires handover reconciliation' USING ERRCODE='23514'; END IF;

                    SELECT coalesce(jsonb_agg(jsonb_build_object('before',to_jsonb(a),
                        'ended',to_jsonb(a)||jsonb_build_object('end',now_at),
                        'successorId','reassign-'||p.id||'-'||a.scope) ORDER BY a.id),'[]'::jsonb) INTO grants
                        FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.id=ANY(sources);
                    SELECT coalesce(jsonb_agg(jsonb_build_object('before',to_jsonb(t),
                        'after',to_jsonb(t)||jsonb_build_object('owner_id',p.target_id)) ORDER BY t.id),'[]'::jsonb) INTO tasks
                        FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=ANY(work);
                    result:=jsonb_build_object('status','permanent_reassignment_activated','proposalId',p.id,'caseId',p.case_id,
                        'previousPrimaryId',p.primary_id,'targetId',p.target_id,'activatedAt',now_at,
                        'originalReferralDate',p.result_json->'originalReferralDate','assignments',grants,'tasks',tasks,
                        'authority','existing_scopes_only','closureAuthority','unchanged');
                    INSERT INTO coordinator_permanent_reassignment VALUES(m.agency_id,p.id,p_case,m.login_name,
                        p.primary_id,p.target_id,now_at,txid_current(),result);
                    UPDATE assignment SET "end"=now_at WHERE agency_id=m.agency_id AND case_id=p_case AND id=ANY(sources);
                    GET DIAGNOSTICS changed=ROW_COUNT;
                    IF changed<>cardinality(sources) THEN RAISE EXCEPTION 'Assignment change mismatch'; END IF;
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start","end",approver_id,created_by,created_at)
                    SELECT m.agency_id,'reassign-'||p.id||'-'||(s->>'scope'),p_case,p.target_id,'coordinator',s->>'scope',
                        now_at,(s->>'originalEndsAt')::timestamptz,m.actor_id,m.actor_id,now_at
                        FROM jsonb_array_elements(p.result_json->'scopes') s;
                    UPDATE task SET owner_id=p.target_id WHERE agency_id=m.agency_id AND case_id=p_case AND id=ANY(work);
                    GET DIAGNOSTICS changed=ROW_COUNT;
                    IF changed<>cardinality(work) THEN RAISE EXCEPTION 'Task change mismatch'; END IF;
                    UPDATE "case" SET assigned_coordinator_id=p.target_id WHERE agency_id=m.agency_id AND id=p_case;
                    action_name:='permanent_reassignment_activated';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',action_name,
                    'permanent_reassignment',p.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),m.actor_id,now_at);
                RETURN result;
            END $function$;

            CREATE OR REPLACE FUNCTION eisc_activate_permanent_reassignment(p_case text,p_id text)
            RETURNS jsonb LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT eisc_coverage_reassign(eisc_coverage_operator_identity(),p_case,p_id);
            $$;

            CREATE OR REPLACE FUNCTION public.eisc_guard_task_closure()
             RETURNS trigger
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public'
            AS $function$
            BEGIN
                -- Only the exact owner-only transition described by an immutable
                -- receipt inserted in this transaction by the restricted definer.
                IF OLD.owner_id IS DISTINCT FROM NEW.owner_id THEN
                    IF current_user=session_user
                        OR NOT (pg_has_role(session_user,'eisc_coverage_operator','MEMBER') OR pg_has_role(session_user,'eisc_runtime','MEMBER'))
                        OR OLD.status<>'open' OR OLD.closing_evidence_event_id IS NOT NULL
                        OR (to_jsonb(OLD)-'owner_id') IS DISTINCT FROM (to_jsonb(NEW)-'owner_id')
                        OR NOT EXISTS(SELECT 1 FROM coordinator_permanent_reassignment r
                            WHERE r.agency_id=OLD.agency_id AND r.case_id=OLD.case_id
                            AND r.login_name IS NOT DISTINCT FROM CASE
                                WHEN pg_has_role(session_user,'eisc_coverage_operator','MEMBER') THEN session_user END AND r.transaction_id=txid_current()
                            AND r.previous_primary_id=OLD.owner_id AND r.target_id=NEW.owner_id
                            AND EXISTS(SELECT 1 FROM jsonb_array_elements(r.result_json->'tasks') w
                                WHERE w->'before'=to_jsonb(OLD) AND w->'after'=to_jsonb(NEW)))
                    THEN RAISE EXCEPTION 'Exact reassignment receipt required' USING ERRCODE='23514'; END IF;
                    RETURN NEW;
                END IF;
                IF OLD.kind NOT IN (
                       'coordinator_followup',
                       'confirm_first_visit',
                       'obtain_signed_health_evidence',
                       'initial_contact','initial_appointment','mde_packet','referral_day_45')
                   OR OLD.status <> 'open'
                   OR OLD.closing_evidence_event_id IS NOT NULL
                   OR NEW.status <> 'closed'
                   OR NEW.closing_evidence_event_id IS NULL
                   OR (
                       to_jsonb(OLD) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   ) IS DISTINCT FROM (
                       to_jsonb(NEW) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   )
                THEN
                    RAISE EXCEPTION
                        'Invalid task closure transition'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM task_close_receipt r
                    LEFT JOIN case_stage_evidence e
                      ON e.agency_id = r.agency_id
                     AND e.id = r.stage_evidence_id
                    LEFT JOIN event v
                      ON v.agency_id = r.agency_id
                     AND v.case_id = r.case_id
                     AND v.id = r.event_id
                    WHERE r.agency_id = OLD.agency_id
                      AND r.case_id = OLD.case_id
                      AND r.task_id = OLD.id
                      AND r.actor_id = OLD.owner_id
                      AND r.event_id =
                          NEW.closing_evidence_event_id
                      AND (
                          (
                              OLD.kind = 'coordinator_followup'
                              AND r.stage_evidence_id IS NULL
                          )
                          OR (
                              OLD.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                              AND r.stage_evidence_id = eisc_intake_completion_review(
                                  OLD.id,r.event_id,r.actor_id)
                          )
                          OR (
                              e.case_id = OLD.case_id
                              AND e.event_id = r.event_id
                              AND e.blob_id = v.source_blob_id
                              AND (
                                  (
                                      OLD.kind =
                                          'confirm_first_visit'
                                      AND e.kind =
                                          'verified_first_visit'
                                      AND e.service_id =
                                          OLD.service_id
                                      AND v.kind = 'first_visit'
                                  )
                                  OR (
                                      OLD.kind =
                                          'obtain_signed_health_evidence'
                                      AND e.kind =
                                          'signed_health_evidence'
                                      AND e.service_id IS NULL
                                      AND v.kind =
                                          'signed_health_evidence_received'
                                  )
                              )
                          )
                      )
                )
                THEN
                    RAISE EXCEPTION
                        'Exact task closure evidence required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $function$;

            CREATE FUNCTION eisc_supervision_audit(m coordinator_coverage_principal,p_action text,p_kind text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',p_action,p_kind,p_target,
                    clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),m.actor_id,clock_timestamp());
            $$;

            -- What the supervisor needs to decide. No names, notes, documents or consents.
            CREATE FUNCTION eisc_supervision_case(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal:=eisc_coverage_browser_identity(p_actor);
                plan jsonb; prim text; now_at timestamptz; targets jsonb; active jsonb; holds text[];
            BEGIN
                -- Checks the supervisor, the case assignment and that the case is open.
                plan:=eisc_coverage_inspect(m,p_case,NULL);
                prim:=plan->>'primaryId';
                now_at:=clock_timestamp();
                SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb) INTO targets
                    FROM user_account u WHERE u.agency_id=m.agency_id AND u.disabled_at IS NULL
                      AND 'coordinator'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                      AND NOT EXISTS(SELECT 1 FROM user_account other WHERE other.agency_id=u.agency_id
                          AND other.id IN(prim,m.actor_id) AND other.person_id=u.person_id);
                SELECT jsonb_build_object('proposalId',g.proposal_id,'targetId',q.target_id,'startsAt',g.starts_at,
                        'endsAt',g.ends_at,'taskIds',(SELECT jsonb_agg(w->'taskId') FROM jsonb_array_elements(q.result_json->'tasks') w),
                        'usable',eisc_temporary_coverage_snapshot_current(q,g.login_name,now_at)) INTO active
                    FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                      ON q.agency_id=g.agency_id AND q.id=g.proposal_id
                    WHERE g.agency_id=m.agency_id AND q.case_id=p_case AND g.ends_at>now_at
                      AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                          WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id);
                -- Why a permanent change is refused now. The activation checks these again.
                holds:=array_remove(ARRAY[
                    CASE WHEN prim IS NULL THEN 'no_primary_coordinator' END,
                    CASE WHEN EXISTS(SELECT 1 FROM user_account a JOIN user_account b ON b.agency_id=a.agency_id
                        AND b.person_id=a.person_id WHERE a.agency_id=m.agency_id AND a.id=m.actor_id AND b.id=prim)
                        THEN 'supervisor_is_primary' END,
                    CASE WHEN active IS NOT NULL THEN 'temporary_coverage_active' END,
                    CASE WHEN EXISTS(SELECT 1 FROM coordinator_delegated_work d
                        WHERE d.agency_id=m.agency_id AND d.case_id=p_case) THEN 'delegated_reports_exist' END,
                    CASE WHEN EXISTS(SELECT 1 FROM referral_exception_report r
                        WHERE r.agency_id=m.agency_id AND r.case_id=p_case) THEN 'referral_exception_exists' END,
                    CASE WHEN EXISTS(SELECT 1 FROM browser_mutation_pending b
                        WHERE b.agency_id=m.agency_id AND b.actor_id=prim) THEN 'primary_submission_pending' END],NULL);
                RETURN plan||jsonb_build_object('knownAt',now_at,'targets',targets,'activeCoverage',active,
                    'reassignmentHolds',to_jsonb(holds),
                    'reportsAwaitingPrimary',(SELECT count(*) FROM coordinator_delegated_work d
                        WHERE d.agency_id=m.agency_id AND d.case_id=p_case AND NOT EXISTS(
                            SELECT 1 FROM coordinator_delegated_work_handoff h
                            WHERE h.agency_id=d.agency_id AND h.report_id=d.id)),
                    'history',(SELECT coalesce(jsonb_agg(h.item ORDER BY h.at DESC),'[]'::jsonb) FROM (
                        SELECT g.starts_at AS at,jsonb_build_object('kind','temporary_coverage','id',g.proposal_id,
                            'previousPrimaryId',q.primary_id,'targetId',q.target_id,'approverId',q.approver_id,'at',g.starts_at,
                            'endsAt',g.ends_at,'endedAt',r.revoked_at,'endReason',r.reason,'reason',q.result_json->>'reason') AS item
                        FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                          ON q.agency_id=g.agency_id AND q.id=g.proposal_id
                        LEFT JOIN coordinator_temporary_coverage_revocation r
                          ON r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id
                        WHERE g.agency_id=m.agency_id AND q.case_id=p_case
                        UNION ALL
                        SELECT x.activated_at,jsonb_build_object('kind','permanent_reassignment','id',x.proposal_id,
                            'previousPrimaryId',x.previous_primary_id,'targetId',x.target_id,'approverId',q.approver_id,
                            'at',x.activated_at,'endsAt',NULL,'endedAt',NULL,'endReason',NULL,'reason',q.result_json->>'reason')
                        FROM coordinator_permanent_reassignment x JOIN coordinator_coverage_proposal q
                          ON q.agency_id=x.agency_id AND q.id=x.proposal_id
                        WHERE x.agency_id=m.agency_id AND x.case_id=p_case) h));
            END $$;

            -- Records the decision and applies it in one transaction. The supervisor names
            -- the coordinator, version and tasks that were on screen, so a case that has
            -- changed since then is refused. An exact retry returns the original receipt.
            CREATE FUNCTION eisc_supervision_assign(p_actor text,p_case text,p_id text,p_expected integer,p_mode text,
                p_primary text,p_target text,p_end timestamptz,p_tasks text[],p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal:=eisc_coverage_browser_identity(p_actor);
                sources text[]; receipt jsonb;
            BEGIN
                SELECT ARRAY(SELECT jsonb_array_elements_text(p.request_json->'sourceAssignmentIds')) INTO sources
                    FROM coordinator_coverage_proposal p WHERE p.agency_id=m.agency_id AND p.id=p_id;
                IF NOT FOUND THEN
                    -- A permanent change moves every current assignment. Coverage names
                    -- only those that the selected tasks need.
                    SELECT array_agg(a.id ORDER BY a.id) INTO sources FROM assignment a
                        WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=p_primary AND a.role='coordinator'
                          AND a.created_at<=clock_timestamp() AND a."start"<=clock_timestamp()
                          AND (a."end" IS NULL OR a."end">clock_timestamp())
                          AND (p_mode='permanent_reassignment' OR a.scope='events' OR a.scope IN(
                              SELECT eisc_coverage_task_scope(t.kind) FROM task t
                              WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=ANY(p_tasks)));
                END IF;
                PERFORM eisc_coverage_submit(m,p_case,p_id,p_expected,p_primary,p_target,p_mode,p_end,
                    coalesce(sources,ARRAY[]::text[]),p_tasks,p_reason);
                IF p_mode='permanent_reassignment' THEN RETURN eisc_coverage_reassign(m,p_case,p_id); END IF;
                -- The receipt is history. The covering coordinator's access is checked
                -- separately each time it is used, so a retry may still be answered.
                SELECT g.result_json INTO receipt FROM coordinator_temporary_coverage g
                    WHERE g.agency_id=m.agency_id AND g.proposal_id=p_id AND g.login_name IS NULL;
                RETURN coalesce(receipt,eisc_coverage_activate(m,p_case,p_id));
            END $$;

            -- Any supervisor assigned to the case may end its coverage early.
            CREATE FUNCTION eisc_supervision_end_coverage(p_actor text,p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal:=eisc_coverage_browser_identity(p_actor); result jsonb; added integer;
            BEGIN
                PERFORM eisc_coverage_inspect(m,p_case,NULL);
                PERFORM 1 FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                    ON q.agency_id=g.agency_id AND q.id=g.proposal_id
                    WHERE g.agency_id=m.agency_id AND g.proposal_id=p_id AND q.case_id=p_case;
                IF NOT FOUND THEN RAISE EXCEPTION 'Coverage unavailable' USING ERRCODE='42501'; END IF;
                INSERT INTO coordinator_temporary_coverage_revocation(agency_id,proposal_id,revoked_at,reason)
                    SELECT g.agency_id,g.proposal_id,clock_timestamp(),'ended_by_supervisor' FROM coordinator_temporary_coverage g
                    WHERE g.agency_id=m.agency_id AND g.proposal_id=p_id AND g.ends_at>clock_timestamp()
                    ON CONFLICT DO NOTHING;
                GET DIAGNOSTICS added=ROW_COUNT;
                SELECT jsonb_build_object('status','temporary_coverage_ended','caseId',p_case,'proposalId',g.proposal_id,
                    'endedAt',coalesce(r.revoked_at,g.ends_at)) INTO result
                    FROM coordinator_temporary_coverage g LEFT JOIN coordinator_temporary_coverage_revocation r
                      ON r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id
                    WHERE g.agency_id=m.agency_id AND g.proposal_id=p_id;
                PERFORM eisc_supervision_audit(m,CASE WHEN added=1 THEN 'temporary_coverage_ended'
                    ELSE 'temporary_coverage_end_replay' END,'temporary_coverage',p_id,result);
                RETURN result;
            END $$;

            -- The covering coordinator's own current coverage, so that the handoff does not
            -- depend on being told a case ID. Opening one checks it again.
            CREATE FUNCTION eisc_my_temporary_coverage(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal:=eisc_coverage_browser_identity(p_actor);
                now_at timestamptz:=clock_timestamp(); result jsonb;
            BEGIN
                SELECT coalesce(jsonb_agg(jsonb_build_object('caseId',q.case_id,'endsAt',g.ends_at,
                        'taskCount',jsonb_array_length(q.result_json->'tasks'),
                        'nextDueAt',(SELECT min((w->>'originalDueAt')::timestamptz) FROM jsonb_array_elements(q.result_json->'tasks') w))
                        ORDER BY g.ends_at,q.case_id),'[]'::jsonb) INTO result
                    FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                      ON q.agency_id=g.agency_id AND q.id=g.proposal_id
                    WHERE g.agency_id=m.agency_id AND q.target_id=p_actor AND g.starts_at<=now_at AND g.ends_at>now_at
                      AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                          WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id)
                      AND eisc_temporary_coverage_snapshot_current(q,g.login_name,now_at);
                PERFORM eisc_supervision_audit(m,'temporary_coverage_list_read','agency',m.agency_id,result);
                RETURN jsonb_build_object('coverage',result);
            END $$;

            REVOKE ALL ON FUNCTION eisc_coverage_task_scope(text),eisc_coverage_operator_identity(),eisc_coverage_browser_identity(text),
                eisc_coverage_submit(coordinator_coverage_principal,text,text,integer,text,text,text,timestamptz,text[],text[],text),
                eisc_coverage_inspect(coordinator_coverage_principal,text,text),
                eisc_coverage_activate(coordinator_coverage_principal,text,text),
                eisc_coverage_reassign(coordinator_coverage_principal,text,text),
                eisc_supervision_audit(coordinator_coverage_principal,text,text,text,jsonb),
                eisc_supervision_case(text,text),eisc_supervision_end_coverage(text,text,text),eisc_my_temporary_coverage(text),
                eisc_supervision_assign(text,text,text,integer,text,text,text,timestamptz,text[],text) FROM PUBLIC;

            CREATE OR REPLACE FUNCTION public.eisc_case_access_view(p_agency text, p_case text, p_now timestamp with time zone)
             RETURNS jsonb
             LANGUAGE sql
             STABLE
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
                SELECT jsonb_build_object('caseId',c.id,'status',c.status,'coordinatorId',c.assigned_coordinator_id,
                    'assignments',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',a.id,'accountId',a.agency_user_id,
                            'scope',a.scope,'startedAt',a."start",'endsAt',a."end",'approverId',a.approver_id)
                            ORDER BY a.scope,a."start",a.id),'[]'::jsonb)
                        FROM public.assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                          AND (a.role,a.scope) IN (('coordinator','transition'),('coordinator','staffing'),
                              ('supervisor','documents_review'),('supervisor','coordination_assignment'))
                          AND a."start"<=p_now AND (a."end" IS NULL OR a."end">p_now)),
                    'reviewers',(SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u
                        JOIN public.user_account owner ON owner.agency_id=u.agency_id AND owner.id=c.assigned_coordinator_id
                        WHERE u.agency_id=c.agency_id AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.person_id<>owner.person_id
                          AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=c.agency_id
                            AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role='coordinator'
                            AND (x."end" IS NULL OR x."end">p_now))))
                FROM public."case" c WHERE c.agency_id=p_agency AND c.id=p_case;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_case_access_grant(p_actor text, p_case text, p_id text, p_scope text, p_account text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; v_role text;
                c public."case"%ROWTYPE; retained public.assignment%ROWTYPE; assignment_key text;
            BEGIN
                v_role:=CASE WHEN p_scope IN ('transition','staffing') THEN 'coordinator'
                    WHEN p_scope IN ('documents_review','coordination_assignment') THEN 'supervisor' END;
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

                IF c.status<>'open' THEN RAISE EXCEPTION 'Open case required' USING ERRCODE='23514'; END IF;
                -- Nobody approves their own access, and a coordinator cannot choose their own reviewer.
                IF EXISTS (SELECT 1 FROM public.user_account issuer JOIN public.user_account other
                    ON other.agency_id=issuer.agency_id AND other.person_id=issuer.person_id
                    WHERE issuer.agency_id=a AND issuer.id=p_actor AND other.id IN (p_account,c.assigned_coordinator_id))
                THEN RAISE EXCEPTION 'Independent administrator required' USING ERRCODE='42501'; END IF;
                IF v_role='supervisor' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'reviewers' ? p_account,false)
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

            CREATE OR REPLACE FUNCTION public.eisc_case_access_end(p_actor text, p_case text, p_assignment text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; x public.assignment%ROWTYPE;
            BEGIN
                SELECT * INTO x FROM public.assignment WHERE agency_id=a AND case_id=p_case AND id=p_assignment
                    AND (role,scope) IN (('coordinator','transition'),('coordinator','staffing'),
                        ('supervisor','documents_review'),('supervisor','coordination_assignment')) FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case assignment unavailable' USING ERRCODE='42501'; END IF;
                v_now:=clock_timestamp();
                IF x."start">v_now THEN RAISE EXCEPTION 'Current assignment required' USING ERRCODE='23514'; END IF;
                IF x."end" IS NULL OR x."end">v_now THEN
                    UPDATE public.assignment SET "end"=v_now WHERE agency_id=a AND id=x.id;
                    PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_ended',x.id,
                        jsonb_build_object('case',p_case,'account',x.agency_user_id,'role',x.role,'scope',x.scope));
                END IF;
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $function$;

            -- A first-visit task belongs to one service, so a case can hold several.
            ALTER TABLE stage_task_request ADD COLUMN service_id text NULL,
                ADD FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                DROP CONSTRAINT stage_task_request_agency_id_case_id_operation_key,
                DROP CONSTRAINT stage_task_request_operation_check,
                ADD CONSTRAINT stage_task_request_operation_check CHECK(
                    CASE WHEN service_id IS NULL THEN operation IN ('start_referral_clock','assign_health_followup')
                        ELSE operation='open_first_visit_task' END);
            CREATE UNIQUE INDEX stage_task_request_once
                ON stage_task_request(agency_id,case_id,operation,coalesce(service_id,''));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Coverage and reassignment history must be retained.");
}
