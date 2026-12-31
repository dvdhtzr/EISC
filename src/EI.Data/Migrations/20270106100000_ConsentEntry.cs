using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the coordinator record what the family signed, refused or withdrew for each service. A signed
// consent counts when an independent supervisor approves it. A refusal or a withdrawal only limits,
// so it counts at once. Also adds a first authorization that arrives after the plan.
[DbContext(typeof(EiscDbContext))]
[Migration("20270106100000_ConsentEntry")]
public sealed class ConsentEntry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE consent_entry(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                purpose text NOT NULL CHECK (length(purpose) BETWEEN 1 AND 200 AND purpose=btrim(purpose)),
                answer text NOT NULL CHECK (answer IN ('given','refused','withdrawn')),
                -- The day of the signature, or the day that the family told the agency.
                answered_on date NOT NULL,
                upload_id text,
                signer_id text,
                recipients text[],
                fields text[],
                channel text CHECK (channel IN ('written','secure_message','phone','in_person','video')),
                source text CHECK (length(source) BETWEEN 3 AND 200 AND source=btrim(source)),
                consent_id text,
                consent_version integer,
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                CHECK (num_nonnulls(upload_id,signer_id,recipients,fields,channel)=CASE answer WHEN 'given' THEN 5 ELSE 0 END),
                CHECK ((source IS NULL)=(answer='given')),
                CHECK (num_nonnulls(consent_id,consent_version)=CASE answer WHEN 'withdrawn' THEN 2 ELSE 0 END),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,signer_id) REFERENCES person(agency_id,id),
                FOREIGN KEY(agency_id,consent_id,consent_version) REFERENCES consent(agency_id,id,version),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE consent_entry_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                entry_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                consent_id text CHECK ((consent_id IS NOT NULL)=(decision='approved')),
                consent_version integer CHECK ((consent_version IS NOT NULL)=(decision='approved')),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,entry_id),
                FOREIGN KEY(agency_id,case_id,entry_id) REFERENCES consent_entry(agency_id,case_id,id),
                FOREIGN KEY(agency_id,consent_id,consent_version) REFERENCES consent(agency_id,id,version),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE authorization_entry(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                upload_id text NOT NULL,
                number text NOT NULL CHECK (number ~ '^[A-Za-z0-9][A-Za-z0-9./-]{1,49}$'),
                starts_on date NOT NULL,
                ends_on date NOT NULL CHECK (ends_on>=starts_on),
                units integer NOT NULL CHECK (units BETWEEN 1 AND 10000),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE authorization_entry_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                entry_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,entry_id),
                FOREIGN KEY(agency_id,case_id,entry_id) REFERENCES authorization_entry(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['consent_entry','consent_entry_review','authorization_entry','authorization_entry_review'] LOOP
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

            -- Consent needs its own assignment, next to the one that opens the case.
            CREATE FUNCTION eisc_consent_entry_access(p_agency text,p_actor text,p_case text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.assignment x JOIN public.assignment m ON m.agency_id=x.agency_id AND m.case_id=x.case_id
                        AND m.agency_user_id=x.agency_user_id AND m.role=x.role
                        AND m.scope=CASE m.role WHEN 'coordinator' THEN 'events' WHEN 'supervisor' THEN 'documents_review' END
                        AND m."start"<=clock_timestamp() AND (m."end" IS NULL OR m."end">clock_timestamp())
                    WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor AND x.scope='consents'
                    AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()));
            $$;

            -- The family said no after this signature, or after this entry was made.
            CREATE FUNCTION eisc_consent_entry_refused(p_agency text,p_case text,p_service text,p_purpose text,p_signed date,p_entered timestamptz)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.consent_entry e WHERE e.agency_id=p_agency AND e.case_id=p_case AND e.service_id=p_service
                    AND e.purpose=p_purpose AND e.answer<>'given' AND (e.answered_on>p_signed OR e.created_at>p_entered));
            $$;

            -- The start of a day in the agency's time zone.
            CREATE FUNCTION eisc_consent_entry_day(p_agency text,p_day date)
            RETURNS timestamptz LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT p_day::timestamp AT TIME ZONE g.iana_tz FROM public.agency g WHERE g.id=p_agency;
            $$;

            CREATE FUNCTION eisc_consent_entry_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,'referralDate',c.referral_date,
                    'hasAccess',x.allowed,'canEnter',x.allowed AND me.is_open AND c.assigned_coordinator_id=p_actor,
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline,
                            -- Who can sign today, and for which purpose.
                            'signers',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'name',p.display_name,'purpose',w.purpose) ORDER BY w.purpose,p.display_name,p.id),'[]'::jsonb)
                                FROM (SELECT DISTINCT r.person_id,r.purpose FROM public.decision_authority_review r
                                    WHERE r.agency_id=s.agency_id AND r.case_id=s.case_id AND r.service_id=s.id) w
                                JOIN public.person p ON p.agency_id=s.agency_id AND p.id=w.person_id
                                WHERE public.eisc_decision_authority_version(s.case_id,w.person_id,s.id,w.purpose,clock_timestamp(),clock_timestamp(),
                                    c.assigned_coordinator_id) IS NOT NULL)) ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s WHERE x.allowed AND s.agency_id=c.agency_id AND s.case_id=c.id),
                    'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.eisc_document_latest(p_agency,p_case) l
                            ON l.upload_id=d.id AND l.decision='verified' AND l.kind='consent_form'
                        WHERE x.allowed AND d.agency_id=c.agency_id AND d.case_id=c.id),
                    'consents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',k.id,'serviceId',k.service_id,'discipline',s.discipline,'purpose',k.purpose,
                            'recipients',k.recipients,'fields',k.fields,'channel',k.channel,'signer',p.display_name,
                            'signedOn',(k.signed_at AT TIME ZONE g.iana_tz)::date,'withdrawnOn',(k.revoked_at AT TIME ZONE g.iana_tz)::date,
                            'status',CASE public.eisc_consent_authority_status(k.case_id,k.id,k.version,c.assigned_coordinator_id,'coordinator')
                                WHEN 'authority_current' THEN 'current' WHEN 'withdrawn' THEN 'withdrawn' ELSE 'review_required' END)
                            ORDER BY s.discipline,k.purpose,k.signed_at DESC,k.id),'[]'::jsonb)
                        FROM (SELECT DISTINCT ON (q.id) q.* FROM public.consent q WHERE q.agency_id=p_agency AND q.case_id=p_case ORDER BY q.id,q.version DESC) k
                        JOIN public.service s ON s.agency_id=k.agency_id AND s.id=k.service_id
                        JOIN public.person p ON p.agency_id=k.agency_id AND p.id=k.signer_id WHERE x.allowed),
                    'entries',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',e.id,'answer',e.answer,
                            'status',CASE WHEN e.answer='given' THEN coalesce(r.decision,'pending') ELSE 'recorded' END,
                            'serviceId',e.service_id,'discipline',s.discipline,'purpose',e.purpose,'answeredOn',e.answered_on,'source',e.source,
                            'recipients',e.recipients,'fields',e.fields,'channel',e.channel,'signer',p.display_name,'signerId',e.signer_id,
                            'enteredBy',e.entered_by,'enteredAt',e.created_at,
                            'document',CASE WHEN d.id IS NOT NULL THEN jsonb_build_object('id',d.id,'label',d.label,'mediaType',b.content_type,
                                'openedByMe',EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=d.agency_id
                                    AND o.upload_id=d.id AND o.opened_by=p_actor)) END,
                            'canReview',e.answer='given' AND r.id IS NULL AND me.is_open AND me.independent
                                AND author.person_id<>me.person AND e.signer_id<>me.person,
                            'review',CASE WHEN r.id IS NOT NULL THEN jsonb_build_object('finding',r.finding,'by',r.reviewed_by,'at',r.created_at) END)
                            ORDER BY e.created_at DESC,e.id),'[]'::jsonb)
                        FROM public.consent_entry e JOIN public.service s ON s.agency_id=e.agency_id AND s.id=e.service_id
                        JOIN public.user_account author ON author.agency_id=e.agency_id AND author.id=e.entered_by
                        LEFT JOIN public.person p ON p.agency_id=e.agency_id AND p.id=e.signer_id
                        LEFT JOIN public.case_document_upload d ON d.agency_id=e.agency_id AND d.id=e.upload_id
                        LEFT JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        LEFT JOIN public.consent_entry_review r ON r.agency_id=e.agency_id AND r.entry_id=e.id
                        WHERE x.allowed AND e.agency_id=c.agency_id AND e.case_id=c.id))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.agency g ON g.id=c.agency_id
                CROSS JOIN LATERAL public.eisc_document_access(p_agency,p_actor,p_case) me
                CROSS JOIN LATERAL (SELECT public.eisc_consent_entry_access(p_agency,p_actor,p_case) AS allowed) x
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_consent_entry_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
            END $$;

            -- The coordinator of the case, with access to consent.
            CREATE FUNCTION eisc_consent_entry_writer(p_agency text,p_actor text,p_case text,OUT person text,OUT is_open boolean,OUT today date,OUT referral date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                SELECT m.person,m.is_open,m.today INTO person,is_open,today FROM public.eisc_document_access(p_agency,p_actor,p_case) m;
                SELECT c.referral_date INTO referral FROM public."case" c
                    WHERE c.agency_id=p_agency AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND OR NOT public.eisc_consent_entry_access(p_agency,p_actor,p_case)
                THEN RAISE EXCEPTION 'Coordinator of the case with access to consent required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_consent_entry_add(p_actor text,p_case text,p_id text,p_service text,p_purpose text,p_upload text,p_signer text,
                p_signed date,p_recipients text[],p_fields text[],p_channel text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.consent_entry%ROWTYPE; v_purpose text:=btrim(p_purpose);
            BEGIN
                SELECT * INTO me FROM public.eisc_consent_entry_writer(a,p_actor,p_case);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(length(v_purpose),0) NOT BETWEEN 1 AND 200 OR p_signed IS NULL OR p_signed<me.referral
                    OR p_signed>me.today OR coalesce(p_channel,'') NOT IN ('written','secure_message','phone','in_person','video')
                    OR EXISTS (SELECT 1 FROM (VALUES (p_recipients),(p_fields)) l(list) WHERE coalesce(cardinality(l.list),0) NOT BETWEEN 1 AND 20
                        OR cardinality(l.list)<>(SELECT count(DISTINCT v) FROM unnest(l.list) v WHERE v=btrim(v) AND length(v) BETWEEN 1 AND 200))
                    OR NOT EXISTS (SELECT 1 FROM public.service s WHERE s.agency_id=a AND s.case_id=p_case AND s.id=p_service)
                THEN RAISE EXCEPTION 'Invalid consent' USING ERRCODE='22023'; END IF;
                SELECT * INTO e FROM public.consent_entry x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (e.case_id,e.service_id,e.purpose,e.answer,e.answered_on,e.upload_id,e.signer_id,e.recipients,e.fields,e.channel,e.entered_by)
                        IS DISTINCT FROM (p_case,p_service,v_purpose,'given',p_signed,p_upload,p_signer,p_recipients,p_fields,p_channel,p_actor)
                    THEN RAISE EXCEPTION 'consent_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                    WHERE l.upload_id=p_upload AND l.decision='verified' AND l.kind='consent_form')
                THEN RAISE EXCEPTION 'consent_document_unverified' USING ERRCODE='23514'; END IF;
                IF me.person=p_signer OR public.eisc_decision_authority_version(p_case,p_signer,p_service,v_purpose,
                    public.eisc_consent_entry_day(a,p_signed),clock_timestamp(),p_actor) IS NULL
                THEN RAISE EXCEPTION 'consent_signer_unverified' USING ERRCODE='23514'; END IF;
                IF public.eisc_consent_entry_refused(a,p_case,p_service,v_purpose,p_signed,clock_timestamp())
                THEN RAISE EXCEPTION 'consent_refused' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.consent_entry x WHERE x.agency_id=a AND x.service_id=p_service AND x.purpose=v_purpose AND x.answer='given'
                    AND NOT EXISTS (SELECT 1 FROM public.consent_entry_review r WHERE r.agency_id=a AND r.entry_id=x.id))
                THEN RAISE EXCEPTION 'consent_pending' USING ERRCODE='23514'; END IF;
                INSERT INTO public.consent_entry(agency_id,id,case_id,service_id,purpose,answer,answered_on,upload_id,signer_id,recipients,fields,channel,entered_by,created_at)
                VALUES(a,p_id,p_case,p_service,v_purpose,'given',p_signed,p_upload,p_signer,p_recipients,p_fields,p_channel,p_actor,clock_timestamp()) RETURNING * INTO e;
                PERFORM public.eisc_document_audit(a,p_actor,'consent_entered','consent_entry',p_id,to_jsonb(e));
                RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_consent_entry_decide(p_actor text,p_case text,p_entry text,p_id text,p_decision text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.consent_entry%ROWTYPE; r public.consent_entry_review%ROWTYPE;
                k public.consent%ROWTYPE; v_finding text:=btrim(p_finding); v_signed timestamptz; v_now timestamptz; v_authority integer; v_evidence text;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO e FROM public.consent_entry x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_entry AND x.answer='given';
                IF NOT FOUND OR NOT me.independent OR NOT public.eisc_consent_entry_access(a,p_actor,p_case) OR me.person=e.signer_id
                    OR me.person=(SELECT u.person_id FROM public.user_account u WHERE u.agency_id=a AND u.id=e.entered_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('approved','rejected')
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid consent decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO r FROM public.consent_entry_review x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.entry_id,r.decision,r.finding,r.reviewed_by) IS DISTINCT FROM (p_entry,p_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'consent_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.consent_entry_review x WHERE x.agency_id=a AND x.entry_id=p_entry)
                THEN RAISE EXCEPTION 'consent_decided' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=a AND o.upload_id=e.upload_id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;

                v_now:=clock_timestamp();
                IF p_decision='approved' THEN
                    IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                        WHERE l.upload_id=e.upload_id AND l.decision='verified' AND l.kind='consent_form')
                    THEN RAISE EXCEPTION 'consent_document_unverified' USING ERRCODE='23514'; END IF;
                    IF public.eisc_consent_entry_refused(a,p_case,e.service_id,e.purpose,e.answered_on,e.created_at)
                    THEN RAISE EXCEPTION 'consent_refused' USING ERRCODE='23514'; END IF;
                    v_signed:=public.eisc_consent_entry_day(a,e.answered_on);
                    v_authority:=public.eisc_decision_authority_version(p_case,e.signer_id,e.service_id,e.purpose,v_signed,v_now,e.entered_by);
                    IF v_authority IS NULL THEN RAISE EXCEPTION 'consent_signer_unverified' USING ERRCODE='23514'; END IF;
                    -- The same three records that the offline command and the coordinator create together.
                    INSERT INTO public.consent(agency_id,id,case_id,service_id,purpose,recipients,fields,channel,signer_id,signed_at,version,evidence_blob_id,
                        created_by,created_at)
                    SELECT a,'CONSENT-'||upper(left(p_entry,12)),p_case,e.service_id,e.purpose,e.recipients,e.fields,e.channel,e.signer_id,v_signed,1,d.blob_id,
                        e.entered_by,v_now
                    FROM public.case_document_upload d WHERE d.agency_id=a AND d.id=e.upload_id RETURNING * INTO k;
                    v_evidence:='consent-entry-'||p_entry;
                    INSERT INTO public.case_document_evidence(agency_id,id,case_id,kind,record_id,version,blob_id,reviewer_id,payload,created_by,created_at)
                    VALUES(a,v_evidence,p_case,'consent',k.id,1,k.evidence_blob_id,p_actor,to_jsonb(k)-ARRAY['agency_id','created_at','created_by'],p_actor,v_now);
                    INSERT INTO public.case_document_receipt(agency_id,id,case_id,evidence_id,actor_id,request_hash,result_json,decision_authority_version,created_by,created_at)
                    VALUES(a,encode(sha256(convert_to(v_evidence,'UTF8')),'hex'),p_case,v_evidence,e.entered_by,
                        encode(sha256(convert_to(to_jsonb(e)::text,'UTF8')),'hex'),
                        jsonb_build_object('CaseId',p_case,'Kind','consent','RecordId',k.id,'Version',1,'EvidenceId',v_evidence,'KnownAt',v_now),
                        v_authority,e.entered_by,v_now);
                END IF;
                INSERT INTO public.consent_entry_review(agency_id,id,case_id,entry_id,decision,finding,consent_id,consent_version,reviewed_by,created_at)
                VALUES(a,p_id,p_case,p_entry,p_decision,v_finding,k.id,k.version,p_actor,v_now) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'consent_'||p_decision,'consent_entry',p_entry,to_jsonb(r));
                RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
            END $$;

            -- The family refused a purpose, or withdrew a consent. Neither needs a form or an approval.
            CREATE FUNCTION eisc_consent_entry_limit(p_actor text,p_case text,p_id text,p_service text,p_purpose text,p_consent text,p_told date,p_source text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.consent_entry%ROWTYPE; k public.consent%ROWTYPE;
                v_purpose text:=btrim(p_purpose); v_service text:=p_service; v_source text:=btrim(p_source); v_now timestamptz; v_earliest date;
            BEGIN
                SELECT * INTO me FROM public.eisc_consent_entry_writer(a,p_actor,p_case);
                v_earliest:=me.referral;
                IF p_consent IS NOT NULL THEN
                    SELECT * INTO k FROM public.consent c WHERE c.agency_id=a AND c.case_id=p_case AND c.id=p_consent ORDER BY c.version DESC LIMIT 1;
                    IF NOT FOUND THEN RAISE EXCEPTION 'Consent of this case required' USING ERRCODE='42501'; END IF;
                    v_service:=k.service_id; v_purpose:=k.purpose;
                    SELECT (k.signed_at AT TIME ZONE g.iana_tz)::date INTO v_earliest FROM public.agency g WHERE g.id=a;
                END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(length(v_purpose),0) NOT BETWEEN 1 AND 200 OR coalesce(length(v_source),0) NOT BETWEEN 3 AND 200
                    OR p_told IS NULL OR p_told<v_earliest OR p_told>me.today
                    OR NOT EXISTS (SELECT 1 FROM public.service s WHERE s.agency_id=a AND s.case_id=p_case AND s.id=v_service)
                THEN RAISE EXCEPTION 'Invalid answer' USING ERRCODE='22023'; END IF;
                SELECT * INTO e FROM public.consent_entry x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (e.case_id,e.service_id,e.purpose,e.answer,e.answered_on,e.source,e.consent_id,e.entered_by)
                        IS DISTINCT FROM (p_case,v_service,v_purpose,CASE WHEN p_consent IS NULL THEN 'refused' ELSE 'withdrawn' END,p_told,v_source,p_consent,p_actor)
                    THEN RAISE EXCEPTION 'consent_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                v_now:=clock_timestamp();
                IF p_consent IS NOT NULL THEN
                    IF k.revoked_at IS NOT NULL THEN RAISE EXCEPTION 'consent_withdrawn' USING ERRCODE='23514'; END IF;
                    k.version:=k.version+1; k.created_by:=p_actor; k.created_at:=v_now;
                    k.revoked_at:=greatest(k.signed_at,public.eisc_consent_entry_day(a,p_told));
                    INSERT INTO public.consent SELECT (k).*;
                ELSIF EXISTS (SELECT 1 FROM public.consent c WHERE c.agency_id=a AND c.case_id=p_case AND c.service_id=v_service AND c.purpose=v_purpose
                    AND c.revoked_at IS NULL AND NOT EXISTS (SELECT 1 FROM public.consent n WHERE n.agency_id=a AND n.id=c.id AND n.version>c.version))
                THEN RAISE EXCEPTION 'consent_current' USING ERRCODE='23514'; END IF;
                INSERT INTO public.consent_entry(agency_id,id,case_id,service_id,purpose,answer,answered_on,source,consent_id,consent_version,entered_by,created_at)
                VALUES(a,p_id,p_case,v_service,v_purpose,CASE WHEN p_consent IS NULL THEN 'refused' ELSE 'withdrawn' END,p_told,v_source,k.id,k.version,p_actor,v_now)
                RETURNING * INTO e;
                PERFORM public.eisc_document_audit(a,p_actor,'consent_'||e.answer,'consent_entry',p_id,to_jsonb(e));
                RETURN public.eisc_consent_entry_view(a,p_actor,p_case);
            END $$;

            -- Services that wait for their first authorization, and what was entered for them.
            CREATE FUNCTION eisc_authorization_entry_view(p_agency text,p_actor text,p_case text,p_allowed boolean)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object(
                    'waiting',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline) ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s WHERE p_allowed AND s.agency_id=p_agency AND s.case_id=p_case AND s.authorization_id IS NULL),
                    'authorizationDocuments',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.eisc_document_latest(p_agency,p_case) l
                            ON l.upload_id=d.id AND l.decision='verified' AND l.kind='authorization'
                        WHERE p_allowed AND d.agency_id=p_agency AND d.case_id=p_case),
                    'authorizations',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',e.id,'status',coalesce(r.decision,'pending'),
                            'serviceId',e.service_id,'discipline',s.discipline,'number',e.number,'startsOn',e.starts_on,'endsOn',e.ends_on,'units',e.units,
                            'enteredBy',e.entered_by,'enteredAt',e.created_at,
                            'document',jsonb_build_object('id',d.id,'label',d.label,'mediaType',b.content_type,
                                'openedByMe',EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=d.agency_id
                                    AND o.upload_id=d.id AND o.opened_by=p_actor)),
                            'canReview',r.id IS NULL AND me.is_open AND me.independent AND author.person_id<>me.person,
                            'review',CASE WHEN r.id IS NOT NULL THEN jsonb_build_object('finding',r.finding,'by',r.reviewed_by,'at',r.created_at) END)
                            ORDER BY e.created_at DESC,e.id),'[]'::jsonb)
                        FROM public.authorization_entry e JOIN public.service s ON s.agency_id=e.agency_id AND s.id=e.service_id
                        JOIN public.case_document_upload d ON d.agency_id=e.agency_id AND d.id=e.upload_id
                        JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        JOIN public.user_account author ON author.agency_id=e.agency_id AND author.id=e.entered_by
                        LEFT JOIN public.authorization_entry_review r ON r.agency_id=e.agency_id AND r.entry_id=e.id
                        WHERE p_allowed AND e.agency_id=p_agency AND e.case_id=p_case))
                FROM public.eisc_document_access(p_agency,p_actor,p_case) me;
            $$;

            CREATE FUNCTION eisc_authorization_entry_add(p_actor text,p_case text,p_id text,p_service text,p_upload text,p_number text,p_starts date,p_ends date,p_units integer)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.authorization_entry%ROWTYPE; s public.service%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                IF NOT public.eisc_plan_entry_access(a,p_actor,p_case)
                    OR NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor)
                THEN RAISE EXCEPTION 'Coordinator of the case with access to plans required' USING ERRCODE='42501'; END IF;
                SELECT * INTO s FROM public.service x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_service;
                IF NOT FOUND OR coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_number,'') !~ '^[A-Za-z0-9][A-Za-z0-9./-]{1,49}$'
                    OR p_starts IS NULL OR p_ends IS NULL OR p_ends<p_starts OR coalesce(p_units,0) NOT BETWEEN 1 AND 10000
                THEN RAISE EXCEPTION 'Invalid authorization' USING ERRCODE='22023'; END IF;
                SELECT * INTO e FROM public.authorization_entry x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (e.case_id,e.service_id,e.upload_id,e.number,e.starts_on,e.ends_on,e.units,e.entered_by)
                        IS DISTINCT FROM (p_case,p_service,p_upload,p_number,p_starts,p_ends,p_units,p_actor)
                    THEN RAISE EXCEPTION 'plan_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF s.authorization_id IS NOT NULL THEN RAISE EXCEPTION 'authorization_exists' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.authorization_entry x WHERE x.agency_id=a AND x.service_id=p_service AND NOT EXISTS (
                    SELECT 1 FROM public.authorization_entry_review r WHERE r.agency_id=a AND r.entry_id=x.id))
                THEN RAISE EXCEPTION 'authorization_pending' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                    WHERE l.upload_id=p_upload AND l.decision='verified' AND l.kind='authorization')
                THEN RAISE EXCEPTION 'authorization_document_unverified' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public."authorization" z WHERE z.agency_id=a AND z.id=p_number)
                THEN RAISE EXCEPTION 'plan_authorization_used' USING ERRCODE='23514'; END IF;
                INSERT INTO public.authorization_entry(agency_id,id,case_id,service_id,upload_id,number,starts_on,ends_on,units,entered_by,created_at)
                VALUES(a,p_id,p_case,p_service,p_upload,p_number,p_starts,p_ends,p_units,p_actor,clock_timestamp()) RETURNING * INTO e;
                PERFORM public.eisc_document_audit(a,p_actor,'authorization_entered','authorization_entry',p_id,to_jsonb(e));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_authorization_entry_decide(p_actor text,p_case text,p_entry text,p_id text,p_decision text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.authorization_entry%ROWTYPE;
                r public.authorization_entry_review%ROWTYPE; v_finding text:=btrim(p_finding); v_now timestamptz;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO e FROM public.authorization_entry x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_entry;
                IF NOT FOUND OR NOT me.independent OR me.person=(SELECT u.person_id FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=e.entered_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('approved','rejected')
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid authorization decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO r FROM public.authorization_entry_review x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.entry_id,r.decision,r.finding,r.reviewed_by) IS DISTINCT FROM (p_entry,p_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'plan_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.authorization_entry_review x WHERE x.agency_id=a AND x.entry_id=p_entry)
                THEN RAISE EXCEPTION 'plan_decided' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=a AND o.upload_id=e.upload_id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;
                v_now:=clock_timestamp();
                IF p_decision='approved' THEN
                    IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l
                        WHERE l.upload_id=e.upload_id AND l.decision='verified' AND l.kind='authorization')
                    THEN RAISE EXCEPTION 'authorization_document_unverified' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.service s WHERE s.agency_id=a AND s.id=e.service_id AND s.authorization_id IS NOT NULL)
                    THEN RAISE EXCEPTION 'authorization_exists' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public."authorization" z WHERE z.agency_id=a AND z.id=e.number)
                    THEN RAISE EXCEPTION 'plan_authorization_used' USING ERRCODE='23514'; END IF;
                    INSERT INTO public."authorization"(agency_id,id,version,service_id,start_date,end_date,balance_units,created_by,created_at)
                    VALUES(a,e.number,1,e.service_id,e.starts_on,e.ends_on,e.units,p_actor,v_now);
                    UPDATE public.service s SET authorization_id=e.number,authorization_version=1 WHERE s.agency_id=a AND s.id=e.service_id;
                END IF;
                INSERT INTO public.authorization_entry_review(agency_id,id,case_id,entry_id,decision,finding,reviewed_by,created_at)
                VALUES(a,p_id,p_case,p_entry,p_decision,v_finding,p_actor,v_now) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'authorization_'||p_decision,'authorization_entry',p_entry,to_jsonb(r));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            -- A letter with an authorization is a kind of document. Administrators can also grant consent to the
            -- coordinator of the case. The supervisor's list counts what waits, and the usual purposes are offered.
            DO $$
            DECLARE x record; v_old text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('eisc_document_kind(text)','''family_plan'',','''family_plan'',''authorization'','),
                    ('eisc_case_access_grant(text,text,text,text,text)','THEN RAISE EXCEPTION ''Case unavailable'' USING ERRCODE=''42501''; END IF;',
                     'THEN RAISE EXCEPTION ''Case unavailable'' USING ERRCODE=''42501''; END IF;
                        IF p_scope=''consents'' AND p_account=c.assigned_coordinator_id THEN v_role:=''coordinator''; END IF;'),
                    ('eisc_case_access_end(text,text,text)','AND role=public.eisc_case_access_role(scope)',
                     'AND (role=public.eisc_case_access_role(scope) OR (role,scope)=(''coordinator'',''consents''))'),
                    ('eisc_case_access_view(text,text,timestamptz)','AND a.role=public.eisc_case_access_role(a.scope)',
                     'AND (a.role=public.eisc_case_access_role(a.scope) OR (a.role,a.scope)=(''coordinator'',''consents''))'),
                    ('eisc_plan_entry_view(text,text,text)','SELECT jsonb_build_object(''caseId'',c.id,',
                     'SELECT public.eisc_authorization_entry_view(p_agency,p_actor,p_case,x.allowed)||jsonb_build_object(''caseId'',c.id,'),
                    ('eisc_evidence_makers(text,text,text)','(SELECT ''cpse_transition'' AS purpose',
                     '(SELECT unnest(ARRAY[''cpse_transition'',''service_start'',''provider_search'',''telehealth'']) AS purpose'),
                    ('eisc_document_cases(text)','''plans'',(SELECT count(*)',
                     '''consents'',(SELECT count(*) FROM public.consent_entry n WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND c.status=''open'' AND n.answer=''given'' AND NOT EXISTS (SELECT 1 FROM public.consent_entry_review r WHERE r.agency_id=n.agency_id AND r.entry_id=n.id)),
                      ''plans'',(SELECT count(*) FROM public.authorization_entry n WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND c.status=''open'' AND NOT EXISTS (SELECT 1 FROM public.authorization_entry_review r WHERE r.agency_id=n.agency_id AND r.entry_id=n.id))+(SELECT count(*)')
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
                UNION ALL SELECT 'consent_entry',x.id,to_jsonb(x) FROM public.consent_entry x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'consent_entry_review',x.id,to_jsonb(x) FROM public.consent_entry_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'authorization_entry',x.id,to_jsonb(x) FROM public.authorization_entry x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'authorization_entry_review',x.id,to_jsonb(x) FROM public.authorization_entry_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_consent\_entry\_%' OR p.proname LIKE 'eisc\_authorization\_entry\_%') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
