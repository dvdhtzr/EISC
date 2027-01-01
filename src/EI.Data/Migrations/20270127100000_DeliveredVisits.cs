using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Delivered therapy visits (design page 14). The coordinator records each visit from the provider's signed session
// note: the provider, the start, the minutes and how it was delivered. Session notes and caregiver logs are new
// document kinds, which a supervisor verifies as before. A caregiver log can be added to a visit later. A parent's
// report of a visit is kept too, marked as the parent's, and never stands in for a session note. An administrator
// records each therapy provider under Who can bill, with their discipline and provider number. Providers have no
// login for now. Nothing here is billed yet: visit claims come later.
[DbContext(typeof(EiscDbContext))]
[Migration("20270127100000_DeliveredVisits")]
public sealed class DeliveredVisits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_document_kind(text)'::regprocedure); v_part text:='''authorization'',';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The document kinds have an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'''authorization'',''session_note'',''caregiver_log'',');
            END $$;

            -- A therapy provider is a record of who can bill, with a discipline, a name and a provider number.
            ALTER TABLE billing_authority ADD COLUMN discipline text
                CHECK (discipline IN ('speech','special_instruction','physical_therapy','occupational_therapy'));
            DO $$
            DECLARE c record;
            BEGIN
                FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='public.billing_authority'::regclass AND contype='c'
                    AND (pg_get_constraintdef(oid) LIKE '%''entity''::text) = (name IS NOT NULL)%'
                      OR pg_get_constraintdef(oid) LIKE '%''agreement''::text, ''enrollment''::text, ''rendering''::text%') LOOP
                    EXECUTE format('ALTER TABLE public.billing_authority DROP CONSTRAINT %I',c.conname);
                END LOOP;
            END $$;
            ALTER TABLE billing_authority
                ADD CONSTRAINT billing_authority_kind_known CHECK (kind IN ('entity','agreement','enrollment','rendering','provider','end')),
                ADD CONSTRAINT billing_authority_named CHECK ((kind IN ('entity','provider'))=(name IS NOT NULL)
                    AND (kind IN ('entity','provider'))=(provider_number IS NOT NULL)),
                ADD CONSTRAINT billing_authority_provider_discipline CHECK ((kind='provider')=(discipline IS NOT NULL));
            DO $$
            BEGIN
                IF (SELECT count(*) FROM pg_constraint WHERE conrelid='public.billing_authority'::regclass AND contype='c'
                    AND pg_get_constraintdef(oid) LIKE '%''entity''%') <> 2
                THEN RAISE EXCEPTION 'The billing authority checks have an unexpected definition'; END IF;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_billing_authority_view(p_agency text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object(
                    'today',(SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date FROM public.agency g WHERE g.id=p_agency),
                    'records',coalesce((SELECT jsonb_agg(jsonb_build_object('id',r.id,'kind',r.kind,'name',r.name,
                        'providerNumber',r.provider_number,'discipline',r.discipline,'route',r.route,'accountId',r.account_id,
                        'endsId',r.ends_id,'startsOn',r.starts_on,'endsOn',r.ends_on,
                        'endedOn',(SELECT e.ends_on FROM public.billing_authority e WHERE e.agency_id=r.agency_id AND e.ends_id=r.id),
                        'reference',r.reference,'basis',r.basis,'note',r.note,'enteredBy',r.entered_by,'createdAt',r.created_at)
                        ORDER BY r.created_at,r.id) FROM public.billing_authority r WHERE r.agency_id=p_agency),'[]'::jsonb),
                    'people',coalesce((SELECT jsonb_agg(jsonb_build_object('accountId',u.id,
                        'name',coalesce(p.display_name,u.username)) ORDER BY u.id)
                        FROM public.user_account u LEFT JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=p_agency AND 'coordinator'=ANY(u.roles)),'[]'::jsonb));
            $$;

            CREATE OR REPLACE FUNCTION eisc_billing_authority_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); r public.billing_authority%ROWTYPE;
                old public.billing_authority%ROWTYPE; target public.billing_authority%ROWTYPE; today date;
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin']);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k NOT IN ('id','kind','name','providerNumber','discipline','route','accountId','endsId','startsOn','endsOn',
                        'reference','basis','note'))
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO today FROM public.agency g WHERE g.id=a;
                BEGIN
                    r.agency_id:=a; r.id:=p_body->>'id'; r.kind:=p_body->>'kind';
                    r.name:=nullif(btrim(p_body->>'name'),''); r.provider_number:=nullif(btrim(p_body->>'providerNumber'),'');
                    r.discipline:=p_body->>'discipline';
                    r.route:=p_body->>'route'; r.account_id:=p_body->>'accountId'; r.ends_id:=p_body->>'endsId';
                    r.starts_on:=(p_body->>'startsOn')::date; r.ends_on:=(p_body->>'endsOn')::date;
                    r.reference:=btrim(p_body->>'reference'); r.basis:=p_body->>'basis';
                    r.note:=nullif(btrim(p_body->>'note'),''); r.entered_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023';
                END;
                IF coalesce(r.id,'') !~ '^[0-9a-f]{32}$'
                    OR coalesce(r.kind,'') NOT IN ('entity','agreement','enrollment','rendering','provider','end')
                    OR coalesce(length(r.reference),0) NOT BETWEEN 1 AND 200 OR coalesce(r.basis,'') NOT IN ('invented','agency_approved')
                    OR length(r.note)>1000
                    OR (r.kind IN ('entity','provider'))<>(r.name IS NOT NULL AND length(r.name) BETWEEN 2 AND 200)
                    OR (r.kind IN ('entity','provider'))<>(coalesce(r.provider_number,'') ~ '^[A-Za-z0-9-]{3,30}$')
                    OR (r.kind='provider')<>(coalesce(r.discipline,'') IN ('speech','special_instruction','physical_therapy','occupational_therapy'))
                    OR (r.kind='enrollment')<>(coalesce(r.route,'') IN ('medicaid','municipal_escrow'))
                    OR (r.kind='rendering')<>(r.account_id IS NOT NULL)
                    OR (r.kind='end')<>(r.ends_id IS NOT NULL) OR (r.kind='end')=(r.starts_on IS NOT NULL)
                    OR (r.kind='end' AND r.ends_on IS NULL)
                    OR r.ends_on<r.starts_on OR r.starts_on<date '2000-01-01' OR r.ends_on>today+3660
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the page. The same ID with other content is refused.
                SELECT * INTO old FROM public.billing_authority x WHERE x.agency_id=a AND x.id=r.id;
                IF FOUND THEN
                    IF (old.kind,old.name,old.provider_number,old.discipline,old.route,old.account_id,old.ends_id,old.starts_on,
                            old.ends_on,old.reference,old.basis,old.note,old.entered_by)
                        IS DISTINCT FROM (r.kind,r.name,r.provider_number,r.discipline,r.route,r.account_id,r.ends_id,r.starts_on,
                            r.ends_on,r.reference,r.basis,r.note,r.entered_by)
                    THEN RAISE EXCEPTION 'billing_authority_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_authority_view(a);
                END IF;

                IF r.kind='rendering' AND NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a
                    AND u.id=r.account_id AND 'coordinator'=ANY(u.roles))
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                IF r.kind='end' THEN
                    SELECT * INTO target FROM public.billing_authority x WHERE x.agency_id=a AND x.id=r.ends_id FOR SHARE;
                    IF NOT FOUND OR target.kind='end' THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                    IF EXISTS (SELECT 1 FROM public.billing_authority x WHERE x.agency_id=a AND x.ends_id=r.ends_id)
                    THEN RAISE EXCEPTION 'billing_authority_ended' USING ERRCODE='23514'; END IF;
                    IF r.ends_on<target.starts_on OR r.ends_on>=coalesce(target.ends_on,'infinity'::date)
                    THEN RAISE EXCEPTION 'billing_authority_end_outside' USING ERRCODE='23514'; END IF;
                END IF;
                -- One billing entity at a time.
                IF r.kind='entity' AND EXISTS (SELECT 1 FROM public.billing_authority x
                    LEFT JOIN public.billing_authority e ON e.agency_id=x.agency_id AND e.ends_id=x.id
                    WHERE x.agency_id=a AND x.kind='entity'
                      AND daterange(x.starts_on,least(x.ends_on,e.ends_on),'[]') && daterange(r.starts_on,r.ends_on,'[]'))
                THEN RAISE EXCEPTION 'billing_entity_overlaps' USING ERRCODE='23514'; END IF;
                -- A provider number names one provider at a time.
                IF r.kind='provider' AND EXISTS (SELECT 1 FROM public.billing_authority x
                    LEFT JOIN public.billing_authority e ON e.agency_id=x.agency_id AND e.ends_id=x.id
                    WHERE x.agency_id=a AND x.kind='provider' AND x.provider_number=r.provider_number
                      AND daterange(x.starts_on,least(x.ends_on,e.ends_on),'[]') && daterange(r.starts_on,r.ends_on,'[]'))
                THEN RAISE EXCEPTION 'provider_number_overlaps' USING ERRCODE='23514'; END IF;

                r.created_at:=clock_timestamp();
                INSERT INTO public.billing_authority VALUES (r.*);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'administration','billing_authority_'||r.kind,'billing_authority',
                    r.id,r.created_at,encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex'),p_actor,r.created_at);
                RETURN public.eisc_billing_authority_view(a);
            END $$;

            -- One delivered visit of a service. From a provider's session note it has the provider, the start, the
            -- minutes and how it was delivered. A parent's report has who reported it and what they said.
            CREATE TABLE service_visit_delivery(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                source text NOT NULL CHECK (source IN ('session_note','parent')),
                visited_on date NOT NULL,
                provider_id text,
                starts_at timestamptz,
                minutes integer CHECK (minutes BETWEEN 1 AND 480),
                mode text CHECK (mode IN ('home','community','facility','telehealth')),
                note_document_id text,
                progress text CHECK (length(progress) BETWEEN 3 AND 500),
                reported_by text CHECK (length(reported_by) BETWEEN 2 AND 200),
                note text CHECK (length(note) BETWEEN 3 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                UNIQUE(agency_id,note_document_id),
                CHECK ((source='session_note')=(provider_id IS NOT NULL) AND (source='session_note')=(starts_at IS NOT NULL)
                    AND (source='session_note')=(minutes IS NOT NULL) AND (source='session_note')=(mode IS NOT NULL)
                    AND (source='session_note')=(note_document_id IS NOT NULL)),
                CHECK ((source='parent')=(reported_by IS NOT NULL) AND (source='parent')=(note IS NOT NULL)),
                CHECK (source='session_note' OR progress IS NULL),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,service_id) REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY(agency_id,provider_id) REFERENCES billing_authority(agency_id,id),
                FOREIGN KEY(agency_id,case_id,note_document_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX service_visit_delivery_service ON service_visit_delivery(agency_id,service_id,visited_on);

            -- The caregiver log of a visit, which may arrive after the session note.
            CREATE TABLE service_visit_caregiver_log(
                agency_id text NOT NULL,
                visit_id text NOT NULL,
                case_id text NOT NULL,
                document_id text NOT NULL,
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,visit_id),
                UNIQUE(agency_id,document_id),
                FOREIGN KEY(agency_id,case_id,visit_id) REFERENCES service_visit_delivery(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,document_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            -- A visit recorded by mistake. It stays, marked as withdrawn, and is never billed.
            CREATE TABLE service_visit_delivery_void(
                agency_id text NOT NULL,
                visit_id text NOT NULL,
                case_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,visit_id),
                FOREIGN KEY(agency_id,case_id,visit_id) REFERENCES service_visit_delivery(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['service_visit_delivery','service_visit_caregiver_log','service_visit_delivery_void'] LOOP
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

            -- A filed document as a visit shows it: what it was filed as, and what the latest review decided.
            CREATE FUNCTION eisc_visit_document(p_agency text,p_case text,p_upload text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_build_object('documentId',u.id,'label',u.label,'filedAs',u.kind,'receivedOn',u.received_on,
                    'status',coalesce(r.decision,'waiting'),'verifiedAs',r.kind)
                FROM public.case_document_upload u
                LEFT JOIN public.eisc_document_latest(p_agency,p_case) r ON r.upload_id=u.id
                WHERE u.agency_id=p_agency AND u.case_id=p_case AND u.id=p_upload;
            $$;

            CREATE FUNCTION eisc_visit_delivered_view(p_agency text,p_case text,p_service text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'source',d.source,'visitedOn',d.visited_on,'startsAt',d.starts_at,
                        'minutes',d.minutes,'mode',d.mode,
                        'provider',(SELECT jsonb_build_object('id',p.id,'name',p.name,'providerNumber',p.provider_number)
                            FROM public.billing_authority p WHERE p.agency_id=d.agency_id AND p.id=d.provider_id),
                        'sessionNote',public.eisc_visit_document(p_agency,p_case,d.note_document_id),
                        'caregiverLog',(SELECT public.eisc_visit_document(p_agency,p_case,l.document_id)
                            ||jsonb_build_object('by',l.recorded_by,'at',l.created_at)
                            FROM public.service_visit_caregiver_log l WHERE l.agency_id=d.agency_id AND l.visit_id=d.id),
                        'progress',d.progress,'reportedBy',d.reported_by,'note',d.note,
                        'void',(SELECT jsonb_build_object('reason',v.reason,'by',v.recorded_by,'at',v.created_at)
                            FROM public.service_visit_delivery_void v WHERE v.agency_id=d.agency_id AND v.visit_id=d.id),
                        'by',d.recorded_by,'at',d.created_at)
                    ORDER BY d.visited_on DESC,d.starts_at DESC NULLS LAST,d.created_at DESC),'[]'::jsonb)
                FROM public.service_visit_delivery d WHERE d.agency_id=p_agency AND d.case_id=p_case AND d.service_id=p_service;
            $$;

            -- The page adds each service's delivered visits, the providers in force today and the documents of the case.
            DO $$
            DECLARE x record; v_old text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('''resumptions'',(SELECT','''delivered'',public.eisc_visit_delivered_view(p_agency,p_case,v.service_id),''resumptions'',(SELECT'),
                    ('''services'',(SELECT coalesce(',
                     '''providers'',(SELECT coalesce(jsonb_agg(jsonb_build_object(''id'',p.id,''name'',p.name,''providerNumber'',p.provider_number,'
                     ||'''discipline'',p.discipline) ORDER BY p.name,p.id),''[]''::jsonb) FROM public.eisc_billing_authority_on(p_agency,me.today) p '
                     ||'WHERE p.kind=''provider''),''documents'',(SELECT coalesce(jsonb_agg(public.eisc_visit_document(p_agency,p_case,u.id) '
                     ||'ORDER BY u.received_on DESC,u.id),''[]''::jsonb) FROM public.case_document_upload u WHERE u.agency_id=p_agency AND u.case_id=p_case),'
                     ||'''services'',(SELECT coalesce(')
                    ) v(old_text,new_text) LOOP
                    v_old:=pg_get_functiondef('eisc_service_visits_view(text,text,text)'::regprocedure);
                    IF (length(v_old)-length(replace(v_old,x.old_text,'')))<>length(x.old_text)
                    THEN RAISE EXCEPTION 'The service visits page has an unexpected definition'; END IF;
                    EXECUTE replace(v_old,x.old_text,x.new_text);
                END LOOP;
            END $$;

            -- A delivered visit: from the provider's session note, or as the parent reported it.
            CREATE FUNCTION eisc_service_visits_delivered(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v record; saved public.service_visit_delivery%ROWTYPE;
                d public.service_visit_delivery%ROWTYPE; v_tz text; v_discipline text;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k NOT IN ('id','serviceId','source','visitedOn','providerId','startTime','minutes','mode','sessionNoteId',
                        'progress','reportedBy','note'))
                THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END IF;
                BEGIN
                    d.agency_id:=a; d.id:=p_body->>'id'; d.case_id:=p_case; d.service_id:=p_body->>'serviceId'; d.source:=p_body->>'source';
                    d.visited_on:=(p_body->>'visitedOn')::date; d.provider_id:=p_body->>'providerId';
                    d.minutes:=(p_body->>'minutes')::integer; d.mode:=p_body->>'mode';
                    d.note_document_id:=p_body->>'sessionNoteId'; d.progress:=nullif(btrim(coalesce(p_body->>'progress','')),'');
                    d.reported_by:=nullif(btrim(coalesce(p_body->>'reportedBy','')),''); d.note:=nullif(btrim(coalesce(p_body->>'note','')),'');
                    d.recorded_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END;
                SELECT g.iana_tz INTO v_tz FROM public.agency g WHERE g.id=a;
                -- The start is a time of day at the agency, on the day of the visit.
                BEGIN
                    IF p_body->>'startTime' IS NOT NULL THEN
                        IF p_body->>'startTime' !~ '^([01][0-9]|2[0-3]):[0-5][0-9]$' THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END IF;
                        d.starts_at:=(d.visited_on+(p_body->>'startTime')::time) AT TIME ZONE v_tz;
                    END IF;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END;
                SELECT * INTO v FROM public.eisc_service_visits_state(a,p_case) s WHERE s.service_id=d.service_id;
                IF coalesce(d.id,'') !~ '^[0-9a-f]{32}$' OR v.service_id IS NULL OR coalesce(d.source,'') NOT IN ('session_note','parent')
                    OR d.visited_on IS NULL OR d.visited_on>me.today OR d.visited_on<me.referral
                    OR (d.source='session_note') AND (d.provider_id IS NULL OR d.starts_at IS NULL OR d.minutes NOT BETWEEN 1 AND 480
                        OR d.minutes IS NULL OR coalesce(d.mode,'') NOT IN ('home','community','facility','telehealth')
                        OR d.note_document_id IS NULL OR d.starts_at>clock_timestamp() OR length(d.progress) NOT BETWEEN 3 AND 500
                        OR d.reported_by IS NOT NULL OR d.note IS NOT NULL)
                    OR (d.source='parent') AND (length(coalesce(d.reported_by,'')) NOT BETWEEN 2 AND 200 OR length(coalesce(d.note,'')) NOT BETWEEN 3 AND 500
                        OR d.provider_id IS NOT NULL OR d.starts_at IS NOT NULL OR d.minutes IS NOT NULL OR d.mode IS NOT NULL
                        OR d.note_document_id IS NOT NULL OR d.progress IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END IF;

                SELECT * INTO saved FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.id=d.id;
                IF FOUND THEN
                    IF (to_jsonb(saved)-'created_at') IS DISTINCT FROM (to_jsonb(d)-'created_at')
                    THEN RAISE EXCEPTION 'delivered_visit_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF d.source='session_note' THEN
                    SELECT p.discipline INTO v_discipline FROM public.billing_authority p WHERE p.agency_id=a AND p.id=d.provider_id AND p.kind='provider';
                    IF v_discipline IS NULL THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END IF;
                    IF v_discipline<>v.discipline THEN RAISE EXCEPTION 'visit_provider_discipline' USING ERRCODE='23514'; END IF;
                    IF NOT EXISTS (SELECT 1 FROM public.case_document_upload u WHERE u.agency_id=a AND u.case_id=p_case AND u.id=d.note_document_id)
                    THEN RAISE EXCEPTION 'Invalid delivered visit' USING ERRCODE='22023'; END IF;
                    IF EXISTS (SELECT 1 FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.note_document_id=d.note_document_id)
                        OR EXISTS (SELECT 1 FROM public.service_visit_caregiver_log x WHERE x.agency_id=a AND x.document_id=d.note_document_id)
                    THEN RAISE EXCEPTION 'session_note_used' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.service_id=d.service_id
                        AND x.source='session_note'
                        AND NOT EXISTS (SELECT 1 FROM public.service_visit_delivery_void w WHERE w.agency_id=x.agency_id AND w.visit_id=x.id)
                        AND tstzrange(x.starts_at,x.starts_at+make_interval(mins=>x.minutes))
                            && tstzrange(d.starts_at,d.starts_at+make_interval(mins=>d.minutes)))
                    THEN RAISE EXCEPTION 'delivered_visit_overlaps' USING ERRCODE='23514'; END IF;
                END IF;
                d.created_at:=clock_timestamp();
                INSERT INTO public.service_visit_delivery VALUES (d.*) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_visit_delivered','service',d.service_id,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- The caregiver log of a visit from a session note.
            CREATE FUNCTION eisc_service_visits_caregiver_log(p_actor text,p_case text,p_visit text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; d public.service_visit_delivery%ROWTYPE;
                saved public.service_visit_caregiver_log%ROWTYPE; v_document text:=p_body->>'documentId';
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO d FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_visit;
                IF NOT FOUND THEN RAISE EXCEPTION 'Delivered visit of this case required' USING ERRCODE='42501'; END IF;
                IF d.source<>'session_note' OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k<>'documentId')
                    OR NOT EXISTS (SELECT 1 FROM public.case_document_upload u WHERE u.agency_id=a AND u.case_id=p_case AND u.id=v_document)
                THEN RAISE EXCEPTION 'Invalid caregiver log' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_visit_caregiver_log x WHERE x.agency_id=a AND x.visit_id=p_visit;
                IF FOUND THEN
                    IF (saved.document_id,saved.recorded_by) IS DISTINCT FROM (v_document,p_actor)
                    THEN RAISE EXCEPTION 'caregiver_log_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.service_visit_delivery_void w WHERE w.agency_id=a AND w.visit_id=p_visit)
                THEN RAISE EXCEPTION 'delivered_visit_voided' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.service_visit_caregiver_log x WHERE x.agency_id=a AND x.document_id=v_document)
                    OR EXISTS (SELECT 1 FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.note_document_id=v_document)
                THEN RAISE EXCEPTION 'caregiver_log_used' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_visit_caregiver_log(agency_id,visit_id,case_id,document_id,recorded_by,created_at)
                VALUES(a,p_visit,p_case,v_document,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_visit_caregiver_log','service',d.service_id,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- A visit recorded by mistake is withdrawn with a reason. It is kept.
            CREATE FUNCTION eisc_service_visits_void(p_actor text,p_case text,p_visit text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; d public.service_visit_delivery%ROWTYPE;
                saved public.service_visit_delivery_void%ROWTYPE; v_reason text:=btrim(coalesce(p_body->>'reason',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO d FROM public.service_visit_delivery x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_visit;
                IF NOT FOUND THEN RAISE EXCEPTION 'Delivered visit of this case required' USING ERRCODE='42501'; END IF;
                IF jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k<>'reason')
                    OR length(v_reason) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid withdrawal' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.service_visit_delivery_void x WHERE x.agency_id=a AND x.visit_id=p_visit;
                IF FOUND THEN
                    IF (saved.reason,saved.recorded_by) IS DISTINCT FROM (v_reason,p_actor)
                    THEN RAISE EXCEPTION 'delivered_visit_voided' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_service_visits_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.service_visit_delivery_void(agency_id,visit_id,case_id,reason,recorded_by,created_at)
                VALUES(a,p_visit,p_case,v_reason,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'service_visit_withdrawn','service',d.service_id,to_jsonb(saved));
                RETURN public.eisc_service_visits_view(a,p_actor,p_case);
            END $$;

            -- The reviewer export holds the delivered visits, their logs and withdrawals, and the provider of each visit.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'service_visit_delivery',x.id,to_jsonb(x) FROM public.service_visit_delivery x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'service_visit_caregiver_log',x.visit_id,to_jsonb(x) FROM public.service_visit_caregiver_log x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'service_visit_delivery_void',x.visit_id,to_jsonb(x) FROM public.service_visit_delivery_void x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'billing_authority',x.id,to_jsonb(x) FROM public.billing_authority x WHERE x.agency_id=p_agency
                    AND (x.id IN (SELECT d.provider_id FROM public.service_visit_delivery d WHERE d.agency_id=p_agency AND d.case_id=p_case)
                        OR x.ends_id IN (SELECT d.provider_id FROM public.service_visit_delivery d WHERE d.agency_id=p_agency AND d.case_id=p_case))
                    AND NOT EXISTS (SELECT 1 FROM public.revenue_line l WHERE l.agency_id=p_agency AND l.case_id=p_case
                        AND (x.kind='end' OR (x.starts_on<=l.service_date AND (x.ends_on IS NULL OR x.ends_on>=l.service_date))));
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_service\_visits\_%' OR p.proname LIKE 'eisc\_visit\_%'
                        OR p.proname IN ('eisc_billing_authority_record','eisc_billing_authority_view')) LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
