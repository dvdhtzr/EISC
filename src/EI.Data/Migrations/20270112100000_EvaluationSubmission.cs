using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Submitted, returned, accepted and distributed are four events of one report version, and each version is
// delivered to the parent on its own. EISC records what people did. It sends nothing.
[DbContext(typeof(EiscDbContext))]
[Migration("20270112100000_EvaluationSubmission")]
public sealed class EvaluationSubmission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_submission_event(
                agency_id text NOT NULL,
                document_id text NOT NULL,
                event text NOT NULL CHECK (event IN ('submitted','returned','accepted','distributed')),
                case_id text NOT NULL,
                occurred_on date NOT NULL,
                reference text NOT NULL CHECK (length(reference) BETWEEN 1 AND 200),
                note text CHECK (length(note) BETWEEN 12 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,document_id,event),
                CHECK (event<>'returned' OR note IS NOT NULL),
                FOREIGN KEY(agency_id,document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE evaluation_report_delivery(
                agency_id text NOT NULL,
                document_id text NOT NULL,
                step text NOT NULL CHECK (step IN ('sent','received')),
                case_id text NOT NULL,
                occurred_on date NOT NULL,
                method text CHECK (method IN ('mail','email','in_person','portal')),
                recipient text CHECK (length(recipient) BETWEEN 2 AND 120),
                note text NOT NULL CHECK (length(note) BETWEEN 12 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,document_id,step),
                CHECK ((step='sent')=(method IS NOT NULL) AND (step='sent')=(recipient IS NOT NULL)),
                FOREIGN KEY(agency_id,document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['evaluation_submission_event','evaluation_report_delivery'] LOOP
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

            -- A report version that may be submitted: verified, with the team's conclusion, and not replaced.
            CREATE FUNCTION eisc_submission_report(p_agency text,p_case text)
            RETURNS TABLE(document_id text,filed_at timestamptz,status text,is_current boolean,is_ready boolean)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT i.id,i.created_at,coalesce(r.decision,'waiting'),
                    NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=i.agency_id AND s.previous_id=i.id),
                    r.decision='verified' IS TRUE AND EXISTS (SELECT 1 FROM public.evaluation_team_conclusion c
                        WHERE c.agency_id=i.agency_id AND c.report_document_id=i.id)
                FROM public.mde_packet_intake i LEFT JOIN public.mde_packet_review r ON r.agency_id=i.agency_id AND r.intake_id=i.id
                WHERE i.agency_id=p_agency AND i.case_id=p_case AND i.kind='mde_report';
            $$;

            -- The events that may follow those already recorded for one version.
            CREATE FUNCTION eisc_submission_next(p_done text[],p_current boolean,p_ready boolean)
            RETURNS text[] LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN NOT 'submitted'=ANY(p_done) THEN CASE WHEN p_current AND p_ready THEN ARRAY['submitted'] ELSE ARRAY[]::text[] END
                    WHEN 'returned'=ANY(p_done) THEN ARRAY[]::text[]
                    WHEN NOT 'accepted'=ANY(p_done) THEN ARRAY['returned','accepted']
                    WHEN NOT 'distributed'=ANY(p_done) THEN ARRAY['distributed']
                    ELSE ARRAY[]::text[] END;
            $$;

            CREATE FUNCTION eisc_submission_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_packet_access(p_agency,p_actor,p_case)),
                v AS (SELECT x.*,ARRAY(SELECT e.event FROM public.evaluation_submission_event e
                            WHERE e.agency_id=p_agency AND e.document_id=x.document_id) AS done,
                        EXISTS (SELECT 1 FROM public.evaluation_report_delivery d WHERE d.agency_id=p_agency AND d.document_id=x.document_id
                            AND d.step='received') AS received
                    FROM public.eisc_submission_report(p_agency,p_case) x)
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'records',me.files AND me.is_open,
                    'openDeliveries',(SELECT count(*) FROM v WHERE v.status='verified' AND NOT v.received),
                    'reports',(SELECT coalesce(jsonb_agg(jsonb_build_object('documentId',v.document_id,'filedAt',v.filed_at,'status',v.status,
                            'current',v.is_current,'ready',v.is_ready,
                            'next',CASE WHEN me.files AND me.is_open THEN to_jsonb(public.eisc_submission_next(v.done,v.is_current,v.is_ready))
                                ELSE '[]'::jsonb END,
                            'events',(SELECT coalesce(jsonb_agg(jsonb_build_object('event',e.event,'occurredOn',e.occurred_on,'reference',e.reference,
                                    'note',e.note,'by',e.recorded_by,'at',e.created_at)
                                    ORDER BY array_position(ARRAY['submitted','returned','accepted','distributed'],e.event)),'[]'::jsonb)
                                FROM public.evaluation_submission_event e WHERE e.agency_id=p_agency AND e.document_id=v.document_id),
                            'delivery',(SELECT coalesce(jsonb_object_agg(d.step,jsonb_build_object('occurredOn',d.occurred_on,'method',d.method,
                                    'recipient',d.recipient,'note',d.note,'by',d.recorded_by,'at',d.created_at)),'{}'::jsonb)
                                FROM public.evaluation_report_delivery d WHERE d.agency_id=p_agency AND d.document_id=v.document_id),
                            'deliveryOpen',v.status='verified' AND NOT v.received)
                        ORDER BY v.filed_at DESC,v.document_id),'[]'::jsonb) FROM v))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_submission_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case)
                THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_submission_view(a,p_actor,p_case);
            END $$;

            -- A date that someone may record: not in the future and not before the report was filed.
            CREATE FUNCTION eisc_submission_date(p_agency text,p_document text,p_value text)
            RETURNS date LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_date date;
            BEGIN
                BEGIN v_date:=p_value::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid date' USING ERRCODE='22023'; END;
                IF v_date IS NULL OR v_date>(clock_timestamp() AT TIME ZONE 'America/New_York')::date
                    OR v_date<(SELECT (i.created_at AT TIME ZONE 'America/New_York')::date FROM public.mde_packet_intake i
                        WHERE i.agency_id=p_agency AND i.id=p_document)
                THEN RAISE EXCEPTION 'Invalid date' USING ERRCODE='22023'; END IF;
                RETURN v_date;
            END $$;

            CREATE FUNCTION eisc_submission_audit(p_agency text,p_actor text,p_action text,p_id text,p_payload jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES (p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'evaluation',p_action,'mde_packet_document',p_id,clock_timestamp(),
                    encode(sha256(convert_to(p_payload::text,'UTF8')),'hex'),p_actor,clock_timestamp())
            $$;

            -- Records one event of a report version. The same event saved again changes nothing.
            CREATE FUNCTION eisc_submission_record_event(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; report record; saved public.evaluation_submission_event%ROWTYPE;
                v_id text:=p_body->>'documentId'; v_event text:=p_body->>'event'; v_reference text:=btrim(coalesce(p_body->>'reference',''));
                v_note text:=nullif(btrim(coalesce(p_body->>'note','')),''); v_on date; v_done text[];
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT * INTO report FROM public.eisc_submission_report(a,p_case) x WHERE x.document_id=v_id;
                IF NOT FOUND OR NOT me.files THEN RAISE EXCEPTION 'Report unavailable' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF coalesce(v_event,'') NOT IN ('submitted','returned','accepted','distributed') OR length(v_reference) NOT BETWEEN 1 AND 200
                    OR v_note IS NOT NULL AND length(v_note) NOT BETWEEN 12 AND 500 OR v_event='returned' AND v_note IS NULL
                THEN RAISE EXCEPTION 'Invalid submission event' USING ERRCODE='22023'; END IF;
                v_on:=public.eisc_submission_date(a,v_id,p_body->>'occurredOn');
                SELECT * INTO saved FROM public.evaluation_submission_event e WHERE e.agency_id=a AND e.document_id=v_id AND e.event=v_event;
                IF FOUND THEN
                    IF saved.occurred_on<>v_on OR saved.reference<>v_reference OR saved.note IS DISTINCT FROM v_note
                    THEN RAISE EXCEPTION 'submission_event_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_submission_view(a,p_actor,p_case);
                END IF;
                v_done:=ARRAY(SELECT e.event FROM public.evaluation_submission_event e WHERE e.agency_id=a AND e.document_id=v_id);
                IF v_event='submitted' AND NOT (report.is_current AND report.is_ready)
                THEN RAISE EXCEPTION 'submission_report_not_ready' USING ERRCODE='23514'; END IF;
                IF NOT v_event=ANY(public.eisc_submission_next(v_done,report.is_current,report.is_ready))
                THEN RAISE EXCEPTION 'submission_out_of_order' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_submission_event(agency_id,document_id,event,case_id,occurred_on,reference,note,recorded_by,created_at)
                VALUES(a,v_id,v_event,p_case,v_on,v_reference,v_note,p_actor,clock_timestamp());
                PERFORM public.eisc_submission_audit(a,p_actor,'evaluation_submission_event',v_id,
                    jsonb_build_object('case',p_case,'event',v_event,'occurredOn',v_on,'reference',v_reference,'note',v_note));
                RETURN public.eisc_submission_view(a,p_actor,p_case);
            END $$;

            -- Records that a verified report version was sent to the parent, or that they received it.
            CREATE FUNCTION eisc_submission_record_delivery(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; report record; saved public.evaluation_report_delivery%ROWTYPE;
                v_id text:=p_body->>'documentId'; v_step text:=p_body->>'step'; v_on date;
                v_method text:=nullif(p_body->>'method',''); v_recipient text:=nullif(btrim(regexp_replace(coalesce(p_body->>'recipient',''),'\s+',' ','g')),'');
                v_note text:=btrim(coalesce(p_body->>'note',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT * INTO report FROM public.eisc_submission_report(a,p_case) x WHERE x.document_id=v_id;
                IF NOT FOUND OR NOT me.files THEN RAISE EXCEPTION 'Report unavailable' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF coalesce(v_step,'') NOT IN ('sent','received') OR length(v_note) NOT BETWEEN 12 AND 500
                    OR v_step='sent' AND (coalesce(v_method,'') NOT IN ('mail','email','in_person','portal') OR length(coalesce(v_recipient,'')) NOT BETWEEN 2 AND 120)
                    OR v_step='received' AND (v_method IS NOT NULL OR v_recipient IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid delivery' USING ERRCODE='22023'; END IF;
                v_on:=public.eisc_submission_date(a,v_id,p_body->>'occurredOn');
                SELECT * INTO saved FROM public.evaluation_report_delivery d WHERE d.agency_id=a AND d.document_id=v_id AND d.step=v_step;
                IF FOUND THEN
                    IF saved.occurred_on<>v_on OR saved.method IS DISTINCT FROM v_method OR saved.recipient IS DISTINCT FROM v_recipient OR saved.note<>v_note
                    THEN RAISE EXCEPTION 'delivery_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_submission_view(a,p_actor,p_case);
                END IF;
                IF report.status<>'verified' THEN RAISE EXCEPTION 'submission_report_not_ready' USING ERRCODE='23514'; END IF;
                IF v_step='received' AND NOT EXISTS (SELECT 1 FROM public.evaluation_report_delivery d
                    WHERE d.agency_id=a AND d.document_id=v_id AND d.step='sent' AND d.occurred_on<=v_on)
                THEN RAISE EXCEPTION 'submission_out_of_order' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_report_delivery(agency_id,document_id,step,case_id,occurred_on,method,recipient,note,recorded_by,created_at)
                VALUES(a,v_id,v_step,p_case,v_on,v_method,v_recipient,v_note,p_actor,clock_timestamp());
                PERFORM public.eisc_submission_audit(a,p_actor,'evaluation_report_delivery',v_id,
                    jsonb_build_object('case',p_case,'step',v_step,'occurredOn',v_on,'method',v_method,'recipient',v_recipient,'note',v_note));
                RETURN public.eisc_submission_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'evaluation_submission_event',x.document_id||':'||x.event,to_jsonb(x) FROM public.evaluation_submission_event x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'evaluation_report_delivery',x.document_id||':'||x.step,to_jsonb(x) FROM public.evaluation_report_delivery x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname LIKE 'eisc\_submission\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
