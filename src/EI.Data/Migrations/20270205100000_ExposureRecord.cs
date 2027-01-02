using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The exposure record (design page 17, "Incident drill"). M27 part 4.
//
// A supervisor with the case's reviewer export opens an exposure for a case, or for one reviewer export of it. The
// case assignments of the named accounts end at once, and while the exposure is open nobody can open or download that
// export. EISC lists every account the audit history shows acting on the case or its records, or opening the export.
// The report is due a number of days after the exposure was discovered, a policy value that defaults to seven (NYC).
// Each notification, the report to the authority and the notices to the family, is kept with its receipt. Closing
// needs the report. The audit history itself is the disclosure log and stays as it is.
[DbContext(typeof(EiscDbContext))]
[Migration("20270205100000_ExposureRecord")]
public sealed class ExposureRecord : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- The reporting deadline is proposed and approved like the other values.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb)'::regprocedure);
                v_part text:='NOT IN (''record_retention'',';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part)
                THEN RAISE EXCEPTION 'The policy proposal has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'NOT IN (''exposure_reporting'',''record_retention'',');
            END $$;

            CREATE TABLE exposure(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                export_id text,
                discovered_on date NOT NULL,
                description text NOT NULL CHECK (length(description) BETWEEN 3 AND 1000 AND description=btrim(description)),
                -- The accounts whose access to the case stopped.
                accounts text[] NOT NULL,
                reporting_days integer NOT NULL CHECK (reporting_days BETWEEN 1 AND 30),
                report_due_on date NOT NULL,
                policy_id text,
                policy_version integer,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                CHECK (report_due_on=discovered_on+reporting_days),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,export_id) REFERENCES audit_export_receipt(agency_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );

            -- Each case assignment that the exposure ended.
            CREATE TABLE exposure_access_stop(
                agency_id text NOT NULL,
                exposure_id text NOT NULL,
                assignment_id text NOT NULL,
                account_id text NOT NULL,
                ended_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,exposure_id,assignment_id),
                FOREIGN KEY(agency_id,exposure_id) REFERENCES exposure(agency_id,id)
            );

            CREATE TABLE exposure_notification(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                exposure_id text NOT NULL,
                case_id text NOT NULL,
                -- The report to the authority, or a notice to the family or another person.
                kind text NOT NULL CHECK (kind IN ('report','notice')),
                recipient text NOT NULL CHECK (length(recipient) BETWEEN 2 AND 200 AND recipient=btrim(recipient)),
                method text NOT NULL CHECK (method IN ('mail','email','phone','in_person','portal')),
                sent_on date NOT NULL,
                summary text NOT NULL CHECK (length(summary) BETWEEN 3 AND 1000 AND summary=btrim(summary)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,exposure_id) REFERENCES exposure(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id)
            );

            CREATE TABLE exposure_receipt(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                notification_id text NOT NULL,
                case_id text NOT NULL,
                received_on date NOT NULL,
                evidence text NOT NULL CHECK (length(evidence) BETWEEN 3 AND 500 AND evidence=btrim(evidence)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,notification_id),
                FOREIGN KEY(agency_id,notification_id) REFERENCES exposure_notification(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id)
            );

            CREATE TABLE exposure_closure(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                exposure_id text NOT NULL,
                case_id text NOT NULL,
                closed_on date NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 1000 AND reason=btrim(reason)),
                closed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,exposure_id),
                FOREIGN KEY(agency_id,exposure_id) REFERENCES exposure(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['exposure','exposure_access_stop','exposure_notification','exposure_receipt','exposure_closure'] LOOP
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

            -- Days to report an exposure, from the approved value on the day it was discovered. Seven without one.
            CREATE FUNCTION eisc_exposure_terms(p_agency text,p_day date,OUT reporting_days integer,OUT policy_id text,OUT policy_version integer)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH value AS (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r WHERE r.agency_id=p_agency
                    AND r.activity='exposure_reporting'
                    AND p_day BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity') ORDER BY r.id,r.version DESC),
                one AS (SELECT * FROM value WHERE (SELECT count(*) FROM value)=1)
                SELECT coalesce((SELECT (o.rule_json->>'reporting_days')::integer FROM one o),7),
                    (SELECT o.id FROM one o),(SELECT o.version FROM one o);
            $$;

            -- Everyone the audit history shows acting on the case or on any of its records, or on the export.
            CREATE FUNCTION eisc_exposure_viewers(p_agency text,p_case text,p_export text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
            DECLARE r record; v_targets text[]:=ARRAY[p_case]; v_ids text[]; v_result jsonb;
            BEGIN
                IF p_export IS NOT NULL THEN
                    v_targets:=ARRAY[p_export];
                ELSE
                    FOR r IN SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                        WHERE n.nspname='public' AND c.relkind='r'
                          AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attname='case_id' AND NOT a.attisdropped)
                          AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attname='id' AND NOT a.attisdropped
                              AND a.atttypid='text'::regtype)
                    LOOP
                        EXECUTE format('SELECT array_agg(t.id) FROM public.%I t WHERE t.agency_id=$1 AND t.case_id=$2',r.relname)
                            INTO v_ids USING p_agency,p_case;
                        v_targets:=v_targets||coalesce(v_ids,ARRAY[]::text[]);
                    END LOOP;
                END IF;
                SELECT coalesce(jsonb_agg(jsonb_build_object('accountId',v.actor_id,'username',u.username,'roles',to_jsonb(u.roles),
                        'actions',v.actions,'events',v.events,'first',v.first_at,'last',v.last_at) ORDER BY v.first_at,v.actor_id),'[]'::jsonb)
                INTO v_result
                FROM (SELECT e.actor_id,count(*) AS events,min(e."at") AS first_at,max(e."at") AS last_at,
                        jsonb_agg(DISTINCT e.action) AS actions
                    FROM public.audit_event e WHERE e.agency_id=p_agency AND e.target_id=ANY(v_targets) GROUP BY e.actor_id) v
                LEFT JOIN public.user_account u ON u.agency_id=p_agency AND u.id=v.actor_id;
                RETURN v_result;
            END $$;

            CREATE FUNCTION eisc_exposure_item(p_agency text,e public.exposure,p_today date)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH n AS (SELECT * FROM public.exposure_notification x WHERE x.agency_id=p_agency AND x.exposure_id=e.id),
                c AS (SELECT * FROM public.exposure_closure x WHERE x.agency_id=p_agency AND x.exposure_id=e.id),
                reported AS (SELECT min(sent_on) AS d FROM n WHERE n.kind='report')
                SELECT jsonb_build_object('id',e.id,'caseId',e.case_id,'exportId',e.export_id,'discoveredOn',e.discovered_on,
                    'description',e.description,'accounts',to_jsonb(e.accounts),'reportingDays',e.reporting_days,
                    'reportDueOn',e.report_due_on,'daysLeft',e.report_due_on-p_today,'policyId',e.policy_id,'policyVersion',e.policy_version,
                    'openedBy',e.opened_by,'at',e.created_at,'reportedOn',(SELECT d FROM reported),
                    'status',CASE WHEN EXISTS (SELECT 1 FROM c) THEN 'closed'
                        WHEN (SELECT d FROM reported) IS NOT NULL THEN CASE WHEN (SELECT d FROM reported)<=e.report_due_on
                            THEN 'reported' ELSE 'reported_late' END
                        WHEN p_today>e.report_due_on THEN 'overdue' ELSE 'open' END,
                    'stopped',coalesce((SELECT jsonb_agg(jsonb_build_object('assignmentId',s.assignment_id,'accountId',s.account_id,
                        'endedAt',s.ended_at) ORDER BY s.account_id,s.assignment_id) FROM public.exposure_access_stop s
                        WHERE s.agency_id=p_agency AND s.exposure_id=e.id),'[]'::jsonb),
                    'notifications',coalesce((SELECT jsonb_agg(jsonb_build_object('id',n.id,'kind',n.kind,'recipient',n.recipient,
                        'method',n.method,'sentOn',n.sent_on,'summary',n.summary,'enteredBy',n.entered_by,'at',n.created_at,
                        'receipt',(SELECT jsonb_build_object('id',r.id,'receivedOn',r.received_on,'evidence',r.evidence,
                            'enteredBy',r.entered_by,'at',r.created_at) FROM public.exposure_receipt r
                            WHERE r.agency_id=p_agency AND r.notification_id=n.id)) ORDER BY n.sent_on,n.created_at,n.id) FROM n),'[]'::jsonb),
                    'closure',(SELECT jsonb_build_object('id',c.id,'closedOn',c.closed_on,'reason',c.reason,'closedBy',c.closed_by,'at',c.created_at)
                        FROM c));
            $$;

            -- The supervisor of the case: a current supervisor with its reviewer export.
            CREATE FUNCTION eisc_exposure_access(p_agency text,p_actor text,p_case text)
            RETURNS date LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE me record;
            BEGIN
                SELECT * INTO me FROM public.eisc_inspection_access(p_agency,p_actor,p_case);
                IF me.acting_as<>'supervisor' THEN RAISE EXCEPTION 'Supervisor with the audit export required' USING ERRCODE='42501'; END IF;
                RETURN me.today;
            END $$;

            CREATE FUNCTION eisc_exposure_read(p_actor text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); e public.exposure%ROWTYPE; v_today date;
            BEGIN
                SELECT * INTO e FROM public.exposure x WHERE x.agency_id=a AND x.id=p_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exposure access denied' USING ERRCODE='42501'; END IF;
                v_today:=public.eisc_exposure_access(a,p_actor,e.case_id);
                RETURN public.eisc_exposure_item(a,e,v_today)
                    ||jsonb_build_object('viewers',public.eisc_exposure_viewers(a,e.case_id,e.export_id));
            END $$;

            -- The exposures of every case the supervisor has, newest first.
            CREATE FUNCTION eisc_exposure_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp(); v_today date;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND 'supervisor'=ANY(u.roles)) THEN RAISE EXCEPTION 'Supervisor required' USING ERRCODE='42501'; END IF;
                SELECT (v_now AT TIME ZONE g.iana_tz)::date INTO v_today FROM public.agency g WHERE g.id=a;
                RETURN jsonb_build_object('today',v_today,'exposures',coalesce((SELECT jsonb_agg(public.eisc_exposure_item(a,e,v_today)
                        ORDER BY e.created_at DESC,e.id)
                    FROM public.exposure e WHERE e.agency_id=a AND EXISTS (SELECT 1 FROM public.assignment x
                        WHERE x.agency_id=a AND x.case_id=e.case_id AND x.agency_user_id=p_actor AND x.role='supervisor'
                          AND x.scope='audit_export' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))),'[]'::jsonb));
            END $$;

            -- Opening an exposure, a notification, its receipt, or closing. The same id with the same content returns the
            -- exposure again.
            CREATE FUNCTION eisc_exposure_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_kind text:=p_body->>'kind'; v_id text:=p_body->>'id';
                v_at timestamptz:=clock_timestamp(); v_today date; t record; x record;
                e public.exposure%ROWTYPE; old_e public.exposure%ROWTYPE;
                n public.exposure_notification%ROWTYPE; old_n public.exposure_notification%ROWTYPE;
                r public.exposure_receipt%ROWTYPE; old_r public.exposure_receipt%ROWTYPE;
                c public.exposure_closure%ROWTYPE; old_c public.exposure_closure%ROWTYPE;
            BEGIN
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR coalesce(v_kind,'') NOT IN ('open','notification','receipt','close')
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['kind','id']||CASE v_kind
                        WHEN 'open' THEN ARRAY['caseId','exportId','discoveredOn','description','accounts']
                        WHEN 'notification' THEN ARRAY['exposureId','type','recipient','method','sentOn','summary']
                        WHEN 'receipt' THEN ARRAY['notificationId','receivedOn','evidence']
                        ELSE ARRAY['exposureId','closedOn','reason'] END))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;

                IF v_kind='open' THEN
                    IF NOT EXISTS (SELECT 1 FROM public."case" z WHERE z.agency_id=a AND z.id=p_body->>'caseId')
                    THEN RAISE EXCEPTION 'Exposure access denied' USING ERRCODE='42501'; END IF;
                    v_today:=public.eisc_exposure_access(a,p_actor,p_body->>'caseId');
                    IF jsonb_typeof(p_body->'accounts') IS DISTINCT FROM 'array' OR jsonb_array_length(p_body->'accounts')>20
                        OR EXISTS (SELECT 1 FROM jsonb_array_elements(p_body->'accounts') v WHERE jsonb_typeof(v)<>'string')
                    THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                    BEGIN
                        SELECT * INTO t FROM public.eisc_exposure_terms(a,(p_body->>'discoveredOn')::date);
                        e:=ROW(a,v_id,p_body->>'caseId',nullif(p_body->>'exportId',''),(p_body->>'discoveredOn')::date,
                            btrim(p_body->>'description'),ARRAY(SELECT DISTINCT v FROM jsonb_array_elements_text(p_body->'accounts') v ORDER BY v),
                            t.reporting_days,(p_body->>'discoveredOn')::date+t.reporting_days,t.policy_id,t.policy_version,p_actor,v_at);
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023';
                    END;
                    IF e.discovered_on IS NULL OR e.discovered_on>v_today OR e.discovered_on<v_today-365
                        OR coalesce(length(e.description),0) NOT BETWEEN 3 AND 1000
                        OR (e.export_id IS NULL AND cardinality(e.accounts)=0)
                        OR p_actor=ANY(e.accounts)
                        OR EXISTS (SELECT 1 FROM unnest(e.accounts) v WHERE NOT EXISTS (SELECT 1 FROM public.user_account u
                            WHERE u.agency_id=a AND u.id=v))
                        OR (e.export_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.audit_export_receipt z
                            WHERE z.agency_id=a AND z.id=e.export_id AND z.case_id=e.case_id))
                    THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_e FROM public.exposure z WHERE z.agency_id=a AND z.id=v_id;
                    IF FOUND THEN
                        IF (to_jsonb(old_e)-ARRAY['created_at','reporting_days','report_due_on','policy_id','policy_version'])
                            IS DISTINCT FROM (to_jsonb(e)-ARRAY['created_at','reporting_days','report_due_on','policy_id','policy_version'])
                        THEN RAISE EXCEPTION 'exposure_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_exposure_read(p_actor,v_id);
                    END IF;
                    INSERT INTO public.exposure VALUES (e.*);
                    -- Access by the named accounts stops at once.
                    FOR x IN UPDATE public.assignment s SET "end"=v_at
                        WHERE s.agency_id=a AND s.case_id=e.case_id AND s.agency_user_id=ANY(e.accounts)
                          AND s."start"<=v_at AND (s."end" IS NULL OR s."end">v_at)
                        RETURNING s.id,s.agency_user_id
                    LOOP
                        INSERT INTO public.exposure_access_stop VALUES (a,e.id,x.id,x.agency_user_id,v_at);
                    END LOOP;
                    PERFORM public.eisc_document_audit(a,p_actor,'exposure_opened','case',e.case_id,to_jsonb(e));
                    RETURN public.eisc_exposure_read(p_actor,v_id);
                END IF;

                IF v_kind='receipt' THEN
                    SELECT * INTO old_n FROM public.exposure_notification z WHERE z.agency_id=a AND z.id=p_body->>'notificationId';
                ELSE
                    SELECT z.* INTO old_n FROM public.exposure_notification z WHERE false;
                    old_n.exposure_id:=p_body->>'exposureId';
                END IF;
                SELECT * INTO old_e FROM public.exposure z WHERE z.agency_id=a AND z.id=old_n.exposure_id FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                v_today:=public.eisc_exposure_access(a,p_actor,old_e.case_id);

                IF v_kind='notification' THEN
                    BEGIN
                        n:=ROW(a,v_id,old_e.id,old_e.case_id,p_body->>'type',
                            btrim(p_body->>'recipient'),p_body->>'method',(p_body->>'sentOn')::date,btrim(p_body->>'summary'),p_actor,v_at);
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023';
                    END;
                    IF coalesce(n.kind,'') NOT IN ('report','notice') OR n.sent_on IS NULL OR n.sent_on>v_today
                        OR n.sent_on<old_e.discovered_on OR coalesce(length(n.recipient),0) NOT BETWEEN 2 AND 200
                        OR coalesce(n.method,'') NOT IN ('mail','email','phone','in_person','portal')
                        OR coalesce(length(n.summary),0) NOT BETWEEN 3 AND 1000
                    THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_n FROM public.exposure_notification z WHERE z.agency_id=a AND z.id=v_id;
                    IF FOUND THEN
                        IF (to_jsonb(old_n)-'created_at') IS DISTINCT FROM (to_jsonb(n)-'created_at')
                        THEN RAISE EXCEPTION 'exposure_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_exposure_read(p_actor,old_e.id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM public.exposure_closure z WHERE z.agency_id=a AND z.exposure_id=old_e.id)
                    THEN RAISE EXCEPTION 'exposure_closed' USING ERRCODE='23514'; END IF;
                    INSERT INTO public.exposure_notification VALUES (n.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'exposure_'||n.kind,'case',old_e.case_id,to_jsonb(n));
                    RETURN public.eisc_exposure_read(p_actor,old_e.id);
                END IF;

                IF v_kind='receipt' THEN
                    BEGIN
                        r:=ROW(a,v_id,old_n.id,old_e.case_id,(p_body->>'receivedOn')::date,btrim(p_body->>'evidence'),p_actor,v_at);
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023';
                    END;
                    IF r.received_on IS NULL OR r.received_on>v_today OR r.received_on<old_n.sent_on
                        OR coalesce(length(r.evidence),0) NOT BETWEEN 3 AND 500
                    THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_r FROM public.exposure_receipt z WHERE z.agency_id=a AND z.id=v_id;
                    IF FOUND THEN
                        IF (to_jsonb(old_r)-'created_at') IS DISTINCT FROM (to_jsonb(r)-'created_at')
                        THEN RAISE EXCEPTION 'exposure_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_exposure_read(p_actor,old_e.id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM public.exposure_receipt z WHERE z.agency_id=a AND z.notification_id=old_n.id)
                    THEN RAISE EXCEPTION 'exposure_receipt_recorded' USING ERRCODE='23514'; END IF;
                    INSERT INTO public.exposure_receipt VALUES (r.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'exposure_receipt','case',old_e.case_id,to_jsonb(r));
                    RETURN public.eisc_exposure_read(p_actor,old_e.id);
                END IF;

                BEGIN
                    c:=ROW(a,v_id,old_e.id,old_e.case_id,(p_body->>'closedOn')::date,btrim(p_body->>'reason'),p_actor,v_at);
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023';
                END;
                IF c.closed_on IS NULL OR c.closed_on>v_today OR c.closed_on<old_e.discovered_on
                    OR coalesce(length(c.reason),0) NOT BETWEEN 3 AND 1000
                THEN RAISE EXCEPTION 'Invalid exposure' USING ERRCODE='22023'; END IF;
                SELECT * INTO old_c FROM public.exposure_closure z WHERE z.agency_id=a AND z.id=v_id;
                IF FOUND THEN
                    IF (to_jsonb(old_c)-'created_at') IS DISTINCT FROM (to_jsonb(c)-'created_at')
                    THEN RAISE EXCEPTION 'exposure_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_exposure_read(p_actor,old_e.id);
                END IF;
                IF EXISTS (SELECT 1 FROM public.exposure_closure z WHERE z.agency_id=a AND z.exposure_id=old_e.id)
                THEN RAISE EXCEPTION 'exposure_closed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.exposure_notification z WHERE z.agency_id=a AND z.exposure_id=old_e.id AND z.kind='report')
                THEN RAISE EXCEPTION 'exposure_unreported' USING ERRCODE='23514'; END IF;
                INSERT INTO public.exposure_closure VALUES (c.*);
                PERFORM public.eisc_document_audit(a,p_actor,'exposure_closed','case',old_e.case_id,to_jsonb(c));
                RETURN public.eisc_exposure_read(p_actor,old_e.id);
            END $$;

            -- Nobody opens or downloads an export while an exposure of it is open.
            CREATE FUNCTION eisc_export_release_check(p_export text)
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
            BEGIN
                IF EXISTS (SELECT 1 FROM public.exposure e WHERE e.agency_id=a AND e.export_id=p_export
                    AND NOT EXISTS (SELECT 1 FROM public.exposure_closure c WHERE c.agency_id=e.agency_id AND c.exposure_id=e.id))
                THEN RAISE EXCEPTION 'export_exposed' USING ERRCODE='23514'; END IF;
            END $$;

            -- The reviewer export of the case holds its exposures.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'exposure',x.id,to_jsonb(x) FROM public.exposure x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'exposure_access_stop',s.exposure_id||':'||s.assignment_id,to_jsonb(s) FROM public.exposure_access_stop s
                    JOIN public.exposure x ON x.agency_id=s.agency_id AND x.id=s.exposure_id WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'exposure_notification',x.id,to_jsonb(x) FROM public.exposure_notification x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'exposure_receipt',x.id,to_jsonb(x) FROM public.exposure_receipt x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'exposure_closure',x.id,to_jsonb(x) FROM public.exposure_closure x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_exposure_terms(text,date),eisc_exposure_viewers(text,text,text),
                eisc_exposure_item(text,exposure,date),eisc_exposure_access(text,text,text),eisc_exposure_read(text,text),
                eisc_exposure_list(text),eisc_exposure_record(text,jsonb),eisc_export_release_check(text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
