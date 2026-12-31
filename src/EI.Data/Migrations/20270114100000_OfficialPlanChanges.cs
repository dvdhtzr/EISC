using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The official plan and authorization for an approved change. The coordinator enters them, a supervisor compares
// them with the request and the signed consent, and the coordinator puts them in effect on or after the effective
// date. Only then are plan version n+1 and the new authorization written. Earlier claims stay with the old version,
// and those on or after a backdated effective date are flagged to be checked again.
[DbContext(typeof(EiscDbContext))]
[Migration("20270114100000_OfficialPlanChanges")]
public sealed class OfficialPlanChanges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE plan_change_official(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                request_id text NOT NULL,
                case_id text NOT NULL,
                plan_upload_id text NOT NULL,
                authorization_upload_id text NOT NULL,
                effective_on date NOT NULL,
                frequency text NOT NULL CHECK (length(frequency) BETWEEN 2 AND 100),
                weekly_visits integer NOT NULL CHECK (weekly_visits BETWEEN 0 AND 14),
                minutes integer NOT NULL CHECK (minutes BETWEEN 1 AND 480),
                mode text NOT NULL CHECK (mode IN ('home','community','facility','telehealth')),
                location text NOT NULL CHECK (length(location) BETWEEN 2 AND 200),
                authorization_ends_on date NOT NULL CHECK (authorization_ends_on>=effective_on),
                authorization_units integer NOT NULL CHECK (authorization_units BETWEEN 0 AND 10000),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES plan_change_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,plan_upload_id) REFERENCES case_document_upload(agency_id,id),
                FOREIGN KEY(agency_id,authorization_upload_id) REFERENCES case_document_upload(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE plan_change_official_review(
                agency_id text NOT NULL,
                official_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                comparison jsonb NOT NULL CHECK (jsonb_typeof(comparison)='object'),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,official_id),
                UNIQUE(agency_id,id),
                FOREIGN KEY(agency_id,case_id,official_id) REFERENCES plan_change_official(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE plan_change_effect(
                agency_id text NOT NULL,
                official_id text NOT NULL,
                case_id text NOT NULL,
                plan_id text NOT NULL,
                plan_version integer NOT NULL,
                service_id text NOT NULL,
                authorization_id text NOT NULL,
                authorization_version integer NOT NULL,
                before jsonb NOT NULL,
                put_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,official_id),
                FOREIGN KEY(agency_id,case_id,official_id) REFERENCES plan_change_official(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,plan_id,plan_version) REFERENCES plan(agency_id,case_id,id,version),
                FOREIGN KEY(agency_id,service_id,authorization_id,authorization_version) REFERENCES "authorization"(agency_id,service_id,id,version),
                FOREIGN KEY(agency_id,put_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE plan_change_billing_flag(
                agency_id text NOT NULL,
                official_id text NOT NULL,
                billing_line_id text NOT NULL,
                case_id text NOT NULL,
                service_date date NOT NULL,
                reason text NOT NULL CHECK (reason IN ('after_effective_date')),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,official_id,billing_line_id),
                FOREIGN KEY(agency_id,official_id) REFERENCES plan_change_effect(agency_id,official_id),
                FOREIGN KEY(agency_id,billing_line_id) REFERENCES billing_line(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['plan_change_official','plan_change_official_review','plan_change_effect','plan_change_billing_flag'] LOOP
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

            -- The newest official entry of a request, with its decision and effect.
            CREATE FUNCTION eisc_plan_change_official_latest(p_agency text,p_request text)
            RETURNS TABLE(id text,decision text,effective_on date,in_effect boolean)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT o.id,coalesce(r.decision,'pending'),o.effective_on,EXISTS (SELECT 1 FROM public.plan_change_effect e
                    WHERE e.agency_id=o.agency_id AND e.official_id=o.id)
                FROM public.plan_change_official o
                LEFT JOIN public.plan_change_official_review r ON r.agency_id=o.agency_id AND r.official_id=o.id
                WHERE o.agency_id=p_agency AND o.request_id=p_request ORDER BY o.created_at DESC,o.id LIMIT 1;
            $$;

            -- What a request waits for, now that the official change is part of it.
            CREATE FUNCTION eisc_plan_change_stage(p_agency text,p_request text,p_done text[])
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN NOT 'approved'=ANY(p_done) THEN public.eisc_plan_change_waiting(p_done)
                    ELSE (SELECT CASE WHEN o.id IS NULL OR o.decision='rejected' THEN 'plan_change_official'
                            WHEN o.decision='pending' THEN 'plan_change_official_review'
                            WHEN NOT o.in_effect THEN 'plan_change_effective' END
                        FROM (SELECT 1) one LEFT JOIN public.eisc_plan_change_official_latest(p_agency,p_request) o ON true) END;
            $$;

            -- Whether a signed consent to start the service counts today.
            CREATE FUNCTION eisc_plan_change_consent(p_agency text,p_case text,p_service text)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN EXISTS (SELECT 1 FROM (SELECT DISTINCT ON (x.id) x.* FROM public.consent x
                        WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.service_id=p_service AND x.purpose='service_start'
                        ORDER BY x.id,x.version DESC) c WHERE c.revoked_at IS NULL) THEN 'counts' ELSE 'missing' END;
            $$;

            CREATE FUNCTION eisc_plan_change_document(p_agency text,p_actor text,p_upload text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_build_object('id',d.id,'label',d.label,'kind',d.kind,'mediaType',b.content_type,'openedByMe',EXISTS (SELECT 1
                    FROM public.document_opening o WHERE o.agency_id=d.agency_id AND o.upload_id=d.id AND o.opened_by=p_actor))
                FROM public.case_document_upload d JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                WHERE d.agency_id=p_agency AND d.id=p_upload;
            $$;

            CREATE OR REPLACE FUNCTION eisc_plan_change_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_document_access(p_agency,p_actor,p_case)),
                cur AS (SELECT * FROM public.eisc_plan_change_current(p_agency,p_case) p WHERE p.id IS NOT NULL),
                r AS (SELECT q.*,ARRAY(SELECT s.step FROM public.plan_change_step s WHERE s.agency_id=q.agency_id AND s.request_id=q.id) AS done
                    FROM public.plan_change_request q WHERE q.agency_id=p_agency AND q.case_id=p_case),
                w AS (SELECT me.is_open AND c.assigned_coordinator_id=p_actor
                    AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor
                        AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())) AS records
                    FROM public."case" c CROSS JOIN me WHERE c.agency_id=p_agency AND c.id=p_case)
                SELECT jsonb_build_object('caseId',c.id,'hasAccess',true,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,'records',w.records,
                    'plan',(SELECT jsonb_build_object('id',cur.id,'version',cur.version,'effectiveFrom',cur.effective_from,'effectiveTo',cur.effective_to) FROM cur),
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline,'frequency',s.frequency,
                            'minutes',s.duration_minutes,'mode',s.mode,'location',s.location,
                            'authorization',(SELECT jsonb_build_object('id',a.id,'version',a.version,'startsOn',a.start_date,'endsOn',a.end_date,'units',a.balance_units)
                                FROM public."authorization" a WHERE a.agency_id=s.agency_id AND a.id=s.authorization_id AND a.version=s.authorization_version))
                            ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s JOIN cur ON s.plan_id=cur.id AND s.plan_version=cur.version
                        WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.discipline<>'service_coordination'),
                    'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label,'kind',l.kind) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.eisc_document_latest(p_agency,p_case) l
                            ON l.upload_id=d.id AND l.decision='verified' AND l.kind IN ('family_plan','authorization')
                        WHERE w.records AND d.agency_id=p_agency AND d.case_id=p_case),
                    'billingFlags',(SELECT coalesce(jsonb_agg(jsonb_build_object('lineId',f.billing_line_id,'serviceDate',f.service_date,'reason',f.reason,
                            'requestId',o.request_id,'at',f.created_at) ORDER BY f.service_date,f.billing_line_id),'[]'::jsonb)
                        FROM public.plan_change_billing_flag f JOIN public.plan_change_official o ON o.agency_id=f.agency_id AND o.id=f.official_id
                        WHERE f.agency_id=p_agency AND f.case_id=p_case),
                    'requests',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'kind',r.kind,'serviceId',r.service_id,
                            'discipline',coalesce(r.discipline,(SELECT s.discipline FROM public.service s WHERE s.agency_id=r.agency_id AND s.id=r.service_id)),
                            'planVersion',r.plan_version,'askedBy',r.asked_by,'askedOn',r.asked_on,'reason',r.reason,'currentDelivery',r.current_delivery,
                            'requested',r.requested,'weeklyVisits',r.weekly_visits,'familyPriority',r.family_priority,'wantedFrom',r.wanted_from,
                            'enteredBy',r.entered_by,'enteredAt',r.created_at,
                            'status',CASE WHEN o.in_effect THEN 'in_effect' ELSE public.eisc_plan_change_status(r.done) END,
                            'waitingFor',public.eisc_plan_change_stage(p_agency,r.id,r.done),
                            'open',NOT ('approved'=ANY(r.done) OR 'family_informed'=ANY(r.done)),
                            'next',CASE WHEN w.records THEN to_jsonb(public.eisc_plan_change_next(r.done)) ELSE '[]'::jsonb END,
                            'canEnterOfficial',w.records AND r.kind<>'supplemental_evaluation' AND public.eisc_plan_change_stage(p_agency,r.id,r.done)='plan_change_official',
                            'steps',(SELECT coalesce(jsonb_agg(jsonb_build_object('step',s.step,'occurredOn',s.occurred_on,'reference',s.reference,'note',s.note,
                                    'rightsFollowUp',s.rights_follow_up,'by',s.entered_by,'at',s.created_at) ORDER BY s.created_at),'[]'::jsonb)
                                FROM public.plan_change_step s WHERE s.agency_id=r.agency_id AND s.request_id=r.id),
                            'official',(SELECT jsonb_build_object('id',x.id,'status',coalesce(v.decision,'pending'),'effectiveOn',x.effective_on,
                                    'frequency',x.frequency,'weeklyVisits',x.weekly_visits,'minutes',x.minutes,'mode',x.mode,'location',x.location,
                                    'authorizationEndsOn',x.authorization_ends_on,'authorizationUnits',x.authorization_units,'enteredBy',x.entered_by,'enteredAt',x.created_at,
                                    'planDocument',public.eisc_plan_change_document(p_agency,p_actor,x.plan_upload_id),
                                    'authorizationDocument',public.eisc_plan_change_document(p_agency,p_actor,x.authorization_upload_id),
                                    'consent',public.eisc_plan_change_consent(p_agency,p_case,r.service_id),
                                    'canReview',v.official_id IS NULL AND me.is_open AND me.independent AND author.person_id IS DISTINCT FROM me.person,
                                    'canPutInEffect',w.records AND v.decision='approved' AND NOT o.in_effect AND x.effective_on<=me.today,
                                    'review',CASE WHEN v.official_id IS NOT NULL THEN jsonb_build_object('decision',v.decision,'finding',v.finding,
                                        'by',v.reviewed_by,'at',v.created_at) END,
                                    'effect',(SELECT jsonb_build_object('planVersion',e.plan_version,'authorizationVersion',e.authorization_version,
                                        'by',e.put_by,'at',e.created_at) FROM public.plan_change_effect e WHERE e.agency_id=x.agency_id AND e.official_id=x.id))
                                FROM public.plan_change_official x
                                JOIN public.user_account author ON author.agency_id=x.agency_id AND author.id=x.entered_by
                                LEFT JOIN public.plan_change_official_review v ON v.agency_id=x.agency_id AND v.official_id=x.id
                                WHERE x.agency_id=p_agency AND x.id=o.id))
                        ORDER BY r.created_at DESC,r.id),'[]'::jsonb)
                        FROM r LEFT JOIN LATERAL public.eisc_plan_change_official_latest(p_agency,r.id) o ON true))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me CROSS JOIN w
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            -- A verified document of the case, of the kind given.
            CREATE FUNCTION eisc_plan_change_verified(p_agency text,p_case text,p_upload text,p_kind text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.eisc_document_latest(p_agency,p_case) l
                    WHERE l.upload_id=p_upload AND l.decision='verified' AND l.kind=p_kind);
            $$;

            CREATE FUNCTION eisc_plan_change_enter_official(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; req public.plan_change_request%ROWTYPE;
                saved public.plan_change_official%ROWTYPE; v_id text:=p_body->>'id'; v_plan text:=p_body->>'planDocumentId';
                v_letter text:=p_body->>'authorizationDocumentId'; v_on date; v_ends date; v_visits integer; v_minutes integer; v_units integer;
                v_frequency text:=btrim(coalesce(p_body->>'frequency','')); v_mode text:=p_body->>'mode'; v_location text:=btrim(coalesce(p_body->>'location',''));
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO req FROM public.plan_change_request x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_request;
                IF NOT FOUND THEN RAISE EXCEPTION 'Change request unavailable' USING ERRCODE='42501'; END IF;
                BEGIN
                    v_on:=(p_body->>'effectiveOn')::date; v_ends:=(p_body->>'authorizationEndsOn')::date; v_visits:=(p_body->>'weeklyVisits')::integer;
                    v_minutes:=(p_body->>'minutes')::integer; v_units:=(p_body->>'authorizationUnits')::integer;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid official change' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR req.kind='supplemental_evaluation'
                    OR NOT public.eisc_plan_change_verified(a,p_case,v_plan,'family_plan') OR NOT public.eisc_plan_change_verified(a,p_case,v_letter,'authorization')
                    OR v_on IS NULL OR v_on<req.asked_on OR v_ends IS NULL OR v_ends<v_on OR v_visits IS NULL OR v_visits NOT BETWEEN 0 AND 14
                    OR v_minutes IS NULL OR v_minutes NOT BETWEEN 1 AND 480 OR v_units IS NULL OR v_units NOT BETWEEN 0 AND 10000
                    OR length(v_frequency) NOT BETWEEN 2 AND 100 OR coalesce(v_mode,'') NOT IN ('home','community','facility','telehealth')
                    OR length(v_location) NOT BETWEEN 2 AND 200
                THEN RAISE EXCEPTION 'Invalid official change' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.plan_change_official x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.request_id,saved.plan_upload_id,saved.authorization_upload_id,saved.effective_on,saved.frequency,saved.weekly_visits,
                        saved.minutes,saved.mode,saved.location,saved.authorization_ends_on,saved.authorization_units,saved.entered_by)
                        IS DISTINCT FROM (p_case,p_request,v_plan,v_letter,v_on,v_frequency,v_visits,v_minutes,v_mode,v_location,v_ends,v_units,p_actor)
                    THEN RAISE EXCEPTION 'change_official_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.plan_change_step s WHERE s.agency_id=a AND s.request_id=p_request AND s.step='approved')
                THEN RAISE EXCEPTION 'change_not_approved' USING ERRCODE='23514'; END IF;
                IF public.eisc_plan_change_stage(a,p_request,ARRAY['approved'])<>'plan_change_official'
                THEN RAISE EXCEPTION 'change_official_open' USING ERRCODE='23514'; END IF;
                INSERT INTO public.plan_change_official(agency_id,id,request_id,case_id,plan_upload_id,authorization_upload_id,effective_on,frequency,
                    weekly_visits,minutes,mode,location,authorization_ends_on,authorization_units,entered_by,created_at)
                VALUES(a,v_id,p_request,p_case,v_plan,v_letter,v_on,v_frequency,v_visits,v_minutes,v_mode,v_location,v_ends,v_units,p_actor,clock_timestamp())
                RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_change_official','plan_change_official',v_id,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- A supervisor who did not enter it, after opening both originals, compares and decides.
            CREATE FUNCTION eisc_plan_change_review_official(p_actor text,p_case text,p_request text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; req public.plan_change_request%ROWTYPE; o public.plan_change_official%ROWTYPE;
                saved public.plan_change_official_review%ROWTYPE; v_id text:=p_body->>'id'; v_decision text:=p_body->>'decision';
                v_finding text:=btrim(coalesce(p_body->>'finding','')); v_consent text; v_comparison jsonb; v_service public.service%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO req FROM public.plan_change_request x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_request;
                SELECT x.* INTO o FROM public.plan_change_official x WHERE x.agency_id=a AND x.id=(SELECT l.id FROM public.eisc_plan_change_official_latest(a,p_request) l);
                IF req.id IS NULL OR o.id IS NULL OR NOT me.independent OR EXISTS (SELECT 1 FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=o.entered_by AND u.person_id IS NOT DISTINCT FROM me.person)
                THEN RAISE EXCEPTION 'An independent supervisor is required' USING ERRCODE='42501'; END IF;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_decision,'') NOT IN ('approved','rejected') OR length(v_finding) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.plan_change_official_review x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.official_id,saved.decision,saved.finding,saved.reviewed_by) IS DISTINCT FROM (o.id,v_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'change_review_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_change_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan_change_official_review x WHERE x.agency_id=a AND x.official_id=o.id)
                THEN RAISE EXCEPTION 'change_reviewed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM unnest(ARRAY[o.plan_upload_id,o.authorization_upload_id]) u(id) WHERE NOT EXISTS (
                    SELECT 1 FROM public.document_opening x WHERE x.agency_id=a AND x.upload_id=u.id AND x.opened_by=p_actor))
                THEN RAISE EXCEPTION 'change_documents_not_opened' USING ERRCODE='23514'; END IF;
                v_consent:=public.eisc_plan_change_consent(a,p_case,req.service_id);
                IF v_decision='approved' AND v_consent<>'counts' THEN RAISE EXCEPTION 'change_consent_missing' USING ERRCODE='23514'; END IF;
                SELECT * INTO v_service FROM public.service s WHERE s.agency_id=a AND s.id=req.service_id;
                v_comparison:=jsonb_build_object('consent',v_consent,'wantedFrom',req.wanted_from,'effectiveOn',o.effective_on,
                    'requestedVisits',req.weekly_visits,'officialVisits',o.weekly_visits,'before',jsonb_build_object('frequency',v_service.frequency,
                    'minutes',v_service.duration_minutes,'mode',v_service.mode,'location',v_service.location));
                INSERT INTO public.plan_change_official_review(agency_id,official_id,id,case_id,decision,finding,comparison,reviewed_by,created_at)
                VALUES(a,o.id,v_id,p_case,v_decision,v_finding,v_comparison,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'plan_change_official_review','plan_change_official',o.id,to_jsonb(saved));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- On or after its effective date, the coordinator puts an approved official change in effect.
            CREATE FUNCTION eisc_plan_change_put_in_effect(p_actor text,p_case text,p_request text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; req public.plan_change_request%ROWTYPE; o public.plan_change_official%ROWTYPE;
                latest record; cur public.plan; s public.service%ROWTYPE; v_auth public.authorization%ROWTYPE; v_now timestamptz:=clock_timestamp(); v_blob text;
            BEGIN
                SELECT * INTO me FROM public.eisc_plan_change_writer(a,p_actor,p_case);
                SELECT * INTO req FROM public.plan_change_request x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_request;
                IF NOT FOUND THEN RAISE EXCEPTION 'Change request unavailable' USING ERRCODE='42501'; END IF;
                SELECT * INTO latest FROM public.eisc_plan_change_official_latest(a,p_request);
                IF latest.id IS NULL OR latest.decision<>'approved' THEN RAISE EXCEPTION 'change_not_approved' USING ERRCODE='23514'; END IF;
                IF latest.in_effect THEN RETURN public.eisc_plan_change_view(a,p_actor,p_case); END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF latest.effective_on>me.today THEN RAISE EXCEPTION 'change_not_yet_effective' USING ERRCODE='23514'; END IF;
                SELECT * INTO o FROM public.plan_change_official x WHERE x.agency_id=a AND x.id=latest.id;
                cur:=public.eisc_plan_change_current(a,p_case);
                SELECT * INTO s FROM public.service x WHERE x.agency_id=a AND x.id=req.service_id FOR UPDATE;
                SELECT * INTO v_auth FROM public."authorization" x WHERE x.agency_id=a AND x.id=s.authorization_id
                    ORDER BY x.version DESC LIMIT 1;
                IF s.authorization_id IS NULL OR v_auth.id IS NULL OR s.plan_id<>cur.id OR s.plan_version<>cur.version
                THEN RAISE EXCEPTION 'change_plan_moved' USING ERRCODE='23514'; END IF;
                SELECT d.blob_id INTO v_blob FROM public.case_document_upload d WHERE d.agency_id=a AND d.id=o.plan_upload_id;
                INSERT INTO public.plan(agency_id,id,case_id,version,signed_at,effective_from,effective_to,document_blob_id,created_by,created_at)
                VALUES(a,cur.id,p_case,cur.version+1,v_now,o.effective_on,greatest(cur.effective_to,o.authorization_ends_on),v_blob,p_actor,v_now);
                INSERT INTO public."authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                VALUES(a,v_auth.id,v_auth.version+1,s.id,o.effective_on,o.authorization_ends_on,o.authorization_units,p_actor,v_now);
                -- Every service of the plan carries over to the new version; the changed one takes its new schedule.
                UPDATE public.service x SET plan_version=cur.version+1 WHERE x.agency_id=a AND x.case_id=p_case AND x.plan_id=cur.id AND x.plan_version=cur.version;
                UPDATE public.service x SET frequency=o.frequency,duration_minutes=o.minutes,mode=o.mode,location=o.location,authorization_version=v_auth.version+1
                    WHERE x.agency_id=a AND x.id=s.id;
                INSERT INTO public.plan_change_effect(agency_id,official_id,case_id,plan_id,plan_version,service_id,authorization_id,authorization_version,before,put_by,created_at)
                VALUES(a,o.id,p_case,cur.id,cur.version+1,s.id,v_auth.id,v_auth.version+1,
                    jsonb_build_object('planVersion',cur.version,'authorizationVersion',s.authorization_version,'frequency',s.frequency,'minutes',s.duration_minutes,
                        'mode',s.mode,'location',s.location),p_actor,v_now);
                -- Claims on or after the effective date that used an earlier authorization are checked again.
                INSERT INTO public.plan_change_billing_flag(agency_id,official_id,billing_line_id,case_id,service_date,reason,created_at)
                SELECT a,o.id,b.id,p_case,b.service_date,'after_effective_date',v_now FROM public.billing_line b
                WHERE b.agency_id=a AND b.service_id=s.id AND b.service_date>=o.effective_on AND b.authorization_version<=v_auth.version
                  AND NOT EXISTS (SELECT 1 FROM public.billing_line n WHERE n.agency_id=b.agency_id AND n.previous_billing_line_id=b.id);
                PERFORM public.eisc_document_audit(a,p_actor,'plan_change_effect','plan_change_official',o.id,
                    jsonb_build_object('case',p_case,'planVersion',cur.version+1,'authorizationVersion',v_auth.version+1));
                RETURN public.eisc_plan_change_view(a,p_actor,p_case);
            END $$;

            -- The queue: what each request of the coordinator's open cases waits for, with its date.
            CREATE OR REPLACE FUNCTION eisc_plan_change_attention(p_actor text)
            RETURNS TABLE(case_id text,service_id text,kind text,due_on date)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT q.case_id,q.service_id,w.kind,CASE WHEN w.kind='plan_change_effective'
                    THEN (SELECT l.effective_on FROM public.eisc_plan_change_official_latest(q.agency_id,q.id) l) ELSE q.wanted_from END
                FROM public.plan_change_request q
                JOIN public."case" c ON c.agency_id=q.agency_id AND c.id=q.case_id AND c.status='open' AND c.assigned_coordinator_id=p_actor
                CROSS JOIN LATERAL (SELECT public.eisc_plan_change_stage(q.agency_id,q.id,ARRAY(SELECT s.step FROM public.plan_change_step s
                    WHERE s.agency_id=q.agency_id AND s.request_id=q.id)) AS kind) w
                WHERE q.agency_id=public.eisc_delegated_work_runtime_agency() AND w.kind IS NOT NULL AND w.kind<>'plan_change_official_review'
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=q.agency_id AND x.case_id=q.case_id AND x.agency_user_id=p_actor
                    AND x.role='coordinator' AND x.scope='plans' AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                ORDER BY q.case_id,q.created_at;
            $$;

            -- Official changes waiting for a supervisor, in the supervisor's document review list.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_document_cases(text)'::regprocedure); v_new text;
            BEGIN
                v_new:=replace(v_old,'''names'',(SELECT count(*)','''changes'',(SELECT count(*) FROM public.plan_change_official o WHERE o.agency_id=c.agency_id AND o.case_id=c.id AND c.status=''open'' AND NOT EXISTS (SELECT 1 FROM public.plan_change_official_review r WHERE r.agency_id=o.agency_id AND r.official_id=o.id)),''names'',(SELECT count(*)');
                IF v_new=v_old THEN RAISE EXCEPTION 'The document review list has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'plan_change_official',x.id,to_jsonb(x) FROM public.plan_change_official x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'plan_change_official_review',x.official_id,to_jsonb(x) FROM public.plan_change_official_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'plan_change_effect',x.official_id,to_jsonb(x) FROM public.plan_change_effect x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'plan_change_billing_flag',x.official_id||':'||x.billing_line_id,to_jsonb(x) FROM public.plan_change_billing_flag x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            -- Before a call, a plan version put in effect counts as verified by the supervisor who approved the official change.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_call_facts(text,text)'::regprocedure); v_new text;
                v_at text:='AND v.kind=''plan'' AND v.record_id=p.id AND v.version=p.version';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_at,''))<>length(v_at) THEN RAISE EXCEPTION 'The call facts have an unexpected definition'; END IF;
                v_new:=replace(v_old,v_at,v_at||'
                        UNION ALL SELECT v.reviewed_by,v.created_at FROM public.plan_change_official_review v JOIN public.plan_change_effect e
                            ON e.agency_id=v.agency_id AND e.official_id=v.official_id WHERE v.agency_id=p.agency_id AND v.decision=''approved''
                            AND e.case_id=p.case_id AND e.plan_id=p.id AND e.plan_version=p.version');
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
