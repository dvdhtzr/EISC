using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Evaluation visits keep planned, cancelled, completed and uncertain apart. The details that an evaluator typed in
// from each report are compared, and a disagreement names every report with its value. EISC corrects none of them.
[DbContext(typeof(EiscDbContext))]
[Migration("20270111100000_EvaluationVisits")]
public sealed class EvaluationVisits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_visit(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                starts_at timestamptz NOT NULL,
                minutes integer NOT NULL CHECK (minutes BETWEEN 15 AND 480),
                place text NOT NULL CHECK (place IN ('home','telehealth','center','community')),
                evaluator_id text NOT NULL,
                planned_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,evaluator_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,planned_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX evaluation_visit_case ON evaluation_visit(agency_id,case_id);

            -- One outcome for each visit, and it is final. A visit without one is planned, or uncertain once it began.
            CREATE TABLE evaluation_visit_outcome(
                agency_id text NOT NULL,
                visit_id text NOT NULL,
                case_id text NOT NULL,
                outcome text NOT NULL CHECK (outcome IN ('cancelled','completed')),
                cancelled_by text CHECK (cancelled_by IN ('family','agency','evaluator')),
                note text NOT NULL CHECK (length(note) BETWEEN 12 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,visit_id),
                CHECK ((outcome='cancelled')=(cancelled_by IS NOT NULL)),
                FOREIGN KEY(agency_id,visit_id) REFERENCES evaluation_visit(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            -- What one version of a report says, as an evaluator typed it in. AI is off, so EISC reads nothing from the file.
            CREATE TABLE evaluation_report_detail(
                agency_id text NOT NULL,
                document_id text NOT NULL,
                case_id text NOT NULL,
                child_name text NOT NULL CHECK (length(child_name) BETWEEN 2 AND 120),
                birth_date date NOT NULL,
                evaluated_on date NOT NULL CHECK (evaluated_on>=birth_date),
                age_months integer CHECK (age_months BETWEEN 0 AND 60),
                measurements jsonb NOT NULL CHECK (jsonb_typeof(measurements)='array' AND jsonb_array_length(measurements)<=20),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,document_id),
                FOREIGN KEY(agency_id,document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['evaluation_visit','evaluation_visit_outcome','evaluation_report_detail'] LOOP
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

            CREATE FUNCTION eisc_visit_audit(p_agency text,p_actor text,p_action text,p_kind text,p_id text,p_payload jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES (p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'evaluation',p_action,p_kind,p_id,clock_timestamp(),
                    encode(sha256(convert_to(p_payload::text,'UTF8')),'hex'),p_actor,clock_timestamp())
            $$;

            CREATE FUNCTION eisc_visit_report_kinds() RETURNS SETOF text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                VALUES ('mde_report'),('mde_summary'),('mde_outside_evaluation'),('mde_eihub_summary'),('screening_report');
            $$;

            -- The evaluators who can make a visit: assigned to the evaluation of this case now.
            CREATE FUNCTION eisc_visit_evaluators(p_agency text,p_case text)
            RETURNS SETOF text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT DISTINCT u.id FROM public.user_account u JOIN public.assignment x ON x.agency_id=u.agency_id AND x.agency_user_id=u.id
                WHERE u.agency_id=p_agency AND x.case_id=p_case AND x.role='evaluator' AND x.scope='evaluation' AND 'evaluator'=ANY(u.roles)
                  AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                  AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp());
            $$;

            -- Reports whose details are compared: not replaced by a newer version, and not rejected.
            CREATE FUNCTION eisc_visit_current_details(p_agency text,p_case text)
            RETURNS TABLE(document_id text,kind text,child_name text,birth_date date,evaluated_on date,age_months integer,measurements jsonb)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT d.document_id,i.kind,d.child_name,d.birth_date,d.evaluated_on,d.age_months,d.measurements
                FROM public.evaluation_report_detail d JOIN public.mde_packet_intake i ON i.agency_id=d.agency_id AND i.id=d.document_id
                WHERE d.agency_id=p_agency AND d.case_id=p_case
                  AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=i.agency_id AND s.previous_id=i.id)
                  AND NOT EXISTS (SELECT 1 FROM public.mde_packet_review r WHERE r.agency_id=i.agency_id AND r.intake_id=i.id AND r.decision='rejected');
            $$;

            -- One flag for each detail on which the reports disagree. It lists every report with its value.
            CREATE FUNCTION eisc_visit_flags(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH r AS (SELECT * FROM public.eisc_visit_current_details(p_agency,p_case)),
                items(flag,subject,document_id,kind,value,compared) AS (
                    SELECT 'child_name',NULL::text,document_id,kind,child_name,lower(regexp_replace(btrim(child_name),'\s+',' ','g')) FROM r
                    UNION ALL SELECT 'birth_date',NULL,document_id,kind,birth_date::text,birth_date::text FROM r
                    -- The report and its summary describe the same evaluation. Other reports may come from another day.
                    UNION ALL SELECT 'evaluation_date',NULL,document_id,kind,evaluated_on::text,evaluated_on::text FROM r
                        WHERE kind IN ('mde_report','mde_summary')
                    UNION ALL SELECT 'instrument',m.domain,r.document_id,r.kind,string_agg(m.instrument,', ' ORDER BY lower(m.instrument)),
                            string_agg(DISTINCT lower(m.instrument),'|' ORDER BY lower(m.instrument))
                        FROM r CROSS JOIN LATERAL jsonb_to_recordset(r.measurements) m(domain text,instrument text,unit text)
                        GROUP BY m.domain,r.document_id,r.kind
                    UNION ALL SELECT 'unit',min(m.domain||': '||m.instrument),r.document_id,r.kind,string_agg(m.unit,', ' ORDER BY lower(m.unit)),
                            m.domain||'|'||lower(m.instrument)||'|'||string_agg(DISTINCT lower(m.unit),'|' ORDER BY lower(m.unit))
                        FROM r CROSS JOIN LATERAL jsonb_to_recordset(r.measurements) m(domain text,instrument text,unit text)
                        GROUP BY m.domain,lower(m.instrument),r.document_id,r.kind),
                grouped AS (
                    SELECT flag,CASE WHEN flag='unit' THEN split_part(compared,'|',1)||'|'||split_part(compared,'|',2) ELSE coalesce(subject,'') END AS item,
                        min(subject) AS subject,
                        jsonb_agg(jsonb_build_object('id',document_id,'kind',kind,'value',value) ORDER BY value,document_id) AS documents
                    FROM items GROUP BY 1,2 HAVING count(DISTINCT compared)>1),
                ages AS (
                    -- A stated age that the report's own dates do not explain.
                    SELECT 'age' AS flag,(extract(year FROM age(evaluated_on,birth_date))*12+extract(month FROM age(evaluated_on,birth_date)))::int::text
                            ||' months from its own dates' AS subject,
                        jsonb_build_array(jsonb_build_object('id',document_id,'kind',kind,'value',age_months::text||' months')) AS documents
                    FROM r WHERE age_months IS NOT NULL
                      AND age_months<>(extract(year FROM age(evaluated_on,birth_date))*12+extract(month FROM age(evaluated_on,birth_date)))::int)
                SELECT coalesce(jsonb_agg(jsonb_build_object('kind',f.flag,'subject',f.subject,'documents',f.documents) ORDER BY f.flag,f.subject),'[]'::jsonb)
                FROM (SELECT flag,subject,documents FROM grouped UNION ALL SELECT flag,subject,documents FROM ages) f;
            $$;

            CREATE FUNCTION eisc_visit_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_packet_access(p_agency,p_actor,p_case)),
                v AS (SELECT x.*,o.outcome,o.cancelled_by,o.note,o.recorded_by,o.created_at AS recorded_at,
                        coalesce(o.outcome,CASE WHEN x.starts_at<=clock_timestamp() THEN 'uncertain' ELSE 'planned' END) AS state
                    FROM public.evaluation_visit x LEFT JOIN public.evaluation_visit_outcome o ON o.agency_id=x.agency_id AND o.visit_id=x.id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case),
                sees AS (SELECT me.evaluates OR me.reviews AS reports FROM me)
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,
                    'plans',me.files AND me.is_open,'evaluates',me.evaluates,'reviews',me.reviews,
                    'evaluators',(SELECT coalesce(jsonb_agg(e ORDER BY e),'[]'::jsonb) FROM public.eisc_visit_evaluators(p_agency,p_case) e),
                    'counts',jsonb_build_object(
                        'planned',(SELECT count(*) FROM v WHERE state='planned'),'uncertain',(SELECT count(*) FROM v WHERE state='uncertain'),
                        'cancelled',(SELECT count(*) FROM v WHERE state='cancelled'),'completed',(SELECT count(*) FROM v WHERE state='completed')),
                    'visits',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',v.id,'start',v.starts_at,'minutes',v.minutes,'place',v.place,
                            'evaluatorId',v.evaluator_id,'plannedBy',v.planned_by,'plannedAt',v.created_at,'state',v.state,
                            'canCancel',me.files AND me.is_open AND v.outcome IS NULL,
                            'canComplete',me.is_open AND v.outcome IS NULL AND v.evaluator_id=p_actor AND me.evaluates AND v.starts_at<=clock_timestamp(),
                            'outcome',CASE WHEN v.outcome IS NOT NULL THEN jsonb_build_object('outcome',v.outcome,'cancelledBy',v.cancelled_by,
                                'note',v.note,'by',v.recorded_by,'at',v.recorded_at) END) ORDER BY v.starts_at DESC,v.id),'[]'::jsonb) FROM v),
                    'reports',CASE WHEN sees.reports THEN (SELECT coalesce(jsonb_agg(jsonb_build_object('documentId',i.id,'kind',i.kind,'filedAt',i.created_at,
                            'status',coalesce(r.decision,'waiting'),
                            'canEnter',me.evaluates AND me.is_open AND d.document_id IS NULL AND r.decision IS DISTINCT FROM 'rejected',
                            'details',CASE WHEN d.document_id IS NOT NULL THEN jsonb_build_object('childName',d.child_name,'birthDate',d.birth_date,
                                'evaluatedOn',d.evaluated_on,'ageMonths',d.age_months,'measurements',d.measurements,'by',d.entered_by,'at',d.created_at) END)
                            ORDER BY i.created_at DESC,i.id),'[]'::jsonb)
                        FROM public.mde_packet_intake i
                        LEFT JOIN public.mde_packet_review r ON r.agency_id=i.agency_id AND r.intake_id=i.id
                        LEFT JOIN public.evaluation_report_detail d ON d.agency_id=i.agency_id AND d.document_id=i.id
                        WHERE i.agency_id=c.agency_id AND i.case_id=c.id AND i.kind IN (SELECT public.eisc_visit_report_kinds())
                          AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=i.agency_id AND s.previous_id=i.id)) END,
                    'flags',CASE WHEN sees.reports THEN public.eisc_visit_flags(p_agency,p_case) END)
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN me CROSS JOIN sees
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_visit_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                -- Refuses an unknown case and a person without access, before anything is read.
                PERFORM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case)
                THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_visit_view(a,p_actor,p_case);
            END $$;

            -- Plans a visit. The same visit saved again changes nothing.
            CREATE FUNCTION eisc_visit_plan(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_referral date; saved public.evaluation_visit%ROWTYPE;
                v_id text:=p_body->>'id'; v_start timestamptz; v_minutes integer; v_place text:=p_body->>'place'; v_evaluator text:=p_body->>'evaluatorId';
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT me.files THEN RAISE EXCEPTION 'Evaluator or coordinator access required' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                BEGIN
                    v_start:=(p_body->>'start')::timestamptz;
                    v_minutes:=(p_body->>'minutes')::integer;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid visit' USING ERRCODE='22023'; END;
                SELECT c.referral_date INTO v_referral FROM public."case" c WHERE c.agency_id=a AND c.id=p_case;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v_start IS NULL OR v_minutes IS NULL OR v_minutes NOT BETWEEN 15 AND 480
                    OR coalesce(v_place,'') NOT IN ('home','telehealth','center','community')
                    OR v_start<v_referral OR v_start>clock_timestamp()+interval '365 days'
                THEN RAISE EXCEPTION 'Invalid visit' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_visit x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF saved.case_id<>p_case OR saved.starts_at<>v_start OR saved.minutes<>v_minutes OR saved.place<>v_place
                        OR saved.evaluator_id IS DISTINCT FROM v_evaluator
                    THEN RAISE EXCEPTION 'visit_id_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_visit_view(a,p_actor,p_case);
                END IF;
                IF v_evaluator IS NULL OR NOT EXISTS (SELECT 1 FROM public.eisc_visit_evaluators(a,p_case) e WHERE e=v_evaluator)
                THEN RAISE EXCEPTION 'visit_evaluator_ineligible' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_visit(agency_id,id,case_id,starts_at,minutes,place,evaluator_id,planned_by,created_at)
                VALUES(a,v_id,p_case,v_start,v_minutes,v_place,v_evaluator,p_actor,clock_timestamp());
                PERFORM public.eisc_visit_audit(a,p_actor,'evaluation_visit_planned','evaluation_visit',v_id,
                    jsonb_build_object('case',p_case,'start',v_start,'minutes',v_minutes,'place',v_place,'evaluator',v_evaluator));
                RETURN public.eisc_visit_view(a,p_actor,p_case);
            END $$;

            -- Records that a visit was cancelled, or that it took place. Only the evaluator who made it says so.
            CREATE FUNCTION eisc_visit_record_outcome(p_actor text,p_case text,p_visit text,p_outcome text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; visit public.evaluation_visit%ROWTYPE;
                saved public.evaluation_visit_outcome%ROWTYPE; v_by text; v_note text;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT * INTO visit FROM public.evaluation_visit x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_visit;
                IF NOT FOUND OR NOT me.files OR p_outcome='completed' AND (NOT me.evaluates OR visit.evaluator_id<>p_actor)
                THEN RAISE EXCEPTION 'Visit unavailable' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                v_note:=btrim(CASE WHEN p_outcome='cancelled' THEN p_body->>'reason' ELSE p_body->>'note' END);
                v_by:=CASE WHEN p_outcome='cancelled' THEN p_body->>'cancelledBy' END;
                IF p_outcome NOT IN ('cancelled','completed') OR length(coalesce(v_note,'')) NOT BETWEEN 12 AND 500
                    OR p_outcome='cancelled' AND coalesce(v_by,'') NOT IN ('family','agency','evaluator')
                THEN RAISE EXCEPTION 'Invalid outcome' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_visit_outcome o WHERE o.agency_id=a AND o.visit_id=p_visit;
                IF FOUND THEN
                    IF saved.outcome<>p_outcome OR saved.cancelled_by IS DISTINCT FROM v_by OR saved.note<>v_note
                    THEN RAISE EXCEPTION 'visit_outcome_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_visit_view(a,p_actor,p_case);
                END IF;
                IF p_outcome='completed' AND visit.starts_at>clock_timestamp() THEN RAISE EXCEPTION 'visit_not_started' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_visit_outcome(agency_id,visit_id,case_id,outcome,cancelled_by,note,recorded_by,created_at)
                VALUES(a,p_visit,p_case,p_outcome,v_by,v_note,p_actor,clock_timestamp());
                PERFORM public.eisc_visit_audit(a,p_actor,'evaluation_visit_'||p_outcome,'evaluation_visit',p_visit,
                    jsonb_build_object('case',p_case,'cancelledBy',v_by,'note',v_note));
                RETURN public.eisc_visit_view(a,p_actor,p_case);
            END $$;

            -- Records what one version of a report says. Saving the same details again changes nothing.
            CREATE FUNCTION eisc_visit_record_details(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.evaluation_report_detail%ROWTYPE;
                v_id text:=p_body->>'documentId'; v_name text:=btrim(regexp_replace(coalesce(p_body->>'childName',''),'\s+',' ','g'));
                v_birth date; v_evaluated date; v_age integer; v_measurements jsonb;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT me.evaluates OR NOT EXISTS (SELECT 1 FROM public.mde_packet_intake i WHERE i.agency_id=a AND i.case_id=p_case AND i.id=v_id
                    AND i.kind IN (SELECT public.eisc_visit_report_kinds())
                    AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=i.agency_id AND s.previous_id=i.id)
                    AND NOT EXISTS (SELECT 1 FROM public.mde_packet_review r WHERE r.agency_id=i.agency_id AND r.intake_id=i.id AND r.decision='rejected'))
                THEN RAISE EXCEPTION 'Report unavailable' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                BEGIN
                    v_birth:=(p_body->>'birthDate')::date;
                    v_evaluated:=(p_body->>'evaluatedOn')::date;
                    v_age:=(p_body->>'ageMonths')::integer;
                    SELECT jsonb_agg(jsonb_build_object('domain',m->>'domain','instrument',btrim(m->>'instrument'),'unit',btrim(m->>'unit'))
                        ORDER BY m->>'domain',lower(btrim(m->>'instrument')))
                        INTO v_measurements FROM jsonb_array_elements(p_body->'measurements') m;
                EXCEPTION WHEN data_exception OR invalid_parameter_value THEN RAISE EXCEPTION 'Invalid report details' USING ERRCODE='22023'; END;
                v_measurements:=coalesce(v_measurements,'[]'::jsonb);
                IF length(v_name) NOT BETWEEN 2 AND 120 OR v_birth IS NULL OR v_evaluated IS NULL OR v_evaluated<v_birth
                    OR v_evaluated>(clock_timestamp() AT TIME ZONE 'America/New_York')::date OR v_age NOT BETWEEN 0 AND 60
                    OR jsonb_array_length(v_measurements)>20 OR EXISTS (SELECT 1 FROM jsonb_array_elements(v_measurements) m
                        WHERE coalesce(m->>'domain','') NOT IN ('physical','cognitive','communication','social-emotional','adaptive')
                           OR length(coalesce(m->>'instrument','')) NOT BETWEEN 1 AND 120 OR length(coalesce(m->>'unit','')) NOT BETWEEN 1 AND 60)
                THEN RAISE EXCEPTION 'Invalid report details' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_report_detail d WHERE d.agency_id=a AND d.document_id=v_id;
                IF FOUND THEN
                    IF saved.child_name<>v_name OR saved.birth_date<>v_birth OR saved.evaluated_on<>v_evaluated
                        OR saved.age_months IS DISTINCT FROM v_age OR saved.measurements<>v_measurements
                    THEN RAISE EXCEPTION 'report_details_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_visit_view(a,p_actor,p_case);
                END IF;
                INSERT INTO public.evaluation_report_detail(agency_id,document_id,case_id,child_name,birth_date,evaluated_on,age_months,
                    measurements,entered_by,created_at)
                VALUES(a,v_id,p_case,v_name,v_birth,v_evaluated,v_age,v_measurements,p_actor,clock_timestamp());
                PERFORM public.eisc_visit_audit(a,p_actor,'evaluation_report_details','mde_packet_document',v_id,
                    jsonb_build_object('case',p_case,'birthDate',v_birth,'evaluatedOn',v_evaluated,'ageMonths',v_age,'measurements',v_measurements));
                RETURN public.eisc_visit_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'evaluation_visit',x.id,to_jsonb(x) FROM public.evaluation_visit x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'evaluation_visit_outcome',x.visit_id,to_jsonb(x) FROM public.evaluation_visit_outcome x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'evaluation_report_detail',x.document_id,to_jsonb(x) FROM public.evaluation_report_detail x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname LIKE 'eisc\_visit\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
