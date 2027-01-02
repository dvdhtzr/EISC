using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Parent inspection requests (design page 17, "Records need a lifecycle"; 34 CFR 303.405). The coordinator of the case
// or a supervisor with its audit export records a parent's request: who asked, what they asked to see, the day it was
// received and any meeting or hearing day. It is due within 10 calendar days, before the meeting, and within five
// working days when the parent asked for mediation or an impartial hearing. Working days skip weekends only, so the
// due date is never later than the true one. A supervisor delivers it through a reviewer export made for parent
// inspection, with what was withheld and why. A request closes only with its delivery. A dispute is recorded as
// received. EISC sends nothing.
[DbContext(typeof(EiscDbContext))]
[Migration("20270201100000_InspectionRequests")]
public sealed class InspectionRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE inspection_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                received_on date NOT NULL,
                requested_by text NOT NULL CHECK (length(requested_by) BETWEEN 2 AND 200 AND requested_by=btrim(requested_by)),
                scope text NOT NULL CHECK (length(scope) BETWEEN 3 AND 500 AND scope=btrim(scope)),
                meeting_on date CHECK (meeting_on>received_on),
                hearing_request boolean NOT NULL,
                due_on date NOT NULL CHECK (due_on>=received_on),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE inspection_delivery(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                request_id text NOT NULL,
                export_id text NOT NULL,
                delivered_on date NOT NULL,
                method text NOT NULL CHECK (method IN ('in_person','mail','email')),
                -- What was withheld and why; none when the parent saw everything.
                redactions text CHECK (length(redactions) BETWEEN 3 AND 1000 AND redactions=btrim(redactions)),
                delivered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,request_id),
                FOREIGN KEY(agency_id,request_id) REFERENCES inspection_request(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,delivered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE inspection_dispute(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                request_id text NOT NULL,
                received_on date NOT NULL,
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500 AND note=btrim(note)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,request_id) REFERENCES inspection_request(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['inspection_request','inspection_delivery','inspection_dispute'] LOOP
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

            -- The day n working days after a day. Weekends do not count; EISC has no holiday calendar.
            CREATE FUNCTION eisc_working_days_after(p_day date,p_days integer)
            RETURNS date LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
            DECLARE v_day date:=p_day; v_left integer:=p_days;
            BEGIN
                WHILE v_left>0 LOOP
                    v_day:=v_day+1;
                    IF extract(isodow FROM v_day)<6 THEN v_left:=v_left-1; END IF;
                END LOOP;
                RETURN v_day;
            END $$;

            -- The due date: 10 days after receipt, before any meeting or hearing, and within five working days when
            -- the parent asked for mediation or an impartial hearing. Never before the day of receipt.
            CREATE FUNCTION eisc_inspection_due(p_received date,p_meeting date,p_hearing boolean)
            RETURNS date LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT greatest(p_received,least(p_received+10,coalesce(p_meeting-1,'infinity'::date),
                    CASE WHEN p_hearing THEN public.eisc_working_days_after(p_received,5) ELSE 'infinity'::date END));
            $$;

            -- The coordinator of the case with its events assignment, or a supervisor with its audit export. Both
            -- record requests and disputes; only the supervisor delivers. A closed case keeps its records, so it
            -- still takes requests.
            CREATE FUNCTION eisc_inspection_access(p_agency text,p_actor text,p_case text,OUT acting_as text,OUT today date)
            LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp();
            BEGIN
                SELECT x.role,(v_now AT TIME ZONE g.iana_tz)::date INTO acting_as,today
                FROM public.user_account u
                JOIN public.assignment x ON x.agency_id=u.agency_id AND x.agency_user_id=u.id AND x.case_id=p_case
                JOIN public."case" c ON c.agency_id=x.agency_id AND c.id=x.case_id
                JOIN public.agency g ON g.id=c.agency_id
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                  AND x.role=ANY(u.roles) AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)
                  AND ((x.role='coordinator' AND x.scope='events' AND c.assigned_coordinator_id=u.id)
                    OR (x.role='supervisor' AND x.scope='audit_export'))
                ORDER BY x.role DESC LIMIT 1;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current inspection access required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_inspection_item(p_agency text,r public.inspection_request,p_today date)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT jsonb_build_object('id',r.id,'caseId',r.case_id,'receivedOn',r.received_on,'requestedBy',r.requested_by,
                    'scope',r.scope,'meetingOn',r.meeting_on,'hearingRequest',r.hearing_request,'dueOn',r.due_on,
                    'daysLeft',r.due_on-p_today,'enteredBy',r.entered_by,'at',r.created_at,
                    'status',CASE WHEN d.id IS NOT NULL THEN 'delivered' WHEN p_today>r.due_on THEN 'overdue' ELSE 'open' END,
                    'delivery',CASE WHEN d.id IS NOT NULL THEN jsonb_build_object('id',d.id,'exportId',d.export_id,
                        'deliveredOn',d.delivered_on,'method',d.method,'redactions',d.redactions,'deliveredBy',d.delivered_by,
                        'late',d.delivered_on>r.due_on,'at',d.created_at) END,
                    'disputes',coalesce((SELECT jsonb_agg(jsonb_build_object('id',x.id,'receivedOn',x.received_on,'note',x.note,
                        'enteredBy',x.entered_by,'at',x.created_at) ORDER BY x.received_on,x.created_at,x.id)
                        FROM public.inspection_dispute x WHERE x.agency_id=p_agency AND x.request_id=r.id),'[]'::jsonb))
                FROM (SELECT 1) one
                LEFT JOIN public.inspection_delivery d ON d.agency_id=p_agency AND d.request_id=r.id;
            $$;

            CREATE FUNCTION eisc_inspection_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_inspection_access(p_agency,p_actor,p_case))
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',c.status='open','today',me.today,
                    'actingAs',me.acting_as,
                    'requests',coalesce((SELECT jsonb_agg(public.eisc_inspection_item(p_agency,r,me.today)
                        ORDER BY r.received_on DESC,r.created_at DESC,r.id) FROM public.inspection_request r
                        WHERE r.agency_id=p_agency AND r.case_id=p_case),'[]'::jsonb),
                    -- The reviewer exports made for parent inspection, which a delivery names.
                    'exports',CASE WHEN me.acting_as='supervisor' THEN coalesce((SELECT jsonb_agg(jsonb_build_object('id',x.id,
                        'recipient',x.recipient,'at',x.created_at) ORDER BY x.created_at DESC,x.id)
                        FROM public.audit_export_receipt x WHERE x.agency_id=p_agency AND x.case_id=p_case
                          AND x.purpose='parent_inspection'),'[]'::jsonb) ELSE '[]'::jsonb END)
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_inspection_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_inspection_access(a,p_actor,p_case);
                RETURN public.eisc_inspection_view(a,p_actor,p_case);
            END $$;

            -- One record: a request, its delivery or a dispute.
            CREATE FUNCTION eisc_inspection_record(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_kind text:=p_body->>'kind';
                v_id text:=p_body->>'id'; v_at timestamptz:=clock_timestamp(); v_zone text; v_export_day date;
                r public.inspection_request%ROWTYPE; old_r public.inspection_request%ROWTYPE;
                d public.inspection_delivery%ROWTYPE; old_d public.inspection_delivery%ROWTYPE;
                x public.inspection_dispute%ROWTYPE; old_x public.inspection_dispute%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_inspection_access(a,p_actor,p_case);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR coalesce(v_kind,'') NOT IN ('request','delivery','dispute')
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['kind','id']||CASE v_kind
                        WHEN 'request' THEN ARRAY['receivedOn','requestedBy','scope','meetingOn','hearingRequest']
                        WHEN 'delivery' THEN ARRAY['requestId','exportId','deliveredOn','method','redactions']
                        ELSE ARRAY['requestId','receivedOn','note'] END))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;
                SELECT g.iana_tz INTO v_zone FROM public.agency g WHERE g.id=a;

                IF v_kind='request' THEN
                    BEGIN
                        r.agency_id:=a; r.id:=v_id; r.case_id:=p_case; r.received_on:=(p_body->>'receivedOn')::date;
                        r.requested_by:=btrim(p_body->>'requestedBy'); r.scope:=btrim(p_body->>'scope');
                        r.meeting_on:=(p_body->>'meetingOn')::date; r.hearing_request:=(p_body->>'hearingRequest')::boolean;
                        r.entered_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023';
                    END;
                    IF r.received_on IS NULL OR r.received_on>me.today OR r.hearing_request IS NULL
                        OR jsonb_typeof(p_body->'hearingRequest')<>'boolean'
                        OR coalesce(length(r.requested_by),0) NOT BETWEEN 2 AND 200 OR coalesce(length(r.scope),0) NOT BETWEEN 3 AND 500
                        OR r.meeting_on<=r.received_on
                    THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;
                    r.due_on:=public.eisc_inspection_due(r.received_on,r.meeting_on,r.hearing_request);
                    SELECT * INTO old_r FROM public.inspection_request z WHERE z.agency_id=a AND z.id=r.id;
                    IF FOUND THEN
                        IF (old_r.case_id,old_r.received_on,old_r.requested_by,old_r.scope,old_r.meeting_on,old_r.hearing_request,old_r.entered_by)
                            IS DISTINCT FROM (r.case_id,r.received_on,r.requested_by,r.scope,r.meeting_on,r.hearing_request,r.entered_by)
                        THEN RAISE EXCEPTION 'inspection_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_inspection_view(a,p_actor,p_case);
                    END IF;
                    r.created_at:=v_at;
                    INSERT INTO public.inspection_request VALUES (r.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'inspection_request','inspection_request',r.id,to_jsonb(r));
                    RETURN public.eisc_inspection_view(a,p_actor,p_case);
                END IF;

                SELECT * INTO old_r FROM public.inspection_request z WHERE z.agency_id=a AND z.case_id=p_case AND z.id=p_body->>'requestId' FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;

                IF v_kind='delivery' THEN
                    IF me.acting_as<>'supervisor' THEN RAISE EXCEPTION 'Supervisor with the audit export required' USING ERRCODE='42501'; END IF;
                    BEGIN
                        d.agency_id:=a; d.id:=v_id; d.case_id:=p_case; d.request_id:=old_r.id; d.export_id:=p_body->>'exportId';
                        d.delivered_on:=(p_body->>'deliveredOn')::date; d.method:=p_body->>'method';
                        d.redactions:=nullif(btrim(p_body->>'redactions'),''); d.delivered_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023';
                    END;
                    IF d.delivered_on IS NULL OR d.delivered_on>me.today OR d.delivered_on<old_r.received_on
                        OR coalesce(d.method,'') NOT IN ('in_person','mail','email') OR length(d.redactions) NOT BETWEEN 3 AND 1000
                        OR d.export_id IS NULL
                    THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_d FROM public.inspection_delivery z WHERE z.agency_id=a AND z.id=d.id;
                    IF FOUND THEN
                        IF (old_d.case_id,old_d.request_id,old_d.export_id,old_d.delivered_on,old_d.method,old_d.redactions,old_d.delivered_by)
                            IS DISTINCT FROM (d.case_id,d.request_id,d.export_id,d.delivered_on,d.method,d.redactions,d.delivered_by)
                        THEN RAISE EXCEPTION 'inspection_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_inspection_view(a,p_actor,p_case);
                    END IF;
                    IF EXISTS (SELECT 1 FROM public.inspection_delivery z WHERE z.agency_id=a AND z.request_id=old_r.id)
                    THEN RAISE EXCEPTION 'inspection_delivered' USING ERRCODE='23514'; END IF;
                    -- The copy is a reviewer export of this case made for parent inspection after the request arrived.
                    SELECT (z.created_at AT TIME ZONE v_zone)::date INTO v_export_day FROM public.audit_export_receipt z
                        WHERE z.agency_id=a AND z.id=d.export_id AND z.case_id=p_case AND z.purpose='parent_inspection';
                    IF v_export_day IS NULL OR v_export_day<old_r.received_on
                    THEN RAISE EXCEPTION 'inspection_export_required' USING ERRCODE='23514'; END IF;
                    IF d.delivered_on<v_export_day THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;
                    d.created_at:=v_at;
                    INSERT INTO public.inspection_delivery VALUES (d.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'inspection_delivery','inspection_request',old_r.id,to_jsonb(d));
                    RETURN public.eisc_inspection_view(a,p_actor,p_case);
                END IF;

                BEGIN
                    x.agency_id:=a; x.id:=v_id; x.case_id:=p_case; x.request_id:=old_r.id; x.received_on:=(p_body->>'receivedOn')::date;
                    x.note:=btrim(p_body->>'note'); x.entered_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023';
                END;
                IF x.received_on IS NULL OR x.received_on>me.today OR x.received_on<old_r.received_on
                    OR coalesce(length(x.note),0) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid inspection record' USING ERRCODE='22023'; END IF;
                SELECT * INTO old_x FROM public.inspection_dispute z WHERE z.agency_id=a AND z.id=x.id;
                IF FOUND THEN
                    IF (old_x.case_id,old_x.request_id,old_x.received_on,old_x.note,old_x.entered_by)
                        IS DISTINCT FROM (x.case_id,x.request_id,x.received_on,x.note,x.entered_by)
                    THEN RAISE EXCEPTION 'inspection_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_inspection_view(a,p_actor,p_case);
                END IF;
                x.created_at:=v_at;
                INSERT INTO public.inspection_dispute VALUES (x.*);
                PERFORM public.eisc_document_audit(a,p_actor,'inspection_dispute','inspection_request',old_r.id,to_jsonb(x));
                RETURN public.eisc_inspection_view(a,p_actor,p_case);
            END $$;

            -- The requests not yet delivered, on the cases the actor may record them for, soonest due first.
            CREATE FUNCTION eisc_inspection_queue(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp(); v_today date;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND (u.roles && ARRAY['coordinator','supervisor']))
                THEN RAISE EXCEPTION 'Current coordinator or supervisor required' USING ERRCODE='42501'; END IF;
                SELECT (v_now AT TIME ZONE g.iana_tz)::date INTO v_today FROM public.agency g WHERE g.id=a;
                RETURN jsonb_build_object('today',v_today,'requests',coalesce((SELECT jsonb_agg(
                        public.eisc_inspection_item(a,r,v_today) ORDER BY r.due_on,r.created_at,r.id)
                    FROM public.inspection_request r JOIN public."case" c ON c.agency_id=r.agency_id AND c.id=r.case_id
                    WHERE r.agency_id=a
                      AND NOT EXISTS (SELECT 1 FROM public.inspection_delivery d WHERE d.agency_id=a AND d.request_id=r.id)
                      AND EXISTS (SELECT 1 FROM public.assignment x JOIN public.user_account u ON u.agency_id=x.agency_id AND u.id=x.agency_user_id
                        WHERE x.agency_id=a AND x.case_id=r.case_id AND x.agency_user_id=p_actor AND x.role=ANY(u.roles)
                          AND u.disabled_at IS NULL AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)
                          AND ((x.role='coordinator' AND x.scope='events' AND c.assigned_coordinator_id=u.id)
                            OR (x.role='supervisor' AND x.scope='audit_export')))),'[]'::jsonb));
            END $$;

            -- The reviewer export holds the requests of the case, their deliveries and disputes.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'inspection_request',x.id,to_jsonb(x) FROM public.inspection_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'inspection_delivery',x.id,to_jsonb(x) FROM public.inspection_delivery x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'inspection_dispute',x.id,to_jsonb(x) FROM public.inspection_dispute x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_working_days_after(date,integer),eisc_inspection_due(date,date,boolean),
                eisc_inspection_access(text,text,text),eisc_inspection_item(text,public.inspection_request,date),
                eisc_inspection_view(text,text,text),eisc_inspection_read(text,text),eisc_inspection_record(text,text,jsonb),
                eisc_inspection_queue(text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
