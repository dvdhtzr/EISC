using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215220000_CoordinatorCoverageProposal")]
public sealed class CoordinatorCoverageProposal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE coordinator_coverage_principal (
                login_name name PRIMARY KEY,
                agency_id text NOT NULL,
                actor_id text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                revoked_at timestamptz NULL CHECK(revoked_at IS NULL OR revoked_at>=created_at),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id)
            );
            CREATE UNIQUE INDEX coordinator_coverage_active_principal
                ON coordinator_coverage_principal(agency_id,actor_id) WHERE revoked_at IS NULL;

            CREATE FUNCTION eisc_guard_coverage_principal()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF OLD.revoked_at IS NOT NULL OR NEW.revoked_at IS NULL
                    OR (to_jsonb(OLD)-'revoked_at') IS DISTINCT FROM (to_jsonb(NEW)-'revoked_at')
                THEN RAISE EXCEPTION 'Coverage operator binding can only be revoked' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER coverage_principal_revoke_only BEFORE UPDATE ON coordinator_coverage_principal
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_coverage_principal();
            CREATE TRIGGER history_no_delete BEFORE DELETE ON coordinator_coverage_principal
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON coordinator_coverage_principal
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_invalidate_coverage_principal()
            RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF ROW(OLD.disabled_at,OLD.roles,OLD.argon2_hash,OLD.totp_secret,OLD.username,OLD.person_id)
                    IS DISTINCT FROM ROW(NEW.disabled_at,NEW.roles,NEW.argon2_hash,NEW.totp_secret,NEW.username,NEW.person_id)
                THEN
                    UPDATE public.coordinator_coverage_principal SET revoked_at=clock_timestamp()
                    WHERE agency_id=OLD.agency_id AND actor_id=OLD.id AND revoked_at IS NULL;
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER coverage_principal_invalidation AFTER UPDATE ON user_account
                FOR EACH ROW EXECUTE FUNCTION eisc_invalidate_coverage_principal();

            CREATE TABLE coordinator_coverage_proposal (
                agency_id text NOT NULL, id text NOT NULL CHECK(id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL, approver_id text NOT NULL, target_id text NOT NULL,
                primary_id text NOT NULL, version integer NOT NULL CHECK(version>0),
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                request_json jsonb NOT NULL CHECK(jsonb_typeof(request_json)='object'),
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id), UNIQUE(agency_id,case_id,version),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,approver_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,target_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,primary_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE coordinator_coverage_proposal ENABLE ROW LEVEL SECURITY;
            ALTER TABLE coordinator_coverage_proposal FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON coordinator_coverage_proposal
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON coordinator_coverage_proposal
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON coordinator_coverage_proposal
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            -- Not an assignment operation. The database derives the snapshot from live facts;
            -- the caller cannot supply a role, deadline, task status, historical clock or plan.
            CREATE FUNCTION eisc_submit_coverage_proposal(
                p_case text,p_id text,p_expected integer,p_primary text,p_target text,
                p_mode text,p_end timestamptz,p_sources text[],p_tasks text[],p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.coordinator_coverage_principal%ROWTYPE;
                c public."case"%ROWTYPE; prior public.coordinator_coverage_proposal%ROWTYPE;
                v_now timestamptz; payload jsonb; digest text; result jsonb;
                scopes text[]; grants jsonb; work jsonb; approval_ids text[]; v_count integer;
                v_temporary boolean; v_approver_person text; v_target_person text; v_primary_person text;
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
                      AND (CASE WHEN t.kind IN ('initial_contact','initial_appointment','referral_day_45','mde_packet') THEN 'intake'
                                WHEN t.kind='obtain_signed_health_evidence' THEN 'evaluation'
                                WHEN t.kind='coordinator_followup' THEN 'events' ELSE NULL END)=ANY(scopes);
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
            END $$;

            REVOKE ALL ON coordinator_coverage_principal,coordinator_coverage_proposal FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_guard_coverage_principal(),eisc_invalidate_coverage_principal(),
                eisc_submit_coverage_proposal(text,text,integer,text,text,text,timestamptz,text[],text[],text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Coverage proposal history and operator revocations must be retained.");
}
