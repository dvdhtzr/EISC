using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Claim steps (design page 14). An evaluation claim or a visit claim with nothing holding it is approved by a
// supervisor with the billing review of the case, who did not open it and did not record its visit. The approval
// fixes the amount and what it was worked out from. The biller of the case releases it only while the records still
// give the same amount, and then records the submission made outside EISC, with its day and claim reference. A
// claim released cannot be withdrawn. If the records change after an approval, the claim waits for a new approval.
// Both the biller and the supervisor see the claims of their cases in their queues. EISC sends nothing.
[DbContext(typeof(EiscDbContext))]
[Migration("20270130100000_ClaimSteps")]
public sealed class ClaimSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE claim_step(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                claim_kind text NOT NULL CHECK (claim_kind IN ('evaluation','visit')),
                claim_id text NOT NULL,
                step text NOT NULL CHECK (step IN ('approval','release','submission')),
                amount numeric(18,2) CHECK (amount>=0),
                facts jsonb,
                submitted_on date,
                reference text CHECK (reference ~ '^[A-Za-z0-9-]{3,40}$'),
                note text CHECK (length(note) BETWEEN 3 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                CHECK ((step='approval')=(amount IS NOT NULL) AND (step='approval')=(facts IS NOT NULL)),
                CHECK ((step='submission')=(submitted_on IS NOT NULL) AND (step='submission')=(reference IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            -- A claim is released once and submitted once. A claim reference names one claim.
            CREATE UNIQUE INDEX claim_step_once ON claim_step(agency_id,claim_kind,claim_id,step) WHERE step IN ('release','submission');
            CREATE UNIQUE INDEX claim_step_reference ON claim_step(agency_id,reference) WHERE step='submission';
            CREATE INDEX claim_step_claim ON claim_step(agency_id,claim_kind,claim_id,created_at);

            ALTER TABLE claim_step ENABLE ROW LEVEL SECURITY;
            ALTER TABLE claim_step FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON claim_step USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON claim_step
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON claim_step
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON claim_step FROM PUBLIC;

            -- A supervisor with a current billing review of the case.
            CREATE FUNCTION eisc_claim_review_access(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date)
            LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp();
            BEGIN
                SELECT c.status='open',(v_now AT TIME ZONE g.iana_tz)::date INTO is_open,today
                FROM public.user_account u
                JOIN public.assignment x ON x.agency_id=u.agency_id AND x.agency_user_id=u.id AND x.case_id=p_case
                JOIN public."case" c ON c.agency_id=x.agency_id AND c.id=x.case_id
                JOIN public.agency g ON g.id=c.agency_id
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'supervisor'=ANY(u.roles)
                  AND x.role='supervisor' AND x.scope='billing_review' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)
                LIMIT 1;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current billing review access required' USING ERRCODE='42501'; END IF;
            END $$;

            -- The biller of the case, or else its billing supervisor, reads the claims page.
            CREATE FUNCTION eisc_claim_viewer(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date,OUT acting_as text)
            LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                BEGIN
                    SELECT x.is_open,x.today INTO is_open,today FROM public.eisc_claim_access(p_agency,p_actor,p_case) x;
                    acting_as:='biller';
                EXCEPTION WHEN insufficient_privilege THEN
                    SELECT x.is_open,x.today INTO is_open,today FROM public.eisc_claim_review_access(p_agency,p_actor,p_case) x;
                    acting_as:='supervisor';
                END;
            END $$;

            -- The facts of one claim as the records give them now.
            CREATE FUNCTION eisc_claim_current_facts(p_agency text,p_case text,p_kind text,p_claim text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE p_kind
                    WHEN 'evaluation' THEN (SELECT public.eisc_evaluation_claim_facts(p_agency,p_case,k.evaluation,k.request_id,k.evaluator_id)
                        FROM public.evaluation_claim k WHERE k.agency_id=p_agency AND k.case_id=p_case AND k.id=p_claim)
                    WHEN 'visit' THEN (SELECT public.eisc_visit_claim_facts(p_agency,p_case,k.visit_id,k.id)
                        FROM public.visit_claim k WHERE k.agency_id=p_agency AND k.case_id=p_case AND k.id=p_claim) END;
            $$;

            -- What an approval holds the claim to: the amount and what it was worked out from.
            CREATE FUNCTION eisc_claim_fingerprint(p_facts jsonb)
            RETURNS jsonb LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT jsonb_build_object('amount',p_facts->'amount','rate',p_facts->'rate','modifier',p_facts->'modifier',
                    'serviceOn',p_facts->'serviceOn');
            $$;

            -- Nothing holds a claim when it has an amount and no hold.
            CREATE FUNCTION eisc_claim_is_clear(p_facts jsonb)
            RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT coalesce(p_facts->>'amount','')<>'' AND jsonb_typeof(p_facts->'holds')='array'
                    AND jsonb_array_length(p_facts->'holds')=0;
            $$;

            -- Where a claim stands and who acts next.
            CREATE FUNCTION eisc_claim_progress(p_agency text,p_case text,p_kind text,p_claim text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE v_facts jsonb:=public.eisc_claim_current_facts(p_agency,p_case,p_kind,p_claim);
                v_approval public.claim_step%ROWTYPE; v_release public.claim_step%ROWTYPE; v_submission public.claim_step%ROWTYPE;
                v_withdrawn boolean; v_changed boolean; v_state text; v_next text; v_who text;
            BEGIN
                SELECT * INTO v_approval FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='approval' ORDER BY s.created_at DESC,s.id DESC LIMIT 1;
                SELECT * INTO v_release FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='release';
                SELECT * INTO v_submission FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='submission';
                v_withdrawn:=CASE p_kind
                    WHEN 'evaluation' THEN EXISTS (SELECT 1 FROM public.evaluation_claim_void w WHERE w.agency_id=p_agency AND w.claim_id=p_claim)
                    ELSE EXISTS (SELECT 1 FROM public.visit_claim_void w WHERE w.agency_id=p_agency AND w.claim_id=p_claim) END;
                v_changed:=v_approval.id IS NOT NULL AND (NOT public.eisc_claim_is_clear(v_facts)
                    OR public.eisc_claim_fingerprint(v_facts)<>public.eisc_claim_fingerprint(v_approval.facts));
                IF v_withdrawn THEN v_state:='withdrawn'; v_next:='none';
                ELSIF v_submission.id IS NOT NULL THEN v_state:='submitted'; v_next:='none';
                ELSIF v_release.id IS NOT NULL THEN v_state:='released'; v_next:='submit'; v_who:='biller';
                ELSIF v_approval.id IS NOT NULL AND NOT v_changed THEN v_state:='approved'; v_next:='release'; v_who:='biller';
                ELSIF NOT public.eisc_claim_is_clear(v_facts) THEN v_state:='held'; v_next:='clear_holds';
                    v_who:=coalesce(v_facts->'holds'->0->>'who','coordinator');
                ELSE v_state:=CASE WHEN v_approval.id IS NOT NULL THEN 'changed' ELSE 'ready' END; v_next:='approve'; v_who:='supervisor';
                END IF;
                RETURN jsonb_build_object('state',v_state,'next',v_next,'who',v_who,'changedSinceApproval',v_changed,
                    'approval',CASE WHEN v_approval.id IS NOT NULL THEN jsonb_build_object('by',v_approval.recorded_by,'at',v_approval.created_at,
                        'amount',v_approval.amount,'note',v_approval.note) END,
                    'release',CASE WHEN v_release.id IS NOT NULL THEN jsonb_build_object('by',v_release.recorded_by,'at',v_release.created_at) END,
                    'submission',CASE WHEN v_submission.id IS NOT NULL THEN jsonb_build_object('by',v_submission.recorded_by,
                        'at',v_submission.created_at,'submittedOn',v_submission.submitted_on,'reference',v_submission.reference) END);
            END $$;

            -- The claims page shows where each claim stands, and for whom it is open.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_claims_view(text,text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=v_old;
                FOREACH v_old IN ARRAY ARRAY[
                    'WITH me AS (SELECT * FROM public.eisc_claim_access(p_agency,p_actor,p_case))',
                    '''isOpen'',me.is_open,',
                    '''facts'',public.eisc_evaluation_claim_facts(p_agency,p_case,k.evaluation,k.request_id,k.evaluator_id),',
                    '''facts'',public.eisc_visit_claim_facts(p_agency,p_case,k.visit_id,k.id),'] LOOP
                    IF length(v_new)-length(replace(v_new,v_old,''))<>length(v_old) THEN
                        RAISE EXCEPTION 'The claims page has an unexpected definition: %',v_old; END IF;
                END LOOP;
                v_new:=replace(v_new,'WITH me AS (SELECT * FROM public.eisc_claim_access(p_agency,p_actor,p_case))',
                    'WITH me AS (SELECT * FROM public.eisc_claim_viewer(p_agency,p_actor,p_case))');
                v_new:=replace(v_new,'''isOpen'',me.is_open,','''isOpen'',me.is_open,''actingAs'',me.acting_as,');
                v_new:=replace(v_new,'''facts'',public.eisc_evaluation_claim_facts(p_agency,p_case,k.evaluation,k.request_id,k.evaluator_id),',
                    '''facts'',public.eisc_evaluation_claim_facts(p_agency,p_case,k.evaluation,k.request_id,k.evaluator_id),'
                    ||'''progress'',public.eisc_claim_progress(p_agency,p_case,''evaluation'',k.id),');
                v_new:=replace(v_new,'''facts'',public.eisc_visit_claim_facts(p_agency,p_case,k.visit_id,k.id),',
                    '''facts'',public.eisc_visit_claim_facts(p_agency,p_case,k.visit_id,k.id),'
                    ||'''progress'',public.eisc_claim_progress(p_agency,p_case,''visit'',k.id),');
                EXECUTE v_new;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_claims_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_claim_viewer(a,p_actor,p_case);
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- A released claim cannot be withdrawn.
            DO $$
            DECLARE f text; v_kind text; v_table text; v_old text; v_anchor text;
            BEGIN
                FOREACH f IN ARRAY ARRAY['eisc_claims_evaluation_void(text,text,text,jsonb)','eisc_claims_visit_void(text,text,text,jsonb)'] LOOP
                    v_kind:=CASE WHEN f LIKE 'eisc_claims_evaluation%' THEN 'evaluation' ELSE 'visit' END;
                    v_table:=v_kind||'_claim_void';
                    v_old:=pg_get_functiondef(f::regprocedure);
                    v_anchor:='INSERT INTO public.'||v_table||'(';
                    IF length(v_old)-length(replace(v_old,v_anchor,''))<>length(v_anchor) THEN
                        RAISE EXCEPTION 'The claim withdrawal has an unexpected definition'; END IF;
                    EXECUTE replace(v_old,v_anchor,format($sql$IF EXISTS (SELECT 1 FROM public.claim_step s WHERE s.agency_id=a
                    AND s.claim_kind=%L AND s.claim_id=p_claim AND s.step='release')
                THEN RAISE EXCEPTION 'claim_released' USING ERRCODE='23514'; END IF;
                %s$sql$,v_kind,v_anchor));
                END LOOP;
            END $$;

            -- One step of a claim: a supervisor approves it; the biller releases it and records its submission.
            CREATE FUNCTION eisc_claims_step(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; s public.claim_step%ROWTYPE;
                saved public.claim_step%ROWTYPE; v_opened_by text; v_recorder text; v_facts jsonb; v_progress jsonb;
                v_approval public.claim_step%ROWTYPE; v_release public.claim_step%ROWTYPE; v_zone text;
            BEGIN
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) x
                    WHERE x NOT IN ('id','kind','claimId','step','note','submittedOn','reference'))
                THEN RAISE EXCEPTION 'Invalid claim step' USING ERRCODE='22023'; END IF;
                s.step:=p_body->>'step';
                -- The supervisor approves; the biller does the rest.
                IF s.step='approval' THEN SELECT * INTO me FROM public.eisc_claim_review_access(a,p_actor,p_case);
                ELSE SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case); END IF;
                BEGIN
                    s.agency_id:=a; s.id:=p_body->>'id'; s.case_id:=p_case; s.claim_kind:=p_body->>'kind'; s.claim_id:=p_body->>'claimId';
                    s.note:=nullif(btrim(p_body->>'note'),''); s.reference:=nullif(btrim(p_body->>'reference'),'');
                    s.submitted_on:=(p_body->>'submittedOn')::date; s.recorded_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid claim step' USING ERRCODE='22023';
                END;
                IF coalesce(s.id,'') !~ '^[0-9a-f]{32}$' OR coalesce(s.claim_kind,'') NOT IN ('evaluation','visit')
                    OR coalesce(s.step,'') NOT IN ('approval','release','submission') OR length(s.note) NOT BETWEEN 3 AND 500
                    OR (s.step='submission')<>(s.submitted_on IS NOT NULL) OR (s.step='submission')<>(s.reference IS NOT NULL)
                    OR s.reference !~ '^[A-Za-z0-9-]{3,40}$' OR s.submitted_on>me.today
                THEN RAISE EXCEPTION 'Invalid claim step' USING ERRCODE='22023'; END IF;
                IF s.claim_kind='evaluation' THEN
                    SELECT k.opened_by,NULL INTO v_opened_by,v_recorder FROM public.evaluation_claim k
                        WHERE k.agency_id=a AND k.case_id=p_case AND k.id=s.claim_id;
                ELSE
                    SELECT k.opened_by,d.recorded_by INTO v_opened_by,v_recorder FROM public.visit_claim k
                        JOIN public.service_visit_delivery d ON d.agency_id=k.agency_id AND d.id=k.visit_id
                        WHERE k.agency_id=a AND k.case_id=p_case AND k.id=s.claim_id;
                END IF;
                IF v_opened_by IS NULL THEN RAISE EXCEPTION 'Invalid claim step' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the page. The same ID with other content is refused.
                SELECT * INTO saved FROM public.claim_step x WHERE x.agency_id=a AND x.id=s.id;
                IF FOUND THEN
                    IF (saved.case_id,saved.claim_kind,saved.claim_id,saved.step,saved.note,saved.submitted_on,saved.reference,saved.recorded_by)
                        IS DISTINCT FROM (s.case_id,s.claim_kind,s.claim_id,s.step,s.note,s.submitted_on,s.reference,s.recorded_by)
                    THEN RAISE EXCEPTION 'claim_step_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_claims_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc_claim_step:'||a||':'||s.claim_kind||':'||s.claim_id,0));

                v_progress:=public.eisc_claim_progress(a,p_case,s.claim_kind,s.claim_id);
                IF v_progress->>'state'='withdrawn' THEN RAISE EXCEPTION 'claim_withdrawn' USING ERRCODE='23514'; END IF;
                v_facts:=public.eisc_claim_current_facts(a,p_case,s.claim_kind,s.claim_id);
                SELECT * INTO v_approval FROM public.claim_step x WHERE x.agency_id=a AND x.claim_kind=s.claim_kind AND x.claim_id=s.claim_id
                    AND x.step='approval' ORDER BY x.created_at DESC,x.id DESC LIMIT 1;
                SELECT * INTO v_release FROM public.claim_step x WHERE x.agency_id=a AND x.claim_kind=s.claim_kind AND x.claim_id=s.claim_id
                    AND x.step='release';

                IF s.step='approval' THEN
                    IF v_release.id IS NOT NULL THEN RAISE EXCEPTION 'claim_released' USING ERRCODE='23514'; END IF;
                    IF NOT public.eisc_claim_is_clear(v_facts) THEN RAISE EXCEPTION 'claim_held' USING ERRCODE='23514'; END IF;
                    IF v_progress->>'state'='approved' THEN RAISE EXCEPTION 'claim_approved' USING ERRCODE='23514'; END IF;
                    -- The supervisor did not open the claim or record its visit, under any account of theirs.
                    IF EXISTS (SELECT 1 FROM public.user_account me_u JOIN public.user_account other
                            ON other.agency_id=me_u.agency_id AND other.id IN (v_opened_by,v_recorder)
                            WHERE me_u.agency_id=a AND me_u.id=p_actor
                              AND (other.id=me_u.id OR (other.person_id IS NOT NULL AND other.person_id=me_u.person_id)))
                    THEN RAISE EXCEPTION 'claim_reviewer_not_independent' USING ERRCODE='23514'; END IF;
                    s.amount:=(v_facts->>'amount')::numeric; s.facts:=v_facts;
                ELSIF s.step='release' THEN
                    IF v_release.id IS NOT NULL THEN RAISE EXCEPTION 'claim_released' USING ERRCODE='23514'; END IF;
                    IF v_approval.id IS NULL THEN RAISE EXCEPTION 'claim_not_approved' USING ERRCODE='23514'; END IF;
                    IF (v_progress->>'changedSinceApproval')::boolean THEN RAISE EXCEPTION 'claim_changed_since_approval' USING ERRCODE='23514'; END IF;
                ELSE
                    IF v_release.id IS NULL THEN RAISE EXCEPTION 'claim_not_released' USING ERRCODE='23514'; END IF;
                    IF v_progress->>'state'='submitted' THEN RAISE EXCEPTION 'claim_submitted' USING ERRCODE='23514'; END IF;
                    SELECT g.iana_tz INTO v_zone FROM public.agency g WHERE g.id=a;
                    IF s.submitted_on<(v_release.created_at AT TIME ZONE v_zone)::date
                    THEN RAISE EXCEPTION 'Invalid claim step' USING ERRCODE='22023'; END IF;
                    IF EXISTS (SELECT 1 FROM public.claim_step x WHERE x.agency_id=a AND x.step='submission' AND x.reference=s.reference)
                    THEN RAISE EXCEPTION 'claim_reference_used' USING ERRCODE='23514'; END IF;
                END IF;

                s.created_at:=clock_timestamp();
                INSERT INTO public.claim_step VALUES (s.*) RETURNING * INTO saved;
                PERFORM public.eisc_claim_audit(a,p_actor,'claim_'||s.step,s.id,to_jsonb(saved),'claim_step');
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- The claims of the cases the actor bills, or reviews the billing of, with who acts next.
            CREATE FUNCTION eisc_claims_queue(p_actor text,p_role text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp(); v_result jsonb;
            BEGIN
                IF p_role NOT IN ('biller','supervisor') OR NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND p_role=ANY(u.roles))
                THEN RAISE EXCEPTION 'Current billing access required' USING ERRCODE='42501'; END IF;
                WITH mine AS (
                    SELECT DISTINCT x.case_id FROM public.assignment x WHERE x.agency_id=a AND x.agency_user_id=p_actor AND x.role=p_role
                        AND x.scope=CASE p_role WHEN 'biller' THEN 'billing' ELSE 'billing_review' END
                        AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)),
                claim AS (
                    SELECT k.case_id,'evaluation'::text AS kind,k.id,k.created_at,
                        CASE WHEN k.evaluation='core' THEN 'Core evaluation' ELSE 'Supplemental evaluation' END AS name
                    FROM public.evaluation_claim k JOIN mine m ON m.case_id=k.case_id WHERE k.agency_id=a
                    UNION ALL SELECT k.case_id,'visit',k.id,k.created_at,'Visit on '||d.visited_on
                    FROM public.visit_claim k JOIN mine m ON m.case_id=k.case_id
                        JOIN public.service_visit_delivery d ON d.agency_id=k.agency_id AND d.id=k.visit_id WHERE k.agency_id=a),
                shown AS (SELECT c.*,public.eisc_claim_current_facts(a,c.case_id,c.kind,c.id) AS facts,
                    public.eisc_claim_progress(a,c.case_id,c.kind,c.id) AS progress FROM claim c)
                SELECT jsonb_build_object('claims',coalesce(jsonb_agg(jsonb_build_object('caseId',s.case_id,'kind',s.kind,'claimId',s.id,
                        'name',s.name,'serviceOn',s.facts->'serviceOn','amount',coalesce(s.progress->'approval'->'amount',s.facts->'amount'),
                        'state',s.progress->'state','next',s.progress->'next','who',s.progress->'who')
                    ORDER BY s.case_id,s.created_at,s.id) FILTER (WHERE s.progress->>'state'<>'withdrawn'),'[]'::jsonb)) INTO v_result
                FROM shown s;
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,CASE p_role WHEN 'biller' THEN 'billing' ELSE 'audit' END,
                    'claims_queue_read','claim_queue',p_actor,v_now,encode(sha256(convert_to(v_result::text,'UTF8')),'hex'),p_actor,v_now);
                RETURN v_result;
            END $$;

            -- The reviewer export holds every claim step of the case.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'claim_step',x.id,to_jsonb(x) FROM public.claim_step x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_claims\_%' OR p.proname LIKE 'eisc\_claim\_%') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
