using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Reviews of the plan, progress reports, and what was done after a consent was withdrawn. The six-month and yearly
// reviews are worked back from the plan's end and reach the queues 30 days before, late from 14. A withdrawal of
// consent asks the coordinator, the same day, to follow up on the service it covered.
[DbContext(typeof(EiscDbContext))]
[Migration("20270115100000_PlanFollowUp")]
public sealed class PlanFollowUp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE plan_review_step(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                plan_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('six_month','annual')),
                due_on date NOT NULL,
                step text NOT NULL CHECK (step IN ('booked','held')),
                occurred_on date NOT NULL,
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,plan_id,kind,due_on,step),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE progress_report_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                asked_of text NOT NULL CHECK (length(asked_of) BETWEEN 2 AND 200),
                asked_on date NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,service_id) REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE progress_report_receipt(
                agency_id text NOT NULL,
                report_id text NOT NULL,
                case_id text NOT NULL,
                received_on date NOT NULL,
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,report_id),
                FOREIGN KEY(agency_id,case_id,report_id) REFERENCES progress_report_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE consent_withdrawal_follow_up(
                agency_id text NOT NULL,
                consent_id text NOT NULL,
                consent_version integer NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                done_on date NOT NULL,
                actions text[] NOT NULL CHECK (cardinality(actions) BETWEEN 1 AND 3
                    AND actions <@ ARRAY['provider_told','visits_stopped','family_told']),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,consent_id,consent_version),
                FOREIGN KEY(agency_id,consent_id,consent_version) REFERENCES consent(agency_id,id,version),
                FOREIGN KEY(agency_id,case_id,service_id) REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['plan_review_step','progress_report_request','progress_report_receipt','consent_withdrawal_follow_up'] LOOP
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

            CREATE FUNCTION eisc_follow_up_today(p_agency text) RETURNS date
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date FROM public.agency g WHERE g.id=p_agency;
            $$;

            -- The reviews of the current plan: the yearly one on its last day, the six-month one six months before.
            CREATE FUNCTION eisc_follow_up_reviews(p_agency text,p_case text)
            RETURNS TABLE(plan_id text,kind text,due_on date,booked_on date,held_on date,status text)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH cur AS (SELECT * FROM public.eisc_plan_change_current(p_agency,p_case) p WHERE p.id IS NOT NULL AND p.effective_to IS NOT NULL),
                due AS (SELECT cur.id AS plan_id,k.kind,k.due_on FROM cur CROSS JOIN LATERAL (VALUES ('annual',cur.effective_to),
                        ('six_month',(cur.effective_to-interval '6 months')::date)) k(kind,due_on)
                    WHERE k.kind='annual' OR k.due_on>cur.effective_from),
                done AS (SELECT due.*,
                    (SELECT s.occurred_on FROM public.plan_review_step s WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.plan_id=due.plan_id
                        AND s.kind=due.kind AND s.due_on=due.due_on AND s.step='booked') AS booked_on,
                    (SELECT s.occurred_on FROM public.plan_review_step s WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.plan_id=due.plan_id
                        AND s.kind=due.kind AND s.due_on=due.due_on AND s.step='held') AS held_on FROM due)
                SELECT d.plan_id,d.kind,d.due_on,d.booked_on,d.held_on,CASE WHEN d.held_on IS NOT NULL THEN 'held'
                    WHEN d.booked_on IS NOT NULL THEN 'booked' WHEN d.due_on-public.eisc_follow_up_today(p_agency)<=14 THEN 'late'
                    WHEN d.due_on-public.eisc_follow_up_today(p_agency)<=30 THEN 'due' ELSE 'later' END
                FROM done d ORDER BY d.due_on;
            $$;

            -- Withdrawn consents of the case, newest version of each, and what was done after.
            CREATE FUNCTION eisc_follow_up_withdrawals(p_agency text,p_case text)
            RETURNS TABLE(consent_id text,consent_version integer,service_id text,purpose text,withdrawn_on date,recorded_on date,follow_up jsonb)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT c.id,c.version,c.service_id,c.purpose,(c.revoked_at AT TIME ZONE g.iana_tz)::date,(c.created_at AT TIME ZONE g.iana_tz)::date,
                    (SELECT jsonb_build_object('doneOn',f.done_on,'actions',to_jsonb(f.actions),'note',f.note,'by',f.entered_by,'at',f.created_at)
                        FROM public.consent_withdrawal_follow_up f WHERE f.agency_id=c.agency_id AND f.consent_id=c.id AND f.consent_version=c.version)
                FROM (SELECT DISTINCT ON (x.id) x.* FROM public.consent x WHERE x.agency_id=p_agency AND x.case_id=p_case ORDER BY x.id,x.version DESC) c
                JOIN public.agency g ON g.id=c.agency_id
                WHERE c.revoked_at IS NOT NULL ORDER BY c.created_at,c.id;
            $$;

            CREATE FUNCTION eisc_follow_up_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_document_access(p_agency,p_actor,p_case)),
                w AS (SELECT me.is_open AND c.assigned_coordinator_id=p_actor
                        AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                            AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())) AS records,
                    public.eisc_consent_entry_access(p_agency,p_actor,p_case) AS consents,
                    me.is_open AND c.assigned_coordinator_id=p_actor AND public.eisc_consent_entry_access(p_agency,p_actor,p_case) AS follows
                    FROM public."case" c CROSS JOIN me WHERE c.agency_id=p_agency AND c.id=p_case)
                SELECT jsonb_build_object('caseId',c.id,'hasAccess',true,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,
                    'records',w.records,'followsConsent',w.follows,
                    'plan',(SELECT jsonb_build_object('id',p.id,'version',p.version,'effectiveFrom',p.effective_from,'effectiveTo',p.effective_to)
                        FROM public.eisc_plan_change_current(p_agency,p_case) p WHERE p.id IS NOT NULL),
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline) ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s JOIN public.eisc_plan_change_current(p_agency,p_case) p ON s.plan_id=p.id AND s.plan_version=p.version
                        WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.discipline<>'service_coordination'),
                    'reviews',(SELECT coalesce(jsonb_agg(jsonb_build_object('planId',r.plan_id,'kind',r.kind,'dueOn',r.due_on,'bookedOn',r.booked_on,
                            'heldOn',r.held_on,'status',r.status,
                            'steps',(SELECT coalesce(jsonb_agg(jsonb_build_object('step',s.step,'occurredOn',s.occurred_on,'note',s.note,'by',s.entered_by,
                                'at',s.created_at) ORDER BY s.created_at),'[]'::jsonb) FROM public.plan_review_step s WHERE s.agency_id=p_agency
                                AND s.case_id=p_case AND s.plan_id=r.plan_id AND s.kind=r.kind AND s.due_on=r.due_on)) ORDER BY r.due_on),'[]'::jsonb)
                        FROM public.eisc_follow_up_reviews(p_agency,p_case) r),
                    'reports',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',q.id,'serviceId',q.service_id,'discipline',s.discipline,'askedOf',q.asked_of,
                            'askedOn',q.asked_on,'reason',q.reason,'enteredBy',q.entered_by,'status',CASE WHEN r.report_id IS NULL THEN 'asked' ELSE 'received' END,
                            'receivedOn',r.received_on,'receivedNote',r.note) ORDER BY q.asked_on DESC,q.id),'[]'::jsonb)
                        FROM public.progress_report_request q JOIN public.service s ON s.agency_id=q.agency_id AND s.id=q.service_id
                        LEFT JOIN public.progress_report_receipt r ON r.agency_id=q.agency_id AND r.report_id=q.id
                        WHERE q.agency_id=p_agency AND q.case_id=p_case),
                    'withdrawals',(SELECT coalesce(jsonb_agg(jsonb_build_object('consentId',x.consent_id,'serviceId',x.service_id,'discipline',s.discipline,
                            'purpose',x.purpose,'withdrawnOn',x.withdrawn_on,'recordedOn',x.recorded_on,'followUp',x.follow_up) ORDER BY x.recorded_on,x.consent_id),'[]'::jsonb)
                        FROM public.eisc_follow_up_withdrawals(p_agency,p_case) x JOIN public.service s ON s.agency_id=p_agency AND s.id=x.service_id
                        WHERE w.consents))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me CROSS JOIN w
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            -- Without access to the case, the page says so instead of failing.
            CREATE FUNCTION eisc_follow_up_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                BEGIN
                    PERFORM public.eisc_document_access(a,p_actor,p_case);
                EXCEPTION WHEN insufficient_privilege THEN RETURN jsonb_build_object('caseId',p_case,'hasAccess',false);
                END;
                RETURN public.eisc_follow_up_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_follow_up_review(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; r record; saved public.plan_review_step%ROWTYPE;
                v_id text:=p_body->>'id'; v_kind text:=p_body->>'kind'; v_step text:=p_body->>'step'; v_on date;
                v_note text:=nullif(btrim(coalesce(p_body->>'note','')),''); v_from date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'occurredOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid review' USING ERRCODE='22023'; END;
                SELECT * INTO r FROM public.eisc_follow_up_reviews(a,p_case) x WHERE x.kind=v_kind;
                SELECT p.effective_from INTO v_from FROM public.eisc_plan_change_current(a,p_case) p;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_step,'') NOT IN ('booked','held') OR r.kind IS NULL OR v_on IS NULL
                    OR v_on<v_from OR (v_step='held' AND (v_on>me.today OR v_on<coalesce(r.booked_on,v_on)))
                    OR (v_note IS NOT NULL AND length(v_note) NOT BETWEEN 3 AND 500)
                THEN RAISE EXCEPTION 'Invalid review' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.plan_review_step x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.plan_id,saved.kind,saved.due_on,saved.step,saved.occurred_on,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,r.plan_id,v_kind,r.due_on,v_step,v_on,v_note,p_actor)
                    THEN RAISE EXCEPTION 'review_step_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_follow_up_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF (v_step='booked' AND r.booked_on IS NOT NULL) OR (v_step='held' AND r.held_on IS NOT NULL)
                THEN RAISE EXCEPTION 'review_step_recorded' USING ERRCODE='23514'; END IF;
                IF v_step='held' AND r.booked_on IS NULL THEN RAISE EXCEPTION 'review_not_booked' USING ERRCODE='23514'; END IF;
                INSERT INTO public.plan_review_step(agency_id,id,case_id,plan_id,kind,due_on,step,occurred_on,note,entered_by,created_at)
                VALUES(a,v_id,p_case,r.plan_id,v_kind,r.due_on,v_step,v_on,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_review_step','plan_review_step',v_id,to_jsonb(saved));
                RETURN public.eisc_follow_up_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_follow_up_report(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.progress_report_request%ROWTYPE;
                v_id text:=p_body->>'id'; v_service text:=p_body->>'serviceId'; v_of text:=btrim(coalesce(p_body->>'askedOf',''));
                v_reason text:=btrim(coalesce(p_body->>'reason','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'askedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid report' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_of) NOT BETWEEN 2 AND 200 OR length(v_reason) NOT BETWEEN 3 AND 500
                    OR NOT EXISTS (SELECT 1 FROM public.service s WHERE s.agency_id=a AND s.case_id=p_case AND s.id=v_service AND s.discipline<>'service_coordination')
                THEN RAISE EXCEPTION 'Invalid report' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.progress_report_request x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.asked_of,saved.asked_on,saved.reason,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_of,v_on,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'report_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_follow_up_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.progress_report_request(agency_id,id,case_id,service_id,asked_of,asked_on,reason,entered_by,created_at)
                VALUES(a,v_id,p_case,v_service,v_of,v_on,v_reason,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'progress_report_request','progress_report_request',v_id,to_jsonb(saved));
                RETURN public.eisc_follow_up_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_follow_up_receipt(p_actor text,p_case text,p_report text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; q public.progress_report_request%ROWTYPE;
                saved public.progress_report_receipt%ROWTYPE; v_note text:=btrim(coalesce(p_body->>'note','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO q FROM public.progress_report_request x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_report;
                IF NOT FOUND THEN RAISE EXCEPTION 'Report of this case required' USING ERRCODE='42501'; END IF;
                BEGIN v_on:=(p_body->>'receivedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END;
                IF v_on IS NULL OR v_on<q.asked_on OR v_on>me.today OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.progress_report_receipt x WHERE x.agency_id=a AND x.report_id=p_report;
                IF FOUND THEN
                    IF (saved.received_on,saved.note,saved.entered_by) IS DISTINCT FROM (v_on,v_note,p_actor)
                    THEN RAISE EXCEPTION 'report_received' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_follow_up_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.progress_report_receipt(agency_id,report_id,case_id,received_on,note,entered_by,created_at)
                VALUES(a,p_report,p_case,v_on,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'progress_report_receipt','progress_report_request',p_report,to_jsonb(saved));
                RETURN public.eisc_follow_up_view(a,p_actor,p_case);
            END $$;

            -- What the coordinator did after the family withdrew a consent.
            CREATE FUNCTION eisc_follow_up_withdrawal(p_actor text,p_case text,p_consent text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; x record; saved public.consent_withdrawal_follow_up%ROWTYPE;
                v_note text:=btrim(coalesce(p_body->>'note','')); v_on date; v_actions text[];
            BEGIN
                SELECT * INTO me FROM public.eisc_consent_entry_writer(a,p_actor,p_case);
                SELECT * INTO x FROM public.eisc_follow_up_withdrawals(a,p_case) w WHERE w.consent_id=p_consent;
                IF NOT FOUND THEN RAISE EXCEPTION 'Withdrawn consent of this case required' USING ERRCODE='42501'; END IF;
                BEGIN
                    v_on:=(p_body->>'doneOn')::date;
                    v_actions:=ARRAY(SELECT DISTINCT e FROM jsonb_array_elements_text(p_body->'actions') e ORDER BY e);
                EXCEPTION WHEN data_exception OR invalid_parameter_value THEN RAISE EXCEPTION 'Invalid follow-up' USING ERRCODE='22023'; END;
                IF v_on IS NULL OR v_on<x.withdrawn_on OR v_on>me.today OR length(v_note) NOT BETWEEN 3 AND 500 OR coalesce(cardinality(v_actions),0)=0
                    OR NOT v_actions <@ ARRAY['provider_told','visits_stopped','family_told']
                THEN RAISE EXCEPTION 'Invalid follow-up' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.consent_withdrawal_follow_up f WHERE f.agency_id=a AND f.consent_id=p_consent AND f.consent_version=x.consent_version;
                IF FOUND THEN
                    IF (saved.done_on,saved.actions,saved.note,saved.entered_by) IS DISTINCT FROM (v_on,v_actions,v_note,p_actor)
                    THEN RAISE EXCEPTION 'follow_up_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_follow_up_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.consent_withdrawal_follow_up(agency_id,consent_id,consent_version,case_id,service_id,done_on,actions,note,entered_by,created_at)
                VALUES(a,p_consent,x.consent_version,p_case,x.service_id,v_on,v_actions,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'consent_withdrawal_follow_up','consent',p_consent,to_jsonb(saved));
                RETURN public.eisc_follow_up_view(a,p_actor,p_case);
            END $$;

            -- The coordinator's queue: reviews from 30 days out (late from 14), a review whose date passed without its
            -- outcome, and a withdrawn consent without its follow-up, due the day it was recorded.
            CREATE FUNCTION eisc_follow_up_attention(p_actor text)
            RETURNS TABLE(case_id text,service_id text,kind text,priority text,due_on date)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                WITH mine AS (SELECT c.agency_id,c.id FROM public."case" c WHERE c.agency_id=public.eisc_delegated_work_runtime_agency()
                    AND c.status='open' AND c.assigned_coordinator_id=p_actor),
                today AS (SELECT public.eisc_follow_up_today(public.eisc_delegated_work_runtime_agency()) AS d)
                SELECT m.id,NULL::text,CASE WHEN r.status='booked' THEN 'plan_review_record' ELSE 'plan_review_due' END,
                    CASE r.status WHEN 'late' THEN 'overdue' WHEN 'due' THEN 'upcoming' ELSE 'review' END,
                    CASE WHEN r.status='booked' THEN r.booked_on ELSE r.due_on END
                FROM mine m CROSS JOIN today CROSS JOIN LATERAL public.eisc_follow_up_reviews(m.agency_id,m.id) r
                WHERE (r.status IN ('due','late') OR (r.status='booked' AND r.booked_on<today.d))
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=m.id AND x.agency_user_id=p_actor
                    AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                UNION ALL
                SELECT m.id,w.service_id,'consent_withdrawn',CASE WHEN w.recorded_on>=today.d THEN 'due_today' ELSE 'overdue' END,w.recorded_on
                FROM mine m CROSS JOIN today CROSS JOIN LATERAL public.eisc_follow_up_withdrawals(m.agency_id,m.id) w
                WHERE w.follow_up IS NULL AND public.eisc_consent_entry_access(m.agency_id,p_actor,m.id);
            $$;

            -- Reviews that reach the supervisor's document review list.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_document_cases(text)'::regprocedure); v_new text;
            BEGIN
                v_new:=replace(v_old,'''names'',(SELECT count(*)','''reviews'',(SELECT count(*) FROM public.eisc_follow_up_reviews(c.agency_id,c.id) r WHERE c.status=''open'' AND r.status IN (''due'',''late'')),''reviewsLate'',(SELECT count(*) FROM public.eisc_follow_up_reviews(c.agency_id,c.id) r WHERE c.status=''open'' AND r.status=''late''),''names'',(SELECT count(*)');
                IF v_new=v_old THEN RAISE EXCEPTION 'The document review list has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'plan_review_step',x.id,to_jsonb(x) FROM public.plan_review_step x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'progress_report_request',x.id,to_jsonb(x) FROM public.progress_report_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'progress_report_receipt',x.report_id,to_jsonb(x) FROM public.progress_report_receipt x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'consent_withdrawal_follow_up',x.consent_id||':'||x.consent_version,to_jsonb(x) FROM public.consent_withdrawal_follow_up x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname LIKE 'eisc\_follow\_up\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
