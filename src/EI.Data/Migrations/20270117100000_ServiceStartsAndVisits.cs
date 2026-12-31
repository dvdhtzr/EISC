using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// For each service of the plan: the start-status form as a draft and then filed with its receipt, once the first
// visit is verified (guide case EI-09); provider leave that is planned and has not begun (EI-07); missed visits and
// the make-up visit for each, and a reported resumption, which makes nothing up by itself (EI-11).
[DbContext(typeof(EiscDbContext))]
[Migration("20270117100000_ServiceStartsAndVisits")]
public sealed class ServiceStartsAndVisits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE service_start_status(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                step text NOT NULL CHECK (step IN ('draft','filed')),
                occurred_on date NOT NULL,
                reference text CHECK (reference IS NULL OR length(reference) BETWEEN 1 AND 200),
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,service_id,step),
                CHECK ((step='filed')=(reference IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE provider_leave(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                provider text NOT NULL CHECK (length(provider) BETWEEN 2 AND 200),
                starts_on date NOT NULL,
                ends_on date CHECK (ends_on IS NULL OR ends_on>=starts_on),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE service_visit_missed(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                missed_on date NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                UNIQUE(agency_id,service_id,missed_on),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE service_visit_make_up(
                agency_id text NOT NULL,
                missed_id text NOT NULL,
                case_id text NOT NULL,
                held_on date NOT NULL,
                reference text NOT NULL CHECK (length(reference) BETWEEN 1 AND 200),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,missed_id),
                FOREIGN KEY(agency_id,case_id,missed_id) REFERENCES service_visit_missed(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE service_resumption(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                resumed_on date NOT NULL,
                reported_by text NOT NULL CHECK (length(reported_by) BETWEEN 2 AND 200),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['service_start_status','provider_leave','service_visit_missed','service_visit_make_up','service_resumption'] LOOP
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

            -- Where each service of the current plan stands.
            CREATE FUNCTION eisc_service_visits_state(p_agency text,p_case text)
            RETURNS TABLE(service_id text,discipline text,first_visit_on date,draft_on date,filed_on date,missed integer,made_up integer,first_missed_on date)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT s.id,s.discipline,s.first_visit_on,
                    (SELECT x.occurred_on FROM public.service_start_status x WHERE x.agency_id=s.agency_id AND x.service_id=s.id AND x.step='draft'),
                    (SELECT x.occurred_on FROM public.service_start_status x WHERE x.agency_id=s.agency_id AND x.service_id=s.id AND x.step='filed'),
                    (SELECT count(*)::integer FROM public.service_visit_missed v WHERE v.agency_id=s.agency_id AND v.service_id=s.id),
                    (SELECT count(*)::integer FROM public.service_visit_missed v JOIN public.service_visit_make_up u
                        ON u.agency_id=v.agency_id AND u.missed_id=v.id WHERE v.agency_id=s.agency_id AND v.service_id=s.id),
                    (SELECT min(v.missed_on) FROM public.service_visit_missed v WHERE v.agency_id=s.agency_id AND v.service_id=s.id
                        AND NOT EXISTS (SELECT 1 FROM public.service_visit_make_up u WHERE u.agency_id=v.agency_id AND u.missed_id=v.id))
                FROM public.service s JOIN public.eisc_plan_change_current(p_agency,p_case) p ON s.plan_id=p.id AND s.plan_version=p.version
                WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.discipline<>'service_coordination'
                ORDER BY s.discipline,s.id;
            $$;

            CREATE FUNCTION eisc_service_visits_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_document_access(p_agency,p_actor,p_case)),
                w AS (SELECT me.is_open AND c.assigned_coordinator_id=p_actor
                        AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                            AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())) AS records
                    FROM public."case" c CROSS JOIN me WHERE c.agency_id=p_agency AND c.id=p_case)
                SELECT jsonb_build_object('caseId',c.id,'hasAccess',true,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,'records',w.records,
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',v.service_id,'discipline',v.discipline,'firstVisitOn',v.first_visit_on,
                            'startStatus',CASE WHEN v.filed_on IS NOT NULL THEN 'filed' WHEN v.draft_on IS NOT NULL THEN 'draft' ELSE 'none' END,
                            'canFile',v.first_visit_on IS NOT NULL,
                            'startSteps',(SELECT coalesce(jsonb_agg(jsonb_build_object('step',x.step,'occurredOn',x.occurred_on,'reference',x.reference,'note',x.note,
                                'by',x.entered_by,'at',x.created_at) ORDER BY x.created_at),'[]'::jsonb)
                                FROM public.service_start_status x WHERE x.agency_id=p_agency AND x.service_id=v.service_id),
                            'leave',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',l.id,'provider',l.provider,'startsOn',l.starts_on,'endsOn',l.ends_on,
                                'note',l.note,'status',CASE WHEN l.starts_on>me.today THEN 'planned' WHEN l.ends_on IS NOT NULL AND l.ends_on<me.today THEN 'ended'
                                    ELSE 'begun' END,'by',l.entered_by,'at',l.created_at) ORDER BY l.starts_on,l.id),'[]'::jsonb)
                                FROM public.provider_leave l WHERE l.agency_id=p_agency AND l.service_id=v.service_id),
                            'missed',v.missed,'madeUp',v.made_up,
                            'visits',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',m.id,'missedOn',m.missed_on,'reason',m.reason,'by',m.entered_by,
                                'makeUp',(SELECT jsonb_build_object('heldOn',u.held_on,'reference',u.reference,'by',u.entered_by,'at',u.created_at)
                                    FROM public.service_visit_make_up u WHERE u.agency_id=m.agency_id AND u.missed_id=m.id)) ORDER BY m.missed_on),'[]'::jsonb)
                                FROM public.service_visit_missed m WHERE m.agency_id=p_agency AND m.service_id=v.service_id),
                            'resumptions',(SELECT coalesce(jsonb_agg(jsonb_build_object('resumedOn',r.resumed_on,'reportedBy',r.reported_by,'note',r.note,
                                'by',r.entered_by,'at',r.created_at) ORDER BY r.resumed_on,r.id),'[]'::jsonb)
                                FROM public.service_resumption r WHERE r.agency_id=p_agency AND r.service_id=v.service_id))
                        ORDER BY v.discipline,v.service_id),'[]'::jsonb) FROM public.eisc_service_visits_state(p_agency,p_case) v))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me CROSS JOIN w
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_service_visits_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- The start-status form: a draft, then filed with its receipt once the first visit is verified.
            CREATE FUNCTION eisc_service_visits_start(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v record; saved public.service_start_status%ROWTYPE;
                v_id text:=p_body->>'id'; v_service text:=p_body->>'serviceId'; v_step text:=p_body->>'step'; v_on date;
                v_reference text:=nullif(btrim(coalesce(p_body->>'reference','')),''); v_note text:=nullif(btrim(coalesce(p_body->>'note','')),'');
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'occurredOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid start status' USING ERRCODE='22023'; END;
                SELECT * INTO v FROM public.eisc_service_visits_state(a,p_case) s WHERE s.service_id=v_service;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v.service_id IS NULL OR coalesce(v_step,'') NOT IN ('draft','filed') OR v_on IS NULL
                    OR v_on>me.today OR v_on<me.referral OR (v_step='filed')<>(v_reference IS NOT NULL) OR length(v_reference)>200
                    OR (v_note IS NOT NULL AND length(v_note) NOT BETWEEN 3 AND 500)
                THEN RAISE EXCEPTION 'Invalid start status' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_start_status x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.step,saved.occurred_on,saved.reference,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_step,v_on,v_reference,v_note,p_actor)
                    THEN RAISE EXCEPTION 'start_status_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF (v_step='draft' AND v.draft_on IS NOT NULL) OR (v_step='filed' AND v.filed_on IS NOT NULL)
                THEN RAISE EXCEPTION 'start_status_recorded' USING ERRCODE='23514'; END IF;
                IF v_step='filed' AND v.draft_on IS NULL THEN RAISE EXCEPTION 'start_status_no_draft' USING ERRCODE='23514'; END IF;
                IF v_step='filed' AND (v.first_visit_on IS NULL OR v_on<v.first_visit_on)
                THEN RAISE EXCEPTION 'start_status_no_first_visit' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_start_status(agency_id,id,case_id,service_id,step,occurred_on,reference,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_service,v_step,v_on,v_reference,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_start_status','service',v_service,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- Provider leave, recorded when it is announced. Planned leave reports no interruption.
            CREATE FUNCTION eisc_service_visits_leave(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v record; saved public.provider_leave%ROWTYPE;
                v_id text:=p_body->>'id'; v_service text:=p_body->>'serviceId'; v_provider text:=btrim(coalesce(p_body->>'provider',''));
                v_note text:=btrim(coalesce(p_body->>'note','')); v_from date; v_to date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_from:=(p_body->>'startsOn')::date; v_to:=(p_body->>'endsOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid leave' USING ERRCODE='22023'; END;
                SELECT * INTO v FROM public.eisc_service_visits_state(a,p_case) s WHERE s.service_id=v_service;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v.service_id IS NULL OR v_from IS NULL OR v_from<me.referral OR v_to<v_from
                    OR length(v_provider) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid leave' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.provider_leave x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.provider,saved.starts_on,saved.ends_on,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_provider,v_from,v_to,v_note,p_actor)
                    THEN RAISE EXCEPTION 'leave_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.provider_leave(agency_id,id,case_id,service_id,provider,starts_on,ends_on,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_service,v_provider,v_from,v_to,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'provider_leave','service',v_service,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- A visit that did not happen, on a day that has passed.
            CREATE FUNCTION eisc_service_visits_missed(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v record; saved public.service_visit_missed%ROWTYPE;
                v_id text:=p_body->>'id'; v_service text:=p_body->>'serviceId'; v_reason text:=btrim(coalesce(p_body->>'reason','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'missedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid missed visit' USING ERRCODE='22023'; END;
                SELECT * INTO v FROM public.eisc_service_visits_state(a,p_case) s WHERE s.service_id=v_service;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v.service_id IS NULL OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_reason) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid missed visit' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_visit_missed x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.missed_on,saved.reason,saved.entered_by) IS DISTINCT FROM (p_case,v_service,v_on,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'missed_visit_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.service_visit_missed x WHERE x.agency_id=a AND x.service_id=v_service AND x.missed_on=v_on)
                THEN RAISE EXCEPTION 'missed_visit_recorded' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_visit_missed(agency_id,id,case_id,service_id,missed_on,reason,entered_by,created_at)
                VALUES(a,v_id,p_case,v_service,v_on,v_reason,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_visit_missed','service',v_service,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- The make-up visit held for one missed visit, with the attendance record that shows it.
            CREATE FUNCTION eisc_service_visits_make_up(p_actor text,p_case text,p_missed text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; m public.service_visit_missed%ROWTYPE;
                saved public.service_visit_make_up%ROWTYPE; v_reference text:=btrim(coalesce(p_body->>'reference','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO m FROM public.service_visit_missed x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_missed;
                IF NOT FOUND THEN RAISE EXCEPTION 'Missed visit of this case required' USING ERRCODE='42501'; END IF;
                BEGIN v_on:=(p_body->>'heldOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid make-up visit' USING ERRCODE='22023'; END;
                IF v_on IS NULL OR v_on<=m.missed_on OR v_on>me.today OR length(v_reference) NOT BETWEEN 1 AND 200
                THEN RAISE EXCEPTION 'Invalid make-up visit' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_visit_make_up x WHERE x.agency_id=a AND x.missed_id=p_missed;
                IF FOUND THEN
                    IF (saved.held_on,saved.reference,saved.entered_by) IS DISTINCT FROM (v_on,v_reference,p_actor)
                    THEN RAISE EXCEPTION 'make_up_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_visit_make_up(agency_id,missed_id,case_id,held_on,reference,entered_by,created_at)
                VALUES(a,p_missed,p_case,v_on,v_reference,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_visit_make_up','service',m.service_id,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- Who reported that the service resumed. It makes up no missed visit.
            CREATE FUNCTION eisc_service_visits_resumed(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v record; saved public.service_resumption%ROWTYPE;
                v_id text:=p_body->>'id'; v_service text:=p_body->>'serviceId'; v_by text:=btrim(coalesce(p_body->>'reportedBy',''));
                v_note text:=btrim(coalesce(p_body->>'note','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'resumedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid resumption' USING ERRCODE='22023'; END;
                SELECT * INTO v FROM public.eisc_service_visits_state(a,p_case) s WHERE s.service_id=v_service;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v.service_id IS NULL OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_by) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid resumption' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_resumption x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.service_id,saved.resumed_on,saved.reported_by,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_on,v_by,v_note,p_actor)
                    THEN RAISE EXCEPTION 'resumption_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_resumption(agency_id,id,case_id,service_id,resumed_on,reported_by,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_service,v_on,v_by,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_resumption','service',v_service,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- The coordinator's queue adds a drafted start-status form to file once the first visit is verified, and missed
            -- visits that were not made up.
            CREATE OR REPLACE FUNCTION eisc_follow_up_attention(p_actor text)
            RETURNS TABLE(case_id text,service_id text,kind text,priority text,due_on date)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                WITH mine AS (SELECT c.agency_id,c.id FROM public."case" c WHERE c.agency_id=public.eisc_delegated_work_runtime_agency()
                    AND c.status='open' AND c.assigned_coordinator_id=p_actor),
                today AS (SELECT public.eisc_follow_up_today(public.eisc_delegated_work_runtime_agency()) AS d),
                plans AS (SELECT m.* FROM mine m WHERE EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=m.id
                    AND x.agency_user_id=p_actor AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp()
                    AND (x."end" IS NULL OR x."end">clock_timestamp())))
                SELECT m.id,NULL::text,CASE WHEN r.status='booked' THEN 'plan_review_record' ELSE 'plan_review_due' END,
                    CASE r.status WHEN 'late' THEN 'overdue' WHEN 'due' THEN 'upcoming' ELSE 'review' END,
                    CASE WHEN r.status='booked' THEN r.booked_on ELSE r.due_on END
                FROM plans m CROSS JOIN today CROSS JOIN LATERAL public.eisc_follow_up_reviews(m.agency_id,m.id) r
                WHERE r.status IN ('due','late') OR (r.status='booked' AND r.booked_on<today.d)
                UNION ALL
                SELECT m.id,w.service_id,'consent_withdrawn',CASE WHEN w.recorded_on>=today.d THEN 'due_today' ELSE 'overdue' END,w.recorded_on
                FROM mine m CROSS JOIN today CROSS JOIN LATERAL public.eisc_follow_up_withdrawals(m.agency_id,m.id) w
                WHERE w.follow_up IS NULL AND public.eisc_consent_entry_access(m.agency_id,p_actor,m.id)
                UNION ALL
                SELECT m.id,NULL::text,'supplemental_evaluation_due',
                    CASE WHEN s.due_on<today.d THEN 'overdue' WHEN s.due_on=today.d THEN 'due_today' ELSE 'upcoming' END,s.due_on
                FROM plans m CROSS JOIN today
                JOIN public.plan_change_request q ON q.agency_id=m.agency_id AND q.case_id=m.id AND q.kind='supplemental_evaluation'
                CROSS JOIN LATERAL public.eisc_supplemental_state(q.agency_id,q.id) s
                WHERE s.due_on IS NOT NULL AND s.completed_on IS NULL
                UNION ALL
                SELECT m.id,v.service_id,'start_status_file','upcoming',v.first_visit_on
                FROM plans m CROSS JOIN LATERAL public.eisc_service_visits_state(m.agency_id,m.id) v
                WHERE v.first_visit_on IS NOT NULL AND v.draft_on IS NOT NULL AND v.filed_on IS NULL
                UNION ALL
                SELECT m.id,v.service_id,'make_up_visit','review',v.first_missed_on
                FROM plans m CROSS JOIN LATERAL public.eisc_service_visits_state(m.agency_id,m.id) v
                WHERE v.missed>v.made_up;
            $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'service_start_status',x.id,to_jsonb(x) FROM public.service_start_status x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'provider_leave',x.id,to_jsonb(x) FROM public.provider_leave x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'service_visit_missed',x.id,to_jsonb(x) FROM public.service_visit_missed x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'service_visit_make_up',x.missed_id,to_jsonb(x) FROM public.service_visit_make_up x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'service_resumption',x.id,to_jsonb(x) FROM public.service_resumption x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_service\_visits\_%' OR p.proname='eisc_follow_up_attention') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
