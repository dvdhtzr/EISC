using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Evaluation claims (design page 14). The biller opens one claim for an evaluation: the core evaluation of a case, or
// one supplemental evaluation with its own authorization. The claim is paid at the evaluation rate however many
// visits it took, and a second claim for the same evaluation is refused. What the claim is worth and what holds it
// are worked out each time from the records: the accepted report, the visits and their outcomes, the approved
// authorization, the rate and the modifier in force on the day of service, the child's ZIP code on that day, and the
// billing entity, agreement, route and the evaluator's rendering enrollment. Each hold names who must act. A claim
// opened by mistake is withdrawn with a reason and kept. Nothing is approved or submitted here yet.
[DbContext(typeof(EiscDbContext))]
[Migration("20270128100000_EvaluationClaims")]
public sealed class EvaluationClaims : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_claim(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                evaluation text NOT NULL CHECK (evaluation IN ('core','supplemental')),
                -- The request of a supplemental evaluation, and the evaluator who did it. The core evaluation has neither:
                -- its evaluators are those of its completed visits.
                request_id text,
                evaluator_id text,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                CHECK ((evaluation='supplemental')=(request_id IS NOT NULL) AND (evaluation='supplemental')=(evaluator_id IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES plan_change_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,evaluator_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX evaluation_claim_case ON evaluation_claim(agency_id,case_id);

            CREATE TABLE evaluation_claim_void(
                agency_id text NOT NULL,
                claim_id text NOT NULL,
                case_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,claim_id),
                FOREIGN KEY(agency_id,case_id,claim_id) REFERENCES evaluation_claim(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['evaluation_claim','evaluation_claim_void'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
                    EXECUTE format('CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting(''eisc.agency_id'',true))
                        WITH CHECK (agency_id=current_setting(''eisc.agency_id'',true))',t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I
                        FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I
                        FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('REVOKE ALL ON %I FROM PUBLIC',t);
                END LOOP;
            END $$;

            -- The approved value of an activity on a day. No row when there is not exactly one value.
            CREATE FUNCTION eisc_claim_policy(p_agency text,p_activity text,p_day date,
                OUT rule_json jsonb,OUT policy_id text,OUT policy_version integer)
            RETURNS SETOF record LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH value AS (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r WHERE r.agency_id=p_agency AND r.activity=p_activity
                    AND p_day BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity') ORDER BY r.id,r.version DESC)
                SELECT v.rule_json,v.id,v.version FROM value v WHERE (SELECT count(*) FROM value)=1;
            $$;

            -- The child's residential ZIP code on a day, from the family page.
            CREATE FUNCTION eisc_claim_zip(p_agency text,p_case text,p_day date)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT left(f.details->>'postalCode',5) FROM public.eisc_family_entries(p_agency,p_case) f
                WHERE f.kind='address' AND f.subject='child' AND f.valid_from<=p_day
                ORDER BY f.valid_from DESC,f.created_at DESC,f.id LIMIT 1;
            $$;

            -- The percentage of the modifier when it applies, else null. The same rule as ClaimRateRules.ModifierApplies:
            -- a listed activity, every delivery in person and listed, and a listed ZIP code. Coordination never qualifies.
            CREATE FUNCTION eisc_claim_modifier(p_terms jsonb,p_activity text,p_modes text[],p_zip text)
            RETURNS numeric LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT (p_terms->>'percent')::numeric
                WHERE p_terms IS NOT NULL AND p_zip IS NOT NULL AND coalesce(cardinality(p_modes),0)>0
                  AND p_activity IN ('core_evaluation','supplemental_evaluation','speech','special_instruction','physical_therapy','occupational_therapy')
                  AND p_terms->'activities' ? p_activity AND p_terms->'zipCodes' ? p_zip
                  AND NOT EXISTS (SELECT 1 FROM unnest(p_modes) m
                      WHERE m NOT IN ('home','community','facility') OR NOT (p_terms->'modes' ? m));
            $$;

            -- Who must act on a hold.
            CREATE FUNCTION eisc_claim_hold_owner(p_code text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN p_code IN ('evaluation_report_not_accepted','evaluation_visit_open','supplemental_authorization_required',
                        'payer_route_unknown') THEN 'coordinator'
                    WHEN p_code='evaluation_rate_required' THEN 'supervisor'
                    ELSE 'admin' END;
            $$;

            -- What a claim for one evaluation is worth and what holds it, from the records as they are now.
            CREATE FUNCTION eisc_evaluation_claim_facts(p_agency text,p_case text,p_evaluation text,p_request text,p_evaluator text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE v_tz text; v_day date; v_people text[]; v_modes text[]; v_open integer:=0; v_accepted boolean:=true;
                v_authorized boolean:=true; v_zip text; v_activity text; r record; m record; v_base numeric; v_percent numeric;
                v_holds text[]; v_now public.billing_authority[];
            BEGIN
                SELECT g.iana_tz INTO v_tz FROM public.agency g WHERE g.id=p_agency;
                IF p_evaluation='core' THEN
                    v_activity:='core_evaluation';
                    -- Every completed visit counts toward the one claim. A center is a facility.
                    SELECT max((x.starts_at AT TIME ZONE v_tz)::date),array_agg(DISTINCT x.evaluator_id),
                        array_agg(DISTINCT CASE x.place WHEN 'center' THEN 'facility' ELSE x.place END)
                    INTO v_day,v_people,v_modes
                    FROM public.evaluation_visit x JOIN public.evaluation_visit_outcome o
                        ON o.agency_id=x.agency_id AND o.visit_id=x.id AND o.outcome='completed'
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
                    SELECT count(*) INTO v_open FROM public.evaluation_visit x WHERE x.agency_id=p_agency AND x.case_id=p_case
                        AND NOT EXISTS (SELECT 1 FROM public.evaluation_visit_outcome o WHERE o.agency_id=x.agency_id AND o.visit_id=x.id);
                    v_accepted:=EXISTS (SELECT 1 FROM public.eisc_submission_report(p_agency,p_case) s
                        JOIN public.evaluation_submission_event e ON e.agency_id=p_agency AND e.document_id=s.document_id AND e.event='accepted'
                        WHERE s.is_current);
                ELSE
                    -- A supplemental evaluation records no place, so the modifier never applies to it.
                    v_activity:='supplemental_evaluation';
                    SELECT s.completed_on,coalesce(s.decision='approved',false) INTO v_day,v_authorized
                    FROM public.eisc_supplemental_state(p_agency,p_request) s;
                    v_people:=ARRAY[p_evaluator]; v_modes:=ARRAY[]::text[];
                END IF;
                IF v_day IS NULL THEN RETURN jsonb_build_object('completed',false); END IF;

                SELECT * INTO r FROM public.eisc_claim_policy(p_agency,'evaluation_rate',v_day);
                v_base:=(r.rule_json->>CASE WHEN p_evaluation='core' THEN 'coreAmount' ELSE 'supplementalAmount' END)::numeric;
                SELECT * INTO m FROM public.eisc_claim_policy(p_agency,'rate_modifier',v_day);
                v_zip:=public.eisc_claim_zip(p_agency,p_case,v_day);
                v_percent:=public.eisc_claim_modifier(m.rule_json,v_activity,v_modes,v_zip);
                v_now:=ARRAY(SELECT n FROM public.eisc_billing_authority_on(p_agency,v_day) n);

                v_holds:=array_remove(ARRAY[
                    CASE WHEN NOT v_accepted THEN 'evaluation_report_not_accepted' END,
                    CASE WHEN v_open>0 THEN 'evaluation_visit_open' END,
                    CASE WHEN NOT v_authorized THEN 'supplemental_authorization_required' END,
                    CASE WHEN v_base IS NULL THEN 'evaluation_rate_required' END,
                    CASE WHEN EXISTS (SELECT 1 FROM unnest(v_people) p WHERE NOT EXISTS (SELECT 1 FROM unnest(v_now) n
                        WHERE n.kind='rendering' AND n.account_id=p)) THEN 'rendering_enrollment_required' END],NULL)
                    ||ARRAY(SELECT h FROM jsonb_array_elements_text(
                        public.eisc_billing_authority_for(p_agency,p_case,v_day,ARRAY[]::text[])->'holds') h
                        WHERE h<>'rendering_enrollment_required');

                RETURN jsonb_build_object('completed',true,'serviceOn',v_day,'zip',v_zip,'modes',to_jsonb(v_modes),
                    'evaluators',(SELECT coalesce(jsonb_agg(jsonb_build_object('accountId',u.id,'name',coalesce(p.display_name,u.username),
                            'enrolled',EXISTS (SELECT 1 FROM unnest(v_now) n WHERE n.kind='rendering' AND n.account_id=u.id)) ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u LEFT JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=p_agency AND u.id=ANY(v_people)),
                    'rate',CASE WHEN v_base IS NOT NULL THEN jsonb_build_object('id',r.policy_id,'version',r.policy_version) END,
                    'baseAmount',v_base,
                    'modifier',CASE WHEN m.policy_id IS NOT NULL THEN jsonb_build_object('id',m.policy_id,'version',m.policy_version,
                        'percent',(m.rule_json->>'percent')::numeric,'applies',v_percent IS NOT NULL) END,
                    'amount',CASE WHEN v_base IS NOT NULL THEN round(v_base*(100+coalesce(v_percent,0))/100,2) END,
                    'holds',(SELECT coalesce(jsonb_agg(jsonb_build_object('code',h,'who',public.eisc_claim_hold_owner(h)) ORDER BY o),'[]'::jsonb)
                        FROM unnest(v_holds) WITH ORDINALITY x(h,o)));
            END $$;

            -- The biller assigned to the billing of this case.
            CREATE FUNCTION eisc_claim_access(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date)
            LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp();
            BEGIN
                SELECT c.status='open',(v_now AT TIME ZONE g.iana_tz)::date INTO is_open,today
                FROM public.user_account u
                JOIN public.assignment x ON x.agency_id=u.agency_id AND x.agency_user_id=u.id AND x.case_id=p_case
                JOIN public."case" c ON c.agency_id=x.agency_id AND c.id=x.case_id
                JOIN public.agency g ON g.id=c.agency_id
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'biller'=ANY(u.roles)
                  AND x.role='biller' AND x.scope='billing' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)
                LIMIT 1;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current billing access required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_claims_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_claim_access(p_agency,p_actor,p_case)),
                claim AS (SELECT k.*,w.reason,w.recorded_by AS withdrawn_by,w.created_at AS withdrawn_at
                    FROM public.evaluation_claim k LEFT JOIN public.evaluation_claim_void w ON w.agency_id=k.agency_id AND w.claim_id=k.id
                    WHERE k.agency_id=p_agency AND k.case_id=p_case),
                evaluation AS (
                    SELECT 'core'::text AS evaluation,NULL::text AS request_id,NULL::text AS discipline,NULL::timestamptz AS asked_at
                    UNION ALL SELECT 'supplemental',r.id,r.discipline,r.created_at FROM public.plan_change_request r
                        WHERE r.agency_id=p_agency AND r.case_id=p_case AND r.kind='supplemental_evaluation')
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,
                    'evaluators',(SELECT coalesce(jsonb_agg(jsonb_build_object('accountId',u.id,'name',coalesce(p.display_name,u.username))
                            ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u LEFT JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=p_agency AND 'evaluator'=ANY(u.roles) AND u.disabled_at IS NULL),
                    'evaluations',(SELECT jsonb_agg(jsonb_build_object('evaluation',e.evaluation,'requestId',e.request_id,'discipline',e.discipline,
                            'visits',CASE WHEN e.evaluation='core' THEN (SELECT jsonb_build_object(
                                    'completed',count(*) FILTER (WHERE o.outcome='completed'),
                                    'cancelled',count(*) FILTER (WHERE o.outcome='cancelled'),
                                    'open',count(*) FILTER (WHERE o.visit_id IS NULL))
                                FROM public.evaluation_visit v LEFT JOIN public.evaluation_visit_outcome o ON o.agency_id=v.agency_id AND o.visit_id=v.id
                                WHERE v.agency_id=p_agency AND v.case_id=p_case) END,
                            'completed',CASE WHEN e.evaluation='core' THEN EXISTS (SELECT 1 FROM public.evaluation_visit v
                                    JOIN public.evaluation_visit_outcome o ON o.agency_id=v.agency_id AND o.visit_id=v.id AND o.outcome='completed'
                                    WHERE v.agency_id=p_agency AND v.case_id=p_case)
                                ELSE (SELECT s.completed_on IS NOT NULL FROM public.eisc_supplemental_state(p_agency,e.request_id) s) END,
                            'claimId',(SELECT k.id FROM claim k WHERE k.evaluation=e.evaluation AND k.request_id IS NOT DISTINCT FROM e.request_id
                                AND k.withdrawn_at IS NULL))
                        ORDER BY e.asked_at NULLS FIRST,e.request_id)
                        FROM evaluation e),
                    'claims',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',k.id,'evaluation',k.evaluation,'requestId',k.request_id,
                            'evaluatorId',k.evaluator_id,'openedBy',k.opened_by,'openedAt',k.created_at,
                            'facts',public.eisc_evaluation_claim_facts(p_agency,p_case,k.evaluation,k.request_id,k.evaluator_id),
                            'withdrawal',CASE WHEN k.withdrawn_at IS NOT NULL THEN jsonb_build_object('reason',k.reason,'by',k.withdrawn_by,
                                'at',k.withdrawn_at) END)
                        ORDER BY k.created_at DESC,k.id),'[]'::jsonb) FROM claim k))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_claims_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_claim_access(a,p_actor,p_case);
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_claim_audit(p_agency text,p_actor text,p_action text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'billing',p_action,'evaluation_claim',p_target,
                    clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;

            -- One claim for one evaluation. The evaluation must be complete; everything else is a hold.
            CREATE FUNCTION eisc_claims_evaluation(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; k public.evaluation_claim%ROWTYPE;
                saved public.evaluation_claim%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) x
                    WHERE x NOT IN ('id','evaluation','requestId','evaluatorId'))
                THEN RAISE EXCEPTION 'Invalid evaluation claim' USING ERRCODE='22023'; END IF;
                k.agency_id:=a; k.id:=p_body->>'id'; k.case_id:=p_case; k.evaluation:=p_body->>'evaluation';
                k.request_id:=p_body->>'requestId'; k.evaluator_id:=p_body->>'evaluatorId'; k.opened_by:=p_actor;
                IF coalesce(k.id,'') !~ '^[0-9a-f]{32}$' OR coalesce(k.evaluation,'') NOT IN ('core','supplemental')
                    OR (k.evaluation='core') AND (k.request_id IS NOT NULL OR k.evaluator_id IS NOT NULL)
                    OR (k.evaluation='supplemental') AND (
                        NOT EXISTS (SELECT 1 FROM public.plan_change_request r WHERE r.agency_id=a AND r.case_id=p_case AND r.id=k.request_id
                            AND r.kind='supplemental_evaluation')
                        OR NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=k.evaluator_id
                            AND 'evaluator'=ANY(u.roles) AND u.disabled_at IS NULL))
                THEN RAISE EXCEPTION 'Invalid evaluation claim' USING ERRCODE='22023'; END IF;

                SELECT * INTO saved FROM public.evaluation_claim x WHERE x.agency_id=a AND x.id=k.id;
                IF FOUND THEN
                    IF (saved.case_id,saved.evaluation,saved.request_id,saved.evaluator_id,saved.opened_by)
                        IS DISTINCT FROM (k.case_id,k.evaluation,k.request_id,k.evaluator_id,k.opened_by)
                    THEN RAISE EXCEPTION 'evaluation_claim_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_claims_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                -- Claims of one case are opened one at a time, so two at once cannot both be first.
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc_evaluation_claim:'||a||':'||p_case,0));
                IF EXISTS (SELECT 1 FROM public.evaluation_claim x WHERE x.agency_id=a AND x.case_id=p_case AND x.evaluation=k.evaluation
                    AND x.request_id IS NOT DISTINCT FROM k.request_id
                    AND NOT EXISTS (SELECT 1 FROM public.evaluation_claim_void w WHERE w.agency_id=x.agency_id AND w.claim_id=x.id))
                THEN RAISE EXCEPTION 'evaluation_claimed' USING ERRCODE='23514'; END IF;
                IF NOT (public.eisc_evaluation_claim_facts(a,p_case,k.evaluation,k.request_id,k.evaluator_id)->>'completed')::boolean
                THEN RAISE EXCEPTION 'evaluation_not_completed' USING ERRCODE='23514'; END IF;
                k.created_at:=clock_timestamp();
                INSERT INTO public.evaluation_claim VALUES (k.*) RETURNING * INTO saved;
                PERFORM public.eisc_claim_audit(a,p_actor,'evaluation_claim_opened',k.id,to_jsonb(saved));
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- A claim opened by mistake is withdrawn with a reason. It is kept, and the evaluation can be claimed again.
            CREATE FUNCTION eisc_claims_evaluation_void(p_actor text,p_case text,p_claim text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.evaluation_claim_void%ROWTYPE;
                v_reason text:=btrim(coalesce(p_body->>'reason',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public.evaluation_claim x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_claim)
                THEN RAISE EXCEPTION 'Evaluation claim of this case required' USING ERRCODE='42501'; END IF;
                IF jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) x WHERE x<>'reason')
                    OR length(v_reason) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid withdrawal' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_claim_void x WHERE x.agency_id=a AND x.claim_id=p_claim;
                IF FOUND THEN
                    IF (saved.reason,saved.recorded_by) IS DISTINCT FROM (v_reason,p_actor)
                    THEN RAISE EXCEPTION 'evaluation_claim_withdrawn' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_claims_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_claim_void(agency_id,claim_id,case_id,reason,recorded_by,created_at)
                VALUES(a,p_claim,p_case,v_reason,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_claim_audit(a,p_actor,'evaluation_claim_withdrawn',p_claim,to_jsonb(saved));
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- The reviewer export holds the claims of the case and their withdrawals.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'evaluation_claim',x.id,to_jsonb(x) FROM public.evaluation_claim x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'evaluation_claim_void',x.claim_id,to_jsonb(x) FROM public.evaluation_claim_void x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_claims\_%' OR p.proname LIKE 'eisc\_claim\_%' OR p.proname='eisc_evaluation_claim_facts') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
