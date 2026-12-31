using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// A supplemental evaluation gets its own authorization, entered from a verified document and approved by a supervisor
// who did not enter it. Its 30-day clock starts on that authorization's date and on nothing else (guide case EI-12):
// the request, a prescription or a reported justification set no due date. The appointment and completion follow.
[DbContext(typeof(EiscDbContext))]
[Migration("20270116100000_SupplementalEvaluations")]
public sealed class SupplementalEvaluations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE supplemental_authorization(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                request_id text NOT NULL,
                upload_id text NOT NULL,
                number text NOT NULL CHECK (length(number) BETWEEN 1 AND 100),
                authorized_on date NOT NULL,
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES plan_change_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,upload_id) REFERENCES case_document_upload(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE supplemental_authorization_review(
                agency_id text NOT NULL,
                authorization_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,authorization_id),
                UNIQUE(agency_id,id),
                FOREIGN KEY(agency_id,case_id,authorization_id) REFERENCES supplemental_authorization(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE supplemental_evaluation_event(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                request_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('justification','appointment','completed')),
                occurred_on date NOT NULL,
                detail text NOT NULL CHECK (length(detail) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,request_id,kind),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES plan_change_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['supplemental_authorization','supplemental_authorization_review','supplemental_evaluation_event'] LOOP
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

            -- Where a supplemental evaluation stands. Only an approved authorization gives a due date.
            CREATE FUNCTION eisc_supplemental_state(p_agency text,p_request text)
            RETURNS TABLE(authorization_id text,decision text,authorized_on date,due_on date,justification_on date,appointment_on date,completed_on date)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH l AS (SELECT a.id,a.authorized_on,coalesce(r.decision,'pending') AS decision FROM public.supplemental_authorization a
                    LEFT JOIN public.supplemental_authorization_review r ON r.agency_id=a.agency_id AND r.authorization_id=a.id
                    WHERE a.agency_id=p_agency AND a.request_id=p_request ORDER BY a.created_at DESC,a.id LIMIT 1),
                e AS (SELECT max(occurred_on) FILTER (WHERE kind='justification') AS j,max(occurred_on) FILTER (WHERE kind='appointment') AS b,
                    max(occurred_on) FILTER (WHERE kind='completed') AS c FROM public.supplemental_evaluation_event
                    WHERE agency_id=p_agency AND request_id=p_request)
                SELECT l.id,l.decision,CASE WHEN l.decision='approved' THEN l.authorized_on END,
                    CASE WHEN l.decision='approved' THEN l.authorized_on+30 END,e.j,e.b,e.c
                FROM e LEFT JOIN l ON true;
            $$;

            CREATE FUNCTION eisc_supplemental_view(p_agency text,p_actor text,p_request text,p_records boolean,p_open boolean,p_independent boolean,
                p_person text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_build_object('status',CASE WHEN s.completed_on IS NOT NULL THEN 'completed' WHEN s.appointment_on IS NOT NULL THEN 'booked'
                        WHEN s.due_on IS NOT NULL THEN 'authorized' ELSE 'requested' END,
                    'justificationReported',s.justification_on IS NOT NULL,'justificationOn',s.justification_on,
                    'authorizedOn',s.authorized_on,'clockStarted',s.due_on IS NOT NULL,'dueOn',s.due_on,'appointmentOn',s.appointment_on,'completedOn',s.completed_on,
                    'events',(SELECT coalesce(jsonb_agg(jsonb_build_object('kind',v.kind,'occurredOn',v.occurred_on,'detail',v.detail,'by',v.entered_by,'at',v.created_at)
                        ORDER BY v.created_at),'[]'::jsonb) FROM public.supplemental_evaluation_event v WHERE v.agency_id=p_agency AND v.request_id=p_request),
                    'canRecord',p_records AND p_open,
                    'canEnterAuthorization',p_records AND p_open AND (s.decision IS NULL OR s.decision='rejected')
                        AND NOT ('denied'=ANY(q.done) OR 'returned'=ANY(q.done)),
                    'authorization',(SELECT jsonb_build_object('id',a.id,'number',a.number,'authorizedOn',a.authorized_on,'status',coalesce(r.decision,'pending'),
                            'enteredBy',a.entered_by,'enteredAt',a.created_at,'document',public.eisc_plan_change_document(p_agency,p_actor,a.upload_id),
                            'canReview',r.authorization_id IS NULL AND p_open AND p_independent AND u.person_id IS DISTINCT FROM p_person,
                            'review',CASE WHEN r.authorization_id IS NOT NULL THEN jsonb_build_object('decision',r.decision,'finding',r.finding,
                                'by',r.reviewed_by,'at',r.created_at) END)
                        FROM public.supplemental_authorization a JOIN public.user_account u ON u.agency_id=a.agency_id AND u.id=a.entered_by
                        LEFT JOIN public.supplemental_authorization_review r ON r.agency_id=a.agency_id AND r.authorization_id=a.id
                        WHERE a.agency_id=p_agency AND a.id=s.authorization_id))
                FROM public.eisc_supplemental_state(p_agency,p_request) s
                CROSS JOIN (SELECT ARRAY(SELECT x.step FROM public.plan_change_step x WHERE x.agency_id=p_agency AND x.request_id=p_request) AS done) q;
            $$;

            -- The supplemental evaluation of each request of that kind, on the plan changes page.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_plan_change_view(text,text,text)'::regprocedure); v_new text;
                v_at text:='''official'',(SELECT jsonb_build_object(''id'',x.id';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_at,''))<>length(v_at) THEN RAISE EXCEPTION 'The plan changes view has an unexpected definition'; END IF;
                v_new:=replace(v_old,v_at,'''supplemental'',CASE WHEN r.kind=''supplemental_evaluation'' THEN public.eisc_supplemental_view(p_agency,p_actor,r.id,
                    w.records,me.is_open,me.independent,me.person) END,'||v_at);
                EXECUTE v_new;
            END $$;

            -- A supplemental evaluation needs no official plan change. Once its own authorization is entered, the request waits
            -- for nothing more; the authorization's review and the evaluation's clock take over.
            CREATE OR REPLACE FUNCTION eisc_plan_change_stage(p_agency text,p_request text,p_done text[])
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN EXISTS (SELECT 1 FROM public.eisc_supplemental_state(p_agency,p_request) s WHERE s.decision IN ('pending','approved'))
                    THEN NULL
                    WHEN NOT 'approved'=ANY(p_done) THEN public.eisc_plan_change_waiting(p_done)
                    WHEN EXISTS (SELECT 1 FROM public.plan_change_request q WHERE q.agency_id=p_agency AND q.id=p_request AND q.kind='supplemental_evaluation')
                    THEN NULL
                    ELSE (SELECT CASE WHEN o.id IS NULL OR o.decision='rejected' THEN 'plan_change_official'
                            WHEN o.decision='pending' THEN 'plan_change_official_review'
                            WHEN NOT o.in_effect THEN 'plan_change_effective' END
                        FROM (SELECT 1) one LEFT JOIN public.eisc_plan_change_official_latest(p_agency,p_request) o ON true) END;
            $$;

            CREATE FUNCTION eisc_supplemental_request(p_agency text,p_case text,p_request text) RETURNS public.plan_change_request
            LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE q public.plan_change_request%ROWTYPE;
            BEGIN
                SELECT * INTO q FROM public.plan_change_request x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.id=p_request
                    AND x.kind='supplemental_evaluation';
                IF NOT FOUND THEN RAISE EXCEPTION 'Supplemental evaluation request unavailable' USING ERRCODE='42501'; END IF;
                RETURN q;
            END $$;

            -- The coordinator enters the authorization from a verified document.
            CREATE FUNCTION eisc_supplemental_enter(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; q public.plan_change_request; s record;
                saved public.supplemental_authorization%ROWTYPE; v_id text:=p_body->>'id'; v_upload text:=p_body->>'documentId';
                v_number text:=btrim(coalesce(p_body->>'number','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                q:=public.eisc_supplemental_request(a,p_case,p_request);
                BEGIN v_on:=(p_body->>'authorizedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid authorization' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v_on IS NULL OR v_on<q.asked_on OR v_on>me.today OR length(v_number) NOT BETWEEN 1 AND 100
                    OR NOT public.eisc_plan_change_verified(a,p_case,v_upload,'authorization')
                THEN RAISE EXCEPTION 'Invalid authorization' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.supplemental_authorization x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.request_id,saved.upload_id,saved.number,saved.authorized_on,saved.entered_by)
                        IS DISTINCT FROM (p_case,p_request,v_upload,v_number,v_on,p_actor)
                    THEN RAISE EXCEPTION 'supplemental_authorization_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                SELECT * INTO s FROM public.eisc_supplemental_state(a,p_request);
                IF s.decision IS NOT NULL AND s.decision<>'rejected' THEN RAISE EXCEPTION 'supplemental_authorization_open' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan_change_step x WHERE x.agency_id=a AND x.request_id=p_request AND x.step IN ('denied','returned'))
                THEN RAISE EXCEPTION 'change_out_of_order' USING ERRCODE='23514'; END IF;
                INSERT INTO public.supplemental_authorization(agency_id,id,case_id,request_id,upload_id,number,authorized_on,entered_by,created_at)
                VALUES(a,v_id,p_case,p_request,v_upload,v_number,v_on,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'supplemental_authorization','plan_change_request',p_request,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- A supervisor who did not enter it, after opening the original, decides.
            CREATE FUNCTION eisc_supplemental_review(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; q public.plan_change_request; s record;
                e public.supplemental_authorization%ROWTYPE; saved public.supplemental_authorization_review%ROWTYPE; v_id text:=p_body->>'id';
                v_decision text:=p_body->>'decision'; v_finding text:=btrim(coalesce(p_body->>'finding',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                q:=public.eisc_supplemental_request(a,p_case,p_request);
                SELECT * INTO s FROM public.eisc_supplemental_state(a,p_request);
                SELECT * INTO e FROM public.supplemental_authorization x WHERE x.agency_id=a AND x.id=s.authorization_id;
                IF e.id IS NULL OR NOT me.independent OR EXISTS (SELECT 1 FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=e.entered_by AND u.person_id IS NOT DISTINCT FROM me.person)
                THEN RAISE EXCEPTION 'An independent supervisor is required' USING ERRCODE='42501'; END IF;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_decision,'') NOT IN ('approved','rejected') OR length(v_finding) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.supplemental_authorization_review x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.authorization_id,saved.decision,saved.finding,saved.reviewed_by) IS DISTINCT FROM (e.id,v_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'change_review_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF s.decision<>'pending' THEN RAISE EXCEPTION 'change_reviewed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.document_opening x WHERE x.agency_id=a AND x.upload_id=e.upload_id AND x.opened_by=p_actor)
                THEN RAISE EXCEPTION 'change_documents_not_opened' USING ERRCODE='23514'; END IF;
                INSERT INTO public.supplemental_authorization_review(agency_id,authorization_id,id,case_id,decision,finding,reviewed_by,created_at)
                VALUES(a,e.id,v_id,p_case,v_decision,v_finding,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'supplemental_authorization_review','plan_change_request',p_request,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- The justification reported, the appointment, and the evaluation done.
            CREATE FUNCTION eisc_supplemental_event(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; q public.plan_change_request; s record;
                saved public.supplemental_evaluation_event%ROWTYPE; v_id text:=p_body->>'id'; v_kind text:=p_body->>'kind';
                v_detail text:=btrim(coalesce(p_body->>'detail','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                q:=public.eisc_supplemental_request(a,p_case,p_request);
                SELECT * INTO s FROM public.eisc_supplemental_state(a,p_request);
                BEGIN v_on:=(p_body->>'occurredOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid event' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_kind,'') NOT IN ('justification','appointment','completed') OR v_on IS NULL
                    OR v_on<q.asked_on OR length(v_detail) NOT BETWEEN 3 AND 500 OR (v_kind<>'appointment' AND v_on>me.today)
                    OR (v_kind='appointment' AND v_on<coalesce(s.authorized_on,v_on)) OR (v_kind='completed' AND v_on<coalesce(s.appointment_on,v_on))
                THEN RAISE EXCEPTION 'Invalid event' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.supplemental_evaluation_event x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.request_id,saved.kind,saved.occurred_on,saved.detail,saved.entered_by)
                        IS DISTINCT FROM (p_case,p_request,v_kind,v_on,v_detail,p_actor)
                    THEN RAISE EXCEPTION 'supplemental_event_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.supplemental_evaluation_event x WHERE x.agency_id=a AND x.request_id=p_request AND x.kind=v_kind)
                THEN RAISE EXCEPTION 'supplemental_event_recorded' USING ERRCODE='23514'; END IF;
                IF v_kind<>'justification' AND s.due_on IS NULL THEN RAISE EXCEPTION 'supplemental_not_authorized' USING ERRCODE='23514'; END IF;
                IF v_kind='completed' AND s.appointment_on IS NULL THEN RAISE EXCEPTION 'supplemental_no_appointment' USING ERRCODE='23514'; END IF;
                INSERT INTO public.supplemental_evaluation_event(agency_id,id,case_id,request_id,kind,occurred_on,detail,entered_by,created_at)
                VALUES(a,v_id,p_case,p_request,v_kind,v_on,v_detail,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'supplemental_evaluation_event','plan_change_request',p_request,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- The due date of an authorized supplemental evaluation reaches the coordinator's queue.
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
                WHERE s.due_on IS NOT NULL AND s.completed_on IS NULL;
            $$;

            -- Supplemental authorizations waiting for a supervisor count with the official changes.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_document_cases(text)'::regprocedure); v_new text;
            BEGIN
                v_new:=replace(v_old,'''changes'',(SELECT count(*)','''changes'',(SELECT count(*) FROM public.supplemental_authorization s WHERE s.agency_id=c.agency_id AND s.case_id=c.id AND c.status=''open'' AND NOT EXISTS (SELECT 1 FROM public.supplemental_authorization_review r WHERE r.agency_id=s.agency_id AND r.authorization_id=s.id))+(SELECT count(*)');
                IF v_new=v_old THEN RAISE EXCEPTION 'The document review list has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'supplemental_authorization',x.id,to_jsonb(x) FROM public.supplemental_authorization x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'supplemental_authorization_review',x.authorization_id,to_jsonb(x) FROM public.supplemental_authorization_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'supplemental_evaluation_event',x.id,to_jsonb(x) FROM public.supplemental_evaluation_event x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_supplemental\_%' OR p.proname IN ('eisc_plan_change_stage','eisc_follow_up_attention')) LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
