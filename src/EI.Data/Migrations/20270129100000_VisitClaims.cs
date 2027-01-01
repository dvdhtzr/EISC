using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Visit claims (design page 14). The biller opens one claim for each delivered therapy visit recorded from a
// provider's session note. A parent's report is never billable, so it cannot be claimed. The claim is checked each
// time against the authorization of the service (its period and its units, one for each visit), the service's
// minutes and place, the provider's record on the day, the verified session note and, where the visit rate needs
// one, the verified caregiver log. The rate is the visit rate for the discipline and delivery, with the modifier
// where the child's ZIP code and the delivery allow it; coordination is never a visit claim. A visit shorter than
// authorized is held, not paid less. Each hold names who must act. A claim opened by mistake is withdrawn and kept.
[DbContext(typeof(EiscDbContext))]
[Migration("20270129100000_VisitClaims")]
public sealed class VisitClaims : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE visit_claim(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                visit_id text NOT NULL,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,visit_id) REFERENCES service_visit_delivery(agency_id,case_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX visit_claim_visit ON visit_claim(agency_id,visit_id);

            CREATE TABLE visit_claim_void(
                agency_id text NOT NULL,
                claim_id text NOT NULL,
                case_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,claim_id),
                FOREIGN KEY(agency_id,case_id,claim_id) REFERENCES visit_claim(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['visit_claim','visit_claim_void'] LOOP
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

            -- Who must act on the holds of a visit claim, beside those of an evaluation claim.
            CREATE OR REPLACE FUNCTION eisc_claim_hold_owner(p_code text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN p_code IN ('evaluation_report_not_accepted','evaluation_visit_open','supplemental_authorization_required',
                        'payer_route_unknown','delivered_visit_withdrawn','authorization_required','visit_outside_authorization',
                        'authorization_units_used','visit_shorter_than_authorized','visit_place_differs','caregiver_log_required')
                        THEN 'coordinator'
                    WHEN p_code IN ('evaluation_rate_required','visit_rate_required','session_note_not_verified',
                        'caregiver_log_not_verified') THEN 'supervisor'
                    ELSE 'admin' END;
            $$;

            -- What a claim for one delivered visit is worth and what holds it, from the records as they are now.
            -- Each visit uses one unit of the authorization, in the order the claimed visits took place.
            CREATE FUNCTION eisc_visit_claim_facts(p_agency text,p_case text,p_visit text,p_claim text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE d public.service_visit_delivery%ROWTYPE; s public.service%ROWTYPE; z public."authorization"%ROWTYPE;
                p public.billing_authority%ROWTYPE; v_enrolled boolean; v_note jsonb; v_log jsonb; v_position integer;
                r record; m record; v_rate jsonb; v_percent numeric; v_zip text; v_holds text[];
            BEGIN
                SELECT * INTO d FROM public.service_visit_delivery x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.id=p_visit;
                SELECT * INTO s FROM public.service x WHERE x.agency_id=p_agency AND x.id=d.service_id;
                SELECT * INTO z FROM public."authorization" x WHERE x.agency_id=p_agency AND x.id=s.authorization_id
                    ORDER BY x.version DESC LIMIT 1;
                SELECT * INTO p FROM public.billing_authority x WHERE x.agency_id=p_agency AND x.id=d.provider_id;
                v_enrolled:=EXISTS (SELECT 1 FROM public.eisc_billing_authority_on(p_agency,d.visited_on) n WHERE n.id=d.provider_id);
                v_note:=public.eisc_visit_document(p_agency,p_case,d.note_document_id);
                v_log:=(SELECT public.eisc_visit_document(p_agency,p_case,l.document_id) FROM public.service_visit_caregiver_log l
                    WHERE l.agency_id=p_agency AND l.visit_id=d.id);
                SELECT count(*) INTO v_position FROM public.visit_claim k JOIN public.service_visit_delivery x
                    ON x.agency_id=k.agency_id AND x.id=k.visit_id
                    WHERE k.agency_id=p_agency AND x.service_id=d.service_id
                      AND NOT EXISTS (SELECT 1 FROM public.visit_claim_void w WHERE w.agency_id=k.agency_id AND w.claim_id=k.id)
                      AND (x.starts_at,k.id)<=(d.starts_at,p_claim);

                SELECT * INTO r FROM public.eisc_claim_policy(p_agency,'direct_service_rate',d.visited_on);
                v_rate:=(SELECT e FROM jsonb_array_elements(r.rule_json->'visits') e
                    WHERE e->>'discipline'=s.discipline AND e->>'mode'=d.mode);
                SELECT * INTO m FROM public.eisc_claim_policy(p_agency,'rate_modifier',d.visited_on);
                v_zip:=public.eisc_claim_zip(p_agency,p_case,d.visited_on);
                v_percent:=public.eisc_claim_modifier(m.rule_json,s.discipline,ARRAY[d.mode],v_zip);

                v_holds:=array_remove(ARRAY[
                    CASE WHEN EXISTS (SELECT 1 FROM public.service_visit_delivery_void w WHERE w.agency_id=p_agency AND w.visit_id=d.id)
                        THEN 'delivered_visit_withdrawn' END,
                    CASE WHEN z.id IS NULL THEN 'authorization_required'
                        WHEN d.visited_on NOT BETWEEN z.start_date AND z.end_date THEN 'visit_outside_authorization'
                        WHEN v_position>z.balance_units THEN 'authorization_units_used' END,
                    CASE WHEN d.minutes<s.duration_minutes THEN 'visit_shorter_than_authorized' END,
                    CASE WHEN d.mode IS DISTINCT FROM s.mode THEN 'visit_place_differs' END,
                    CASE WHEN v_note->>'status'<>'verified' OR v_note->>'verifiedAs'<>'session_note' THEN 'session_note_not_verified' END,
                    CASE WHEN (v_rate->>'caregiverLogRequired')::boolean AND v_log IS NULL THEN 'caregiver_log_required'
                        WHEN v_log IS NOT NULL AND (v_log->>'status'<>'verified' OR v_log->>'verifiedAs'<>'caregiver_log')
                        THEN 'caregiver_log_not_verified' END,
                    CASE WHEN v_rate IS NULL THEN 'visit_rate_required' END,
                    CASE WHEN NOT v_enrolled THEN 'provider_not_enrolled' END],NULL)
                    ||ARRAY(SELECT h FROM jsonb_array_elements_text(
                        public.eisc_billing_authority_for(p_agency,p_case,d.visited_on,ARRAY[]::text[])->'holds') h
                        WHERE h<>'rendering_enrollment_required');

                RETURN jsonb_build_object('serviceOn',d.visited_on,'discipline',s.discipline,'mode',d.mode,'minutes',d.minutes,
                    'authorizedMinutes',s.duration_minutes,'authorizedMode',s.mode,'zip',v_zip,
                    'provider',jsonb_build_object('id',p.id,'name',p.name,'providerNumber',p.provider_number,'enrolled',v_enrolled),
                    'authorization',CASE WHEN z.id IS NOT NULL THEN jsonb_build_object('id',z.id,'version',z.version,'startsOn',z.start_date,
                        'endsOn',z.end_date,'units',z.balance_units,'position',v_position) END,
                    'sessionNote',v_note,'caregiverLog',v_log,'caregiverLogRequired',coalesce((v_rate->>'caregiverLogRequired')::boolean,false),
                    'rate',CASE WHEN v_rate IS NOT NULL THEN jsonb_build_object('id',r.policy_id,'version',r.policy_version) END,
                    'baseAmount',(v_rate->>'amountPerVisit')::numeric,
                    'modifier',CASE WHEN m.policy_id IS NOT NULL THEN jsonb_build_object('id',m.policy_id,'version',m.policy_version,
                        'percent',(m.rule_json->>'percent')::numeric,'applies',v_percent IS NOT NULL) END,
                    'amount',round((v_rate->>'amountPerVisit')::numeric*(100+coalesce(v_percent,0))/100,2),
                    'holds',(SELECT coalesce(jsonb_agg(jsonb_build_object('code',h,'who',public.eisc_claim_hold_owner(h)) ORDER BY o),'[]'::jsonb)
                        FROM unnest(v_holds) WITH ORDINALITY x(h,o)));
            END $$;

            -- The claims page adds the delivered visits of the case and their claims.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_claims_view(text,text,text)'::regprocedure); v_part text:='''claims'',(SELECT';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The claims page has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,$sql$'visits',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'serviceId',d.service_id,
                            'discipline',s.discipline,'source',d.source,'visitedOn',d.visited_on,'startsAt',d.starts_at,'minutes',d.minutes,
                            'mode',d.mode,'reportedBy',d.reported_by,
                            'provider',(SELECT p.name FROM public.billing_authority p WHERE p.agency_id=d.agency_id AND p.id=d.provider_id),
                            'withdrawn',EXISTS (SELECT 1 FROM public.service_visit_delivery_void w WHERE w.agency_id=d.agency_id AND w.visit_id=d.id),
                            'claimId',(SELECT k.id FROM public.visit_claim k WHERE k.agency_id=d.agency_id AND k.visit_id=d.id
                                AND NOT EXISTS (SELECT 1 FROM public.visit_claim_void w WHERE w.agency_id=k.agency_id AND w.claim_id=k.id)))
                        ORDER BY d.visited_on DESC,d.starts_at DESC NULLS LAST,d.id),'[]'::jsonb)
                        FROM public.service_visit_delivery d JOIN public.service s ON s.agency_id=d.agency_id AND s.id=d.service_id
                        WHERE d.agency_id=p_agency AND d.case_id=p_case),
                    'visitClaims',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',k.id,'visitId',k.visit_id,'openedBy',k.opened_by,
                            'openedAt',k.created_at,'facts',public.eisc_visit_claim_facts(p_agency,p_case,k.visit_id,k.id),
                            'withdrawal',(SELECT jsonb_build_object('reason',w.reason,'by',w.recorded_by,'at',w.created_at)
                                FROM public.visit_claim_void w WHERE w.agency_id=k.agency_id AND w.claim_id=k.id))
                        ORDER BY k.created_at DESC,k.id),'[]'::jsonb)
                        FROM public.visit_claim k WHERE k.agency_id=p_agency AND k.case_id=p_case),
                    'claims',(SELECT$sql$);
            END $$;

            CREATE OR REPLACE FUNCTION eisc_claim_audit(p_agency text,p_actor text,p_action text,p_target text,p_detail jsonb,
                p_kind text DEFAULT 'evaluation_claim')
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'billing',p_action,p_kind,p_target,
                    clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;
            -- The evaluation claims call it with five arguments and keep their kind.
            DROP FUNCTION eisc_claim_audit(text,text,text,text,jsonb);

            -- One claim for one delivered visit from a session note. A parent's report and a withdrawn visit are refused.
            CREATE FUNCTION eisc_claims_visit(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; k public.visit_claim%ROWTYPE;
                saved public.visit_claim%ROWTYPE; d public.service_visit_delivery%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) x
                    WHERE x NOT IN ('id','visitId'))
                THEN RAISE EXCEPTION 'Invalid visit claim' USING ERRCODE='22023'; END IF;
                k.agency_id:=a; k.id:=p_body->>'id'; k.case_id:=p_case; k.visit_id:=p_body->>'visitId'; k.opened_by:=p_actor;
                SELECT * INTO d FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=k.visit_id;
                IF coalesce(k.id,'') !~ '^[0-9a-f]{32}$' OR d.id IS NULL
                THEN RAISE EXCEPTION 'Invalid visit claim' USING ERRCODE='22023'; END IF;

                SELECT * INTO saved FROM public.visit_claim x WHERE x.agency_id=a AND x.id=k.id;
                IF FOUND THEN
                    IF (saved.case_id,saved.visit_id,saved.opened_by) IS DISTINCT FROM (k.case_id,k.visit_id,k.opened_by)
                    THEN RAISE EXCEPTION 'visit_claim_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_claims_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                -- A parent's report supports monitoring only.
                IF d.source<>'session_note' THEN RAISE EXCEPTION 'visit_not_billable' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.service_visit_delivery_void w WHERE w.agency_id=a AND w.visit_id=d.id)
                THEN RAISE EXCEPTION 'delivered_visit_voided' USING ERRCODE='23514'; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc_visit_claim:'||a||':'||p_case,0));
                IF EXISTS (SELECT 1 FROM public.visit_claim x WHERE x.agency_id=a AND x.visit_id=d.id
                    AND NOT EXISTS (SELECT 1 FROM public.visit_claim_void w WHERE w.agency_id=x.agency_id AND w.claim_id=x.id))
                THEN RAISE EXCEPTION 'visit_claimed' USING ERRCODE='23514'; END IF;
                k.created_at:=clock_timestamp();
                INSERT INTO public.visit_claim VALUES (k.*) RETURNING * INTO saved;
                PERFORM public.eisc_claim_audit(a,p_actor,'visit_claim_opened',k.id,to_jsonb(saved),'visit_claim');
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_claims_visit_void(p_actor text,p_case text,p_claim text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.visit_claim_void%ROWTYPE;
                v_reason text:=btrim(coalesce(p_body->>'reason',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public.visit_claim x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_claim)
                THEN RAISE EXCEPTION 'Visit claim of this case required' USING ERRCODE='42501'; END IF;
                IF jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) x WHERE x<>'reason')
                    OR length(v_reason) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid withdrawal' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.visit_claim_void x WHERE x.agency_id=a AND x.claim_id=p_claim;
                IF FOUND THEN
                    IF (saved.reason,saved.recorded_by) IS DISTINCT FROM (v_reason,p_actor)
                    THEN RAISE EXCEPTION 'visit_claim_withdrawn' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_claims_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.visit_claim_void(agency_id,claim_id,case_id,reason,recorded_by,created_at)
                VALUES(a,p_claim,p_case,v_reason,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_claim_audit(a,p_actor,'visit_claim_withdrawn',p_claim,to_jsonb(saved),'visit_claim');
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- The reviewer export holds the visit claims of the case and their withdrawals.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'visit_claim',x.id,to_jsonb(x) FROM public.visit_claim x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'visit_claim_void',x.claim_id,to_jsonb(x) FROM public.visit_claim_void x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_claims\_%' OR p.proname LIKE 'eisc\_claim\_%' OR p.proname='eisc_visit_claim_facts') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
