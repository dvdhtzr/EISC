using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the coordinator enter the plan that the family signed, and an independent supervisor
// approve it against the original. The approval creates the plan, the accepted services and
// their first authorizations together.
[DbContext(typeof(EiscDbContext))]
[Migration("20270105100000_PlanEntry")]
public sealed class PlanEntry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE plan_entry(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                upload_id text NOT NULL,
                signed_on date NOT NULL,
                effective_from date NOT NULL CHECK (effective_from>=signed_on),
                effective_to date CHECK (effective_to>=effective_from),
                outcomes jsonb NOT NULL CHECK (jsonb_typeof(outcomes)='array'),
                -- Includes the services that the family declined.
                services jsonb NOT NULL CHECK (jsonb_typeof(services)='array'),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE plan_entry_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                entry_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                plan_id text CHECK ((plan_id IS NOT NULL)=(decision='approved')),
                plan_version integer CHECK ((plan_version IS NOT NULL)=(decision='approved')),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,entry_id),
                FOREIGN KEY(agency_id,case_id,entry_id) REFERENCES plan_entry(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,plan_id,plan_version) REFERENCES plan(agency_id,case_id,id,version),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['plan_entry','plan_entry_review'] LOOP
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

            -- What a plan may say. A declined service has no authorization, and at least one is accepted.
            CREATE FUNCTION eisc_plan_entry_valid(p_outcomes jsonb,p_services jsonb)
            RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce(jsonb_array_length(p_outcomes) BETWEEN 1 AND 20 AND jsonb_array_length(p_services) BETWEEN 1 AND 20
                    AND (SELECT bool_and(length(o) BETWEEN 5 AND 500 AND o=btrim(o)) FROM jsonb_array_elements_text(p_outcomes) o)
                    AND (SELECT bool_or(s.accepted) AND count(s."authorization"->>'number')=count(DISTINCT s."authorization"->>'number') AND bool_and(coalesce(
                            s.accepted IS NOT NULL AND s.minutes BETWEEN 1 AND 480
                            AND CASE WHEN s.discipline='service_coordination' THEN s.mode='coordination' AND s."weeklyVisits" IS NULL AND s.location IS NULL
                                ELSE s.discipline IN ('speech','special_instruction','physical_therapy','occupational_therapy')
                                    AND s."weeklyVisits" BETWEEN 1 AND 14 AND CASE WHEN s.mode IN ('home','telehealth') THEN s.location IS NULL
                                        ELSE s.mode IN ('community','facility') AND length(s.location) BETWEEN 2 AND 200 AND s.location=btrim(s.location) END END
                            AND (coalesce(jsonb_typeof(s."authorization"),'null')='null' OR s.accepted
                                AND s."authorization"->>'number' ~ '^[A-Za-z0-9][A-Za-z0-9./-]{1,49}$'
                                AND (s."authorization"->>'endsOn')::date>=(s."authorization"->>'startsOn')::date
                                AND (s."authorization"->>'units')::integer BETWEEN 1 AND 10000),false))
                        FROM jsonb_to_recordset(p_services) s(discipline text,accepted boolean,"weeklyVisits" integer,minutes integer,
                            mode text,location text,"authorization" jsonb)),false);
            $$;

            -- An authorization number names one authorization of the agency.
            CREATE FUNCTION eisc_plan_entry_number_used(p_agency text,p_services jsonb)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM jsonb_array_elements(p_services) s JOIN public."authorization" z
                    ON z.agency_id=p_agency AND z.id=s->'authorization'->>'number');
            $$;

            -- The coordinator needs the assignment for plans too.
            CREATE FUNCTION eisc_plan_entry_access(p_agency text,p_actor text,p_case text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                    AND (x.role,x.scope) IN (('coordinator','plans'),('supervisor','documents_review'))
                    AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()));
            $$;

            CREATE FUNCTION eisc_plan_entry_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,'referralDate',c.referral_date,
                    'hasAccess',x.allowed,'hasPlan',x.has_plan,
                    'canEnter',x.allowed AND me.is_open AND NOT x.has_plan AND c.assigned_coordinator_id=p_actor AND NOT EXISTS (
                        SELECT 1 FROM public.plan_entry n WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND NOT EXISTS (
                            SELECT 1 FROM public.plan_entry_review r WHERE r.agency_id=n.agency_id AND r.entry_id=n.id)),
                    'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.eisc_document_latest(p_agency,p_case) l
                            ON l.upload_id=d.id AND l.decision='verified' AND l.kind='family_plan'
                        WHERE x.allowed AND d.agency_id=c.agency_id AND d.case_id=c.id),
                    'entries',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',n.id,'status',coalesce(r.decision,'pending'),
                            'signedOn',n.signed_on,'effectiveFrom',n.effective_from,'effectiveTo',n.effective_to,'outcomes',n.outcomes,'services',n.services,
                            'enteredBy',n.entered_by,'enteredAt',n.created_at,
                            'document',jsonb_build_object('id',d.id,'label',d.label,'mediaType',b.content_type,
                                'openedByMe',EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=d.agency_id
                                    AND o.upload_id=d.id AND o.opened_by=p_actor)),
                            'canReview',r.id IS NULL AND me.is_open AND me.independent AND author.person_id<>me.person,
                            'review',CASE WHEN r.id IS NOT NULL THEN jsonb_build_object('finding',r.finding,'by',r.reviewed_by,'at',r.created_at,
                                'planId',r.plan_id,'planVersion',r.plan_version) END)
                            ORDER BY n.created_at DESC,n.id),'[]'::jsonb)
                        FROM public.plan_entry n
                        JOIN public.case_document_upload d ON d.agency_id=n.agency_id AND d.id=n.upload_id
                        JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        JOIN public.user_account author ON author.agency_id=n.agency_id AND author.id=n.entered_by
                        LEFT JOIN public.plan_entry_review r ON r.agency_id=n.agency_id AND r.entry_id=n.id
                        WHERE x.allowed AND n.agency_id=c.agency_id AND n.case_id=c.id))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN LATERAL public.eisc_document_access(p_agency,p_actor,p_case) me
                CROSS JOIN LATERAL (SELECT public.eisc_plan_entry_access(p_agency,p_actor,p_case) AS allowed,
                    EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=c.agency_id AND p.case_id=c.id) AS has_plan) x
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_plan_entry_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_plan_entry_add(p_actor text,p_case text,p_id text,p_upload text,p_signed date,p_from date,p_to date,
                p_outcomes text,p_services text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; n public.plan_entry%ROWTYPE; v_referral date;
                v_outcomes jsonb:=p_outcomes::jsonb; v_services jsonb:=p_services::jsonb;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT c.referral_date INTO v_referral FROM public."case" c
                    WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND OR NOT public.eisc_plan_entry_access(a,p_actor,p_case)
                THEN RAISE EXCEPTION 'Coordinator of the case with access to plans required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR p_signed IS NULL OR p_from IS NULL OR p_signed<v_referral OR p_signed>me.today
                    OR p_from<p_signed OR p_to<p_from OR NOT public.eisc_plan_entry_valid(v_outcomes,v_services)
                THEN RAISE EXCEPTION 'Invalid plan' USING ERRCODE='22023'; END IF;
                SELECT * INTO n FROM public.plan_entry x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (n.case_id,n.upload_id,n.signed_on,n.effective_from,n.effective_to,n.outcomes,n.services,n.entered_by)
                        IS DISTINCT FROM (p_case,p_upload,p_signed,p_from,p_to,v_outcomes,v_services,p_actor)
                    THEN RAISE EXCEPTION 'plan_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=a AND p.case_id=p_case)
                THEN RAISE EXCEPTION 'plan_exists' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan_entry x WHERE x.agency_id=a AND x.case_id=p_case AND NOT EXISTS (
                    SELECT 1 FROM public.plan_entry_review r WHERE r.agency_id=a AND r.entry_id=x.id))
                THEN RAISE EXCEPTION 'plan_pending' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                    WHERE l.upload_id=p_upload AND l.decision='verified' AND l.kind='family_plan')
                THEN RAISE EXCEPTION 'plan_document_unverified' USING ERRCODE='23514'; END IF;
                IF public.eisc_plan_entry_number_used(a,v_services) THEN RAISE EXCEPTION 'plan_authorization_used' USING ERRCODE='23514'; END IF;
                INSERT INTO public.plan_entry(agency_id,id,case_id,upload_id,signed_on,effective_from,effective_to,outcomes,services,entered_by,created_at)
                VALUES(a,p_id,p_case,p_upload,p_signed,p_from,p_to,v_outcomes,v_services,p_actor,clock_timestamp()) RETURNING * INTO n;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_entered','plan_entry',p_id,to_jsonb(n));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_plan_entry_decide(p_actor text,p_case text,p_entry text,p_id text,p_decision text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; n public.plan_entry%ROWTYPE; r public.plan_entry_review%ROWTYPE;
                s record; v_finding text:=btrim(p_finding); v_plan text; v_service text; v_number text; v_now timestamptz;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO n FROM public.plan_entry x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_entry;
                IF NOT FOUND OR NOT me.independent OR me.person=(SELECT u.person_id FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=n.entered_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('approved','rejected')
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid plan decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO r FROM public.plan_entry_review x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.entry_id,r.decision,r.finding,r.reviewed_by) IS DISTINCT FROM (p_entry,p_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'plan_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan_entry_review x WHERE x.agency_id=a AND x.entry_id=p_entry)
                THEN RAISE EXCEPTION 'plan_decided' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=a AND o.upload_id=n.upload_id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;

                v_now:=clock_timestamp();
                IF p_decision='approved' THEN
                    IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                        WHERE l.upload_id=n.upload_id AND l.decision='verified' AND l.kind='family_plan')
                    THEN RAISE EXCEPTION 'plan_document_unverified' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=a AND p.case_id=p_case)
                    THEN RAISE EXCEPTION 'plan_exists' USING ERRCODE='23514'; END IF;
                    IF public.eisc_plan_entry_number_used(a,n.services) THEN RAISE EXCEPTION 'plan_authorization_used' USING ERRCODE='23514'; END IF;
                    v_plan:='IFSP-'||upper(left(p_entry,12));
                    -- The signed form shows a day, so the plan counts from the start of it.
                    INSERT INTO public.plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                    SELECT a,v_plan,p_case,1,n.signed_on::timestamp AT TIME ZONE g.iana_tz,n.effective_from,n.effective_to,d.blob_id,p_actor,v_now
                    FROM public.case_document_upload d JOIN public.agency g ON g.id=d.agency_id WHERE d.agency_id=a AND d.id=n.upload_id;
                    FOR s IN SELECT x.value AS v,x.ordinality AS n FROM jsonb_array_elements(n.services) WITH ORDINALITY x
                        WHERE (x.value->>'accepted')::boolean LOOP
                        v_service:='SVC-'||upper(left(p_entry,12))||'-'||s.n;
                        INSERT INTO public.service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,duration_minutes,mode,location,
                            status,created_by,created_at)
                        VALUES(a,v_service,p_case,v_plan,1,s.v->>'discipline',coalesce((s.v->>'weeklyVisits')||'x weekly','as authorized'),
                            (s.v->>'minutes')::integer,s.v->>'mode',
                            coalesce(s.v->>'location',CASE s.v->>'mode' WHEN 'coordination' THEN 'agency' WHEN 'telehealth' THEN 'video' ELSE 'home' END),
                            CASE WHEN s.v->>'discipline'='service_coordination' THEN 'in_progress' ELSE 'accepted_no_first_visit' END,p_actor,v_now);
                        v_number:=s.v->'authorization'->>'number';
                        IF v_number IS NOT NULL THEN
                            INSERT INTO public."authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                            VALUES(a,v_number,1,v_service,(s.v->'authorization'->>'startsOn')::date,(s.v->'authorization'->>'endsOn')::date,
                                (s.v->'authorization'->>'units')::integer,p_actor,v_now);
                            UPDATE public.service x SET authorization_id=v_number,authorization_version=1 WHERE x.agency_id=a AND x.id=v_service;
                        END IF;
                    END LOOP;
                END IF;
                INSERT INTO public.plan_entry_review(agency_id,id,case_id,entry_id,decision,finding,plan_id,plan_version,reviewed_by,created_at)
                VALUES(a,p_id,p_case,p_entry,p_decision,v_finding,v_plan,CASE WHEN v_plan IS NOT NULL THEN 1 END,p_actor,v_now) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_'||p_decision,'plan_entry',p_entry,to_jsonb(r));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            -- The signed plan is a kind of document, administrators can grant the coordinator access to
            -- plans, and the supervisor's list counts entered plans.
            DO $$
            DECLARE x record; v_old text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('eisc_document_kind(text)','''attendance_page'',','''attendance_page'',''family_plan'','),
                    ('eisc_case_access_role(text)','(''transition'',''staffing'')','(''transition'',''staffing'',''plans'')'),
                    ('eisc_document_cases(text)','''names'',(SELECT count(*)',
                     '''plans'',(SELECT count(*) FROM public.plan_entry n WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND c.status=''open'' AND NOT EXISTS (SELECT 1 FROM public.plan_entry_review r WHERE r.agency_id=n.agency_id AND r.entry_id=n.id)),''names'',(SELECT count(*)')
                    ) v(f,old_text,new_text) LOOP
                    v_old:=pg_get_functiondef(x.f::regprocedure);
                    IF (length(v_old)-length(replace(v_old,x.old_text,'')))<>length(x.old_text)
                    THEN RAISE EXCEPTION '% has an unexpected definition',x.f; END IF;
                    EXECUTE replace(v_old,x.old_text,x.new_text);
                END LOOP;
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'plan_entry',x.id,to_jsonb(x) FROM public.plan_entry x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'plan_entry_review',x.id,to_jsonb(x) FROM public.plan_entry_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND p.proname LIKE 'eisc\_plan\_entry\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
