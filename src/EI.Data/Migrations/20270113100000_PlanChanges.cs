using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// A change to the family plan, asked for by the family or a provider, with its routing and decision. A request
// and even an approval change no plan, service or authorization: that waits for the official change.
[DbContext(typeof(EiscDbContext))]
[Migration("20270113100000_PlanChanges")]
public sealed class PlanChanges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE plan_change_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                plan_id text NOT NULL,
                plan_version integer NOT NULL,
                service_id text,
                kind text NOT NULL CHECK (kind IN ('frequency','provider','setting','supplemental_evaluation')),
                discipline text CHECK (discipline IN ('speech','special_instruction','physical_therapy','occupational_therapy')),
                asked_by text NOT NULL CHECK (length(asked_by) BETWEEN 2 AND 200),
                asked_on date NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 12 AND 500),
                current_delivery text NOT NULL CHECK (length(current_delivery) BETWEEN 3 AND 500),
                requested text NOT NULL CHECK (length(requested) BETWEEN 3 AND 500),
                weekly_visits integer CHECK (weekly_visits BETWEEN 0 AND 14),
                family_priority text NOT NULL CHECK (length(family_priority) BETWEEN 3 AND 300),
                wanted_from date NOT NULL CHECK (wanted_from>=asked_on),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                CHECK ((kind='supplemental_evaluation')=(service_id IS NULL) AND (kind='supplemental_evaluation')=(discipline IS NOT NULL)),
                CHECK ((kind='frequency')=(weekly_visits IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,plan_id,plan_version) REFERENCES plan(agency_id,case_id,id,version),
                FOREIGN KEY(agency_id,case_id,service_id) REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE plan_change_step(
                agency_id text NOT NULL,
                request_id text NOT NULL,
                step text NOT NULL CHECK (step IN ('submitted','pending','returned','denied','approved','family_informed')),
                case_id text NOT NULL,
                occurred_on date NOT NULL,
                reference text CHECK (length(reference) BETWEEN 1 AND 200),
                note text CHECK (length(note) BETWEEN 12 AND 500),
                rights_follow_up text CHECK (length(rights_follow_up) BETWEEN 12 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,request_id,step),
                CHECK (step NOT IN ('submitted','approved') OR reference IS NOT NULL),
                CHECK (step NOT IN ('returned','denied') OR note IS NOT NULL AND rights_follow_up IS NOT NULL),
                CHECK (step<>'family_informed' OR note IS NOT NULL),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES plan_change_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['plan_change_request','plan_change_step'] LOOP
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

            -- The steps that may follow those already recorded for one request.
            CREATE FUNCTION eisc_plan_change_next(p_done text[])
            RETURNS text[] LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN NOT 'submitted'=ANY(p_done) THEN ARRAY['submitted']
                    WHEN 'approved'=ANY(p_done) OR 'family_informed'=ANY(p_done) THEN ARRAY[]::text[]
                    WHEN 'returned'=ANY(p_done) OR 'denied'=ANY(p_done) THEN ARRAY['family_informed']
                    WHEN 'pending'=ANY(p_done) THEN ARRAY['returned','denied','approved']
                    ELSE ARRAY['pending','returned','denied','approved'] END;
            $$;

            -- What a request still waits for: a decision, telling the family, or the official change.
            CREATE FUNCTION eisc_plan_change_waiting(p_done text[])
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN 'approved'=ANY(p_done) THEN 'plan_change_official'
                    WHEN 'family_informed'=ANY(p_done) THEN NULL
                    WHEN 'returned'=ANY(p_done) OR 'denied'=ANY(p_done) THEN 'plan_change_rights'
                    ELSE 'plan_change_decision' END;
            $$;

            CREATE FUNCTION eisc_plan_change_status(p_done text[])
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT coalesce((SELECT s FROM unnest(ARRAY['approved','denied','returned','pending','submitted']) s WHERE s=ANY(p_done) LIMIT 1),'requested');
            $$;

            CREATE FUNCTION eisc_plan_change_current(p_agency text,p_case text)
            RETURNS public.plan LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT p.* FROM public.plan p WHERE p.agency_id=p_agency AND p.case_id=p_case ORDER BY p.version DESC,p.created_at DESC LIMIT 1;
            $$;

            CREATE FUNCTION eisc_plan_change_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_document_access(p_agency,p_actor,p_case)),
                cur AS (SELECT * FROM public.eisc_plan_change_current(p_agency,p_case) p WHERE p.id IS NOT NULL),
                r AS (SELECT q.*,ARRAY(SELECT s.step FROM public.plan_change_step s WHERE s.agency_id=q.agency_id AND s.request_id=q.id) AS done
                    FROM public.plan_change_request q WHERE q.agency_id=p_agency AND q.case_id=p_case),
                w AS (SELECT me.is_open AND c.assigned_coordinator_id=p_actor AND public.eisc_plan_entry_access(p_agency,p_actor,p_case)
                    AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                        AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())) AS records
                    FROM public."case" c CROSS JOIN me WHERE c.agency_id=p_agency AND c.id=p_case)
                SELECT jsonb_build_object('caseId',c.id,'hasAccess',true,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,'records',w.records,
                    'plan',(SELECT jsonb_build_object('id',cur.id,'version',cur.version,'effectiveFrom',cur.effective_from,'effectiveTo',cur.effective_to) FROM cur),
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline,'frequency',s.frequency,
                            'minutes',s.duration_minutes,'mode',s.mode,
                            'authorization',(SELECT jsonb_build_object('id',a.id,'version',a.version,'startsOn',a.start_date,'endsOn',a.end_date,'units',a.balance_units)
                                FROM public."authorization" a WHERE a.agency_id=s.agency_id AND a.id=s.authorization_id AND a.version=s.authorization_version))
                            ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s JOIN cur ON s.plan_id=cur.id AND s.plan_version=cur.version
                        WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.discipline<>'service_coordination'),
                    'requests',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'kind',r.kind,'serviceId',r.service_id,
                            'discipline',coalesce(r.discipline,(SELECT s.discipline FROM public.service s WHERE s.agency_id=r.agency_id AND s.id=r.service_id)),
                            'planVersion',r.plan_version,'askedBy',r.asked_by,'askedOn',r.asked_on,'reason',r.reason,'currentDelivery',r.current_delivery,
                            'requested',r.requested,'weeklyVisits',r.weekly_visits,'familyPriority',r.family_priority,'wantedFrom',r.wanted_from,
                            'enteredBy',r.entered_by,'enteredAt',r.created_at,'status',public.eisc_plan_change_status(r.done),
                            'waitingFor',public.eisc_plan_change_waiting(r.done),
                            'open',NOT ('approved'=ANY(r.done) OR 'family_informed'=ANY(r.done)),
                            'next',CASE WHEN w.records THEN to_jsonb(public.eisc_plan_change_next(r.done)) ELSE '[]'::jsonb END,
                            'steps',(SELECT coalesce(jsonb_agg(jsonb_build_object('step',s.step,'occurredOn',s.occurred_on,'reference',s.reference,'note',s.note,
                                    'rightsFollowUp',s.rights_follow_up,'by',s.entered_by,'at',s.created_at) ORDER BY s.created_at),'[]'::jsonb)
                                FROM public.plan_change_step s WHERE s.agency_id=r.agency_id AND s.request_id=r.id))
                        ORDER BY r.created_at DESC,r.id),'[]'::jsonb) FROM r))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me CROSS JOIN w
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            -- Coordinators with access to plans and supervisors who review documents read the changes.
            CREATE FUNCTION eisc_plan_change_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                IF NOT public.eisc_plan_entry_access(a,p_actor,p_case) THEN RETURN jsonb_build_object('caseId',p_case,'hasAccess',false); END IF;
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- The coordinator of the case, with access to plans.
            CREATE FUNCTION eisc_plan_change_writer(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date,OUT referral date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                SELECT m.is_open,m.today INTO is_open,today FROM public.eisc_document_access(p_agency,p_actor,p_case) m;
                SELECT c.referral_date INTO referral FROM public."case" c
                    WHERE c.agency_id=p_agency AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                    AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                THEN RAISE EXCEPTION 'Coordinator of the case with access to plans required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_plan_change_add(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; cur public.plan; saved public.plan_change_request%ROWTYPE;
                v_id text:=p_body->>'id'; v_kind text:=p_body->>'kind'; v_service text:=nullif(p_body->>'serviceId','');
                v_discipline text:=nullif(p_body->>'discipline',''); v_visits integer; v_asked date; v_wanted date;
                v_by text:=btrim(coalesce(p_body->>'askedBy','')); v_reason text:=btrim(coalesce(p_body->>'reason',''));
                v_current text:=btrim(coalesce(p_body->>'currentDelivery','')); v_requested text:=btrim(coalesce(p_body->>'requested',''));
                v_priority text:=btrim(coalesce(p_body->>'familyPriority',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                cur:=public.eisc_plan_change_current(a,p_case);
                BEGIN
                    v_visits:=(p_body->>'weeklyVisits')::integer; v_asked:=(p_body->>'askedOn')::date; v_wanted:=(p_body->>'wantedFrom')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid change request' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_kind,'') NOT IN ('frequency','provider','setting','supplemental_evaluation')
                    OR (v_kind='supplemental_evaluation') <> (v_service IS NULL) OR (v_kind='supplemental_evaluation') <> (v_discipline IS NOT NULL)
                    OR v_discipline NOT IN ('speech','special_instruction','physical_therapy','occupational_therapy')
                    OR (v_kind='frequency') <> (v_visits IS NOT NULL) OR v_visits NOT BETWEEN 0 AND 14
                    OR length(v_by) NOT BETWEEN 2 AND 200 OR length(v_reason) NOT BETWEEN 12 AND 500 OR length(v_current) NOT BETWEEN 3 AND 500
                    OR length(v_requested) NOT BETWEEN 3 AND 500 OR length(v_priority) NOT BETWEEN 3 AND 300
                    OR v_asked IS NULL OR v_asked>me.today OR v_asked<me.referral OR v_wanted IS NULL OR v_wanted<v_asked
                    OR v_service IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.service s WHERE s.agency_id=a AND s.case_id=p_case AND s.id=v_service
                        AND s.plan_id=cur.id AND s.plan_version=cur.version AND s.discipline<>'service_coordination')
                THEN RAISE EXCEPTION 'Invalid change request' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.plan_change_request x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.kind,saved.discipline,saved.asked_by,saved.asked_on,saved.reason,saved.current_delivery,
                        saved.requested,saved.weekly_visits,saved.family_priority,saved.wanted_from,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_kind,v_discipline,v_by,v_asked,v_reason,v_current,v_requested,v_visits,v_priority,v_wanted,p_actor)
                    THEN RAISE EXCEPTION 'change_request_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF cur.id IS NULL THEN RAISE EXCEPTION 'change_no_plan' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan_change_request x WHERE x.agency_id=a AND x.case_id=p_case
                        AND x.service_id IS NOT DISTINCT FROM v_service AND x.discipline IS NOT DISTINCT FROM v_discipline
                        AND NOT EXISTS (SELECT 1 FROM public.plan_change_step s WHERE s.agency_id=x.agency_id AND s.request_id=x.id
                            AND s.step IN ('returned','denied','approved')))
                THEN RAISE EXCEPTION 'change_request_open' USING ERRCODE='23514'; END IF;
                INSERT INTO public.plan_change_request(agency_id,id,case_id,plan_id,plan_version,service_id,kind,discipline,asked_by,asked_on,reason,
                    current_delivery,requested,weekly_visits,family_priority,wanted_from,entered_by,created_at)
                VALUES(a,v_id,p_case,cur.id,cur.version,v_service,v_kind,v_discipline,v_by,v_asked,v_reason,v_current,v_requested,v_visits,v_priority,
                    v_wanted,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_change_requested','plan_change_request',v_id,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- Records one step of a request: its routing, the decision, or that the family was told.
            CREATE FUNCTION eisc_plan_change_record(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; req public.plan_change_request%ROWTYPE;
                saved public.plan_change_step%ROWTYPE; v_step text:=p_body->>'step'; v_on date;
                v_reference text:=nullif(btrim(coalesce(p_body->>'reference','')),''); v_note text:=nullif(btrim(coalesce(p_body->>'note','')),'');
                v_rights text:=nullif(btrim(coalesce(p_body->>'rightsFollowUp','')),'');
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO req FROM public.plan_change_request x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_request;
                IF NOT FOUND THEN RAISE EXCEPTION 'Change request unavailable' USING ERRCODE='42501'; END IF;
                BEGIN v_on:=(p_body->>'occurredOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid change step' USING ERRCODE='22023'; END;
                IF coalesce(v_step,'') NOT IN ('submitted','pending','returned','denied','approved','family_informed')
                    OR v_on IS NULL OR v_on>me.today OR v_on<req.asked_on OR length(v_reference)>200
                    OR length(v_note) NOT BETWEEN 12 AND 500 OR length(v_rights) NOT BETWEEN 12 AND 500
                    OR v_step IN ('submitted','approved') AND v_reference IS NULL
                    OR v_step IN ('returned','denied') AND (v_note IS NULL OR v_rights IS NULL)
                    OR v_step='family_informed' AND v_note IS NULL
                THEN RAISE EXCEPTION 'Invalid change step' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.plan_change_step s WHERE s.agency_id=a AND s.request_id=p_request AND s.step=v_step;
                IF FOUND THEN
                    IF (saved.occurred_on,saved.reference,saved.note,saved.rights_follow_up) IS DISTINCT FROM (v_on,v_reference,v_note,v_rights)
                    THEN RAISE EXCEPTION 'change_step_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF NOT v_step=ANY(public.eisc_plan_change_next(ARRAY(SELECT s.step FROM public.plan_change_step s
                    WHERE s.agency_id=a AND s.request_id=p_request)))
                THEN RAISE EXCEPTION 'change_out_of_order' USING ERRCODE='23514'; END IF;
                INSERT INTO public.plan_change_step(agency_id,request_id,step,case_id,occurred_on,reference,note,rights_follow_up,entered_by,created_at)
                VALUES(a,p_request,v_step,p_case,v_on,v_reference,v_note,v_rights,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_change_step','plan_change_request',p_request,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- What the coordinator's queue shows: each request of an open case of theirs that waits for something.
            CREATE FUNCTION eisc_plan_change_attention(p_actor text)
            RETURNS TABLE(case_id text,service_id text,kind text,due_on date)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT q.case_id,q.service_id,w.kind,q.wanted_from
                FROM public.plan_change_request q
                JOIN public."case" c ON c.agency_id=q.agency_id AND c.id=q.case_id AND c.status='open' AND c.assigned_coordinator_id=p_actor
                CROSS JOIN LATERAL (SELECT public.eisc_plan_change_waiting(ARRAY(SELECT s.step FROM public.plan_change_step s
                    WHERE s.agency_id=q.agency_id AND s.request_id=q.id)) AS kind) w
                WHERE q.agency_id=public.eisc_delegated_work_runtime_agency() AND w.kind IS NOT NULL
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=q.agency_id AND x.case_id=q.case_id AND x.agency_user_id=p_actor
                    AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                ORDER BY q.case_id,q.created_at;
            $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'plan_change_request',x.id,to_jsonb(x) FROM public.plan_change_request x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'plan_change_step',x.request_id||':'||x.step,to_jsonb(x) FROM public.plan_change_step x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname LIKE 'eisc\_plan\_change\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
