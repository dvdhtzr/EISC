using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the coordinator of a case file documents and ask for them, and an
// independent supervisor decide what each document really is.
[DbContext(typeof(EiscDbContext))]
[Migration("20261230200000_CaseDocuments")]
public sealed class CaseDocuments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_document_kind(p_kind text)
            RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT coalesce(p_kind IN ('progress_report','health_form','consent_form','change_form','prescription',
                    'attendance_page','other'),false);
            $$;

            CREATE TABLE document_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                kind text NOT NULL CHECK (eisc_document_kind(kind)),
                label text NOT NULL CHECK (length(label) BETWEEN 3 AND 200),
                recipient text NOT NULL CHECK (length(recipient) BETWEEN 2 AND 200),
                requested_on date NOT NULL,
                requested_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,requested_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE case_document_upload(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                blob_id text NOT NULL,
                -- What the person who filed it thinks it is. The review decides.
                kind text NOT NULL CHECK (eisc_document_kind(kind)),
                label text NOT NULL CHECK (length(label) BETWEEN 3 AND 200),
                received_on date NOT NULL,
                request_id text,
                uploaded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                UNIQUE(agency_id,case_id,blob_id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES document_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,uploaded_by) REFERENCES user_account(agency_id,id)
            );
            -- A verified request has no row here. The latest review of a document says so.
            CREATE TABLE document_request_step(
                agency_id text NOT NULL,
                request_id text NOT NULL,
                case_id text NOT NULL,
                step text NOT NULL CHECK (step IN ('sent','returned','withdrawn')),
                occurred_on date NOT NULL,
                reason text CHECK (length(reason) BETWEEN 10 AND 500),
                -- Set when filing the answer recorded the return.
                upload_id text,
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,request_id,step),
                CHECK ((step='withdrawn')=(reason IS NOT NULL)),
                CHECK (upload_id IS NULL OR step='returned'),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES document_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE document_opening(
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                upload_id text NOT NULL,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX document_opening_document ON document_opening(agency_id,upload_id,opened_by);
            CREATE TABLE document_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                upload_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                decision text NOT NULL CHECK (decision IN ('verified','rejected')),
                kind text CHECK (kind IS NULL OR eisc_document_kind(kind)),
                request_id text,
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,upload_id,version),
                CHECK ((decision='verified')=(kind IS NOT NULL)),
                CHECK (request_id IS NULL OR decision='verified'),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,request_id) REFERENCES document_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['document_request','case_document_upload','document_request_step',
                    'document_opening','document_review'] LOOP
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

            -- Who this account is on the case: its coordinator, or a supervisor who
            -- may review documents. Reviewing also needs a person who does not
            -- coordinate the case, whichever account they use.
            CREATE FUNCTION eisc_document_access(p_agency text,p_actor text,p_case text,
                OUT person text,OUT independent boolean,OUT is_open boolean,OUT today date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp(); v_role text;
            BEGIN
                SELECT u.person_id,x.role,c.status='open',(v_now AT TIME ZONE g.iana_tz)::date
                    INTO person,v_role,is_open,today
                FROM public.user_account u
                JOIN public.assignment x ON x.agency_id=u.agency_id AND x.agency_user_id=u.id AND x.case_id=p_case
                JOIN public."case" c ON c.agency_id=x.agency_id AND c.id=x.case_id
                JOIN public.agency g ON g.id=c.agency_id
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                  AND x.role=ANY(u.roles) AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)
                  AND ((x.role='coordinator' AND x.scope='events' AND c.assigned_coordinator_id=u.id)
                    OR (x.role='supervisor' AND x.scope='documents_review'))
                ORDER BY x.role LIMIT 1;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current case document access required' USING ERRCODE='42501'; END IF;
                independent:=v_role='supervisor' AND NOT EXISTS (
                    SELECT 1 FROM public.user_account o JOIN public."case" c ON c.agency_id=o.agency_id AND c.id=p_case
                    WHERE o.agency_id=p_agency AND o.person_id=person AND (o.id=c.assigned_coordinator_id
                        OR EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=o.agency_id AND x.case_id=p_case
                            AND x.agency_user_id=o.id AND x.role='coordinator'
                            AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))));
            END $$;

            CREATE FUNCTION eisc_document_audit(p_agency text,p_actor text,p_action text,p_kind text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',p_action,p_kind,
                    p_target,clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;

            CREATE FUNCTION eisc_document_latest(p_agency text,p_case text)
            RETURNS SETOF public.document_review LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT DISTINCT ON (r.upload_id) r.* FROM public.document_review r
                WHERE r.agency_id=p_agency AND r.case_id=p_case ORDER BY r.upload_id,r.version DESC;
            $$;

            -- What a decision depends on. It changes with the case, the coordinator and each review.
            CREATE FUNCTION eisc_document_state(p_upload public.case_document_upload)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT encode(sha256(convert_to(jsonb_build_object('upload',to_jsonb(p_upload),'child',c.child_id,
                    'coordinator',c.assigned_coordinator_id,'status',c.status,'version',(SELECT coalesce(max(r.version),0)
                        FROM public.document_review r WHERE r.agency_id=c.agency_id AND r.upload_id=p_upload.id))::text,'UTF8')),'hex')
                FROM public."case" c WHERE c.agency_id=p_upload.agency_id AND c.id=p_upload.case_id;
            $$;

            CREATE FUNCTION eisc_document_request_status(p_request public.document_request)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE
                    WHEN EXISTS (SELECT 1 FROM public.eisc_document_latest(p_request.agency_id,p_request.case_id) r
                        WHERE r.request_id=p_request.id) THEN 'verified'
                    ELSE coalesce((SELECT s.step FROM public.document_request_step s
                        WHERE s.agency_id=p_request.agency_id AND s.request_id=p_request.id
                        ORDER BY array_position(ARRAY['withdrawn','returned','sent'],s.step) LIMIT 1),'requested') END;
            $$;

            CREATE FUNCTION eisc_document_opened(p_upload public.case_document_upload,p_actor text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=p_upload.agency_id
                    AND o.upload_id=p_upload.id AND o.opened_by=p_actor AND o.created_at>coalesce((SELECT max(r.created_at)
                        FROM public.document_review r WHERE r.agency_id=o.agency_id AND r.upload_id=o.upload_id),'-infinity'));
            $$;

            CREATE FUNCTION eisc_document_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,
                    'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label,'filedAs',d.kind,
                            'kind',latest.kind,'status',coalesce(latest.decision,'waiting'),'receivedOn',d.received_on,
                            'requestId',d.request_id,'mediaType',b.content_type,'bytes',b.length_bytes,'sha256',b.hash,
                            'filedBy',d.uploaded_by,'filedAt',d.created_at,'state',public.eisc_document_state(d),
                            'openedByMe',public.eisc_document_opened(d,p_actor),
                            'canReview',me.is_open AND me.independent AND filer.person_id<>me.person,
                            'openings',(SELECT coalesce(jsonb_agg(jsonb_build_object('by',o.opened_by,'at',o.created_at)
                                ORDER BY o.created_at DESC,o.id),'[]'::jsonb) FROM public.document_opening o
                                WHERE o.agency_id=d.agency_id AND o.upload_id=d.id),
                            'reviews',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'decision',r.decision,'kind',r.kind,
                                'requestId',r.request_id,'finding',r.finding,'by',r.reviewed_by,'at',r.created_at)
                                ORDER BY r.version DESC),'[]'::jsonb) FROM public.document_review r
                                WHERE r.agency_id=d.agency_id AND r.upload_id=d.id)) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        JOIN public.user_account filer ON filer.agency_id=d.agency_id AND filer.id=d.uploaded_by
                        LEFT JOIN public.eisc_document_latest(p_agency,p_case) latest ON latest.upload_id=d.id
                        WHERE d.agency_id=c.agency_id AND d.case_id=c.id),
                    'requests',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',q.id,'kind',q.kind,'label',q.label,
                            'recipient',q.recipient,'requestedOn',q.requested_on,'requestedBy',q.requested_by,
                            'status',public.eisc_document_request_status(q),
                            'hasDocument',EXISTS (SELECT 1 FROM public.case_document_upload d
                                WHERE d.agency_id=q.agency_id AND d.request_id=q.id),
                            'steps',(SELECT coalesce(jsonb_agg(jsonb_build_object('step',s.step,'occurredOn',s.occurred_on,
                                'reason',s.reason,'by',s.recorded_by,'at',s.created_at) ORDER BY s.created_at,s.step),'[]'::jsonb)
                                FROM public.document_request_step s WHERE s.agency_id=q.agency_id AND s.request_id=q.id))
                            ORDER BY q.created_at DESC,q.id),'[]'::jsonb)
                        FROM public.document_request q WHERE q.agency_id=c.agency_id AND q.case_id=c.id))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN LATERAL public.eisc_document_access(p_agency,p_actor,p_case) me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_document_list(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                RETURN public.eisc_document_view(a,p_actor,p_case);
            END $$;

            -- The cases whose documents this supervisor may review, and how many wait.
            CREATE FUNCTION eisc_document_cases(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp();
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                RETURN (SELECT jsonb_build_object('cases',coalesce(jsonb_agg(jsonb_build_object('caseId',c.id,'status',c.status,
                        'waiting',(SELECT count(*) FROM public.case_document_upload d WHERE d.agency_id=c.agency_id AND d.case_id=c.id
                            AND NOT EXISTS (SELECT 1 FROM public.document_review r WHERE r.agency_id=d.agency_id AND r.upload_id=d.id)),
                        'documents',(SELECT count(*) FROM public.case_document_upload d
                            WHERE d.agency_id=c.agency_id AND d.case_id=c.id)) ORDER BY c.id),'[]'::jsonb))
                    FROM public."case" c WHERE c.agency_id=a AND EXISTS (SELECT 1 FROM public.assignment x
                        WHERE x.agency_id=a AND x.case_id=c.id AND x.agency_user_id=p_actor AND x.role='supervisor'
                          AND x.scope='documents_review' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)));
            END $$;

            CREATE FUNCTION eisc_document_file(p_actor text,p_case text,p_id text,p_kind text,p_label text,p_received date,
                p_request text,p_hash text,p_length bigint,p_media text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_now timestamptz:=clock_timestamp();
                v_label text:=btrim(p_label); retained record; source public.blob%ROWTYPE; q public.document_request%ROWTYPE;
                v_blob text; v_sent date;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR NOT public.eisc_document_kind(p_kind)
                    OR coalesce(length(v_label),0) NOT BETWEEN 3 AND 200 OR p_received IS NULL OR p_received>me.today
                    OR coalesce(p_hash,'') !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR coalesce(p_media,'') NOT IN ('application/pdf','image/png','image/jpeg')
                THEN RAISE EXCEPTION 'Invalid document' USING ERRCODE='22023'; END IF;

                SELECT d.*,b.hash INTO retained FROM public.case_document_upload d JOIN public.blob b
                    ON b.agency_id=d.agency_id AND b.id=d.blob_id WHERE d.agency_id=a AND d.id=p_id;
                IF FOUND THEN
                    IF (retained.case_id,retained.hash,retained.kind,retained.label,retained.received_on,retained.request_id,retained.uploaded_by)
                        IS DISTINCT FROM (p_case,p_hash,p_kind,v_label,p_received,p_request,p_actor)
                    THEN RAISE EXCEPTION 'document_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_document_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                -- The same file again, sent by a page that lost its first answer.
                SELECT d.* INTO retained FROM public.case_document_upload d JOIN public.blob b
                    ON b.agency_id=d.agency_id AND b.id=d.blob_id WHERE d.agency_id=a AND d.case_id=p_case AND b.hash=p_hash;
                IF FOUND THEN
                    IF (retained.kind,retained.request_id) IS DISTINCT FROM (p_kind,p_request)
                    THEN RAISE EXCEPTION 'document_already_filed' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_document_view(a,p_actor,p_case);
                END IF;

                IF p_request IS NOT NULL THEN
                    SELECT * INTO q FROM public.document_request WHERE agency_id=a AND case_id=p_case AND id=p_request;
                    IF NOT FOUND THEN RAISE EXCEPTION 'Document request unavailable' USING ERRCODE='42501'; END IF;
                    CASE public.eisc_document_request_status(q)
                        WHEN 'requested' THEN RAISE EXCEPTION 'document_request_not_sent' USING ERRCODE='23514';
                        WHEN 'withdrawn' THEN RAISE EXCEPTION 'document_request_withdrawn' USING ERRCODE='23514';
                        WHEN 'verified' THEN RAISE EXCEPTION 'document_request_completed' USING ERRCODE='23514';
                        ELSE NULL;
                    END CASE;
                    SELECT s.occurred_on INTO STRICT v_sent FROM public.document_request_step s
                        WHERE s.agency_id=a AND s.request_id=p_request AND s.step='sent';
                    IF p_received<v_sent THEN RAISE EXCEPTION 'document_received_too_early' USING ERRCODE='23514'; END IF;
                END IF;

                SELECT * INTO source FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'document_integrity_blocked' USING ERRCODE='23514'; END IF;
                    v_blob:=source.id;
                ELSE
                    v_blob:='upload-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,v_blob,'originals',p_hash,p_length,p_media,p_actor,v_now);
                END IF;
                INSERT INTO public.case_document_upload(agency_id,id,case_id,blob_id,kind,label,received_on,request_id,uploaded_by,created_at)
                VALUES(a,p_id,p_case,v_blob,p_kind,v_label,p_received,p_request,p_actor,v_now);
                INSERT INTO public.document_request_step(agency_id,request_id,case_id,step,occurred_on,upload_id,recorded_by,created_at)
                    SELECT a,p_request,p_case,'returned',p_received,p_id,p_actor,v_now WHERE p_request IS NOT NULL
                    ON CONFLICT DO NOTHING;
                PERFORM public.eisc_document_audit(a,p_actor,'document_filed','case_document_upload',p_id,
                    jsonb_build_object('case',p_case,'hash',p_hash,'kind',p_kind,'label',v_label,'received',p_received,'request',p_request));
                RETURN public.eisc_document_view(a,p_actor,p_case);
            END $$;

            -- Records the opening and says which file to serve. The caller commits
            -- only after the stored file matched its hash.
            CREATE FUNCTION eisc_document_open(p_actor text,p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); source public.blob%ROWTYPE;
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                SELECT b.* INTO source FROM public.case_document_upload d JOIN public.blob b
                    ON b.agency_id=d.agency_id AND b.id=d.blob_id WHERE d.agency_id=a AND d.case_id=p_case AND d.id=p_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Document unavailable' USING ERRCODE='42501'; END IF;
                INSERT INTO public.document_opening(agency_id,id,case_id,upload_id,opened_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_case,p_id,p_actor,clock_timestamp());
                PERFORM public.eisc_document_audit(a,p_actor,'document_opened','case_document_upload',p_id,
                    jsonb_build_object('case',p_case,'hash',source.hash));
                RETURN jsonb_build_object('sha256',source.hash,'lengthBytes',source.length_bytes,'mediaType',source.content_type);
            END $$;

            CREATE FUNCTION eisc_document_decide(p_actor text,p_case text,p_upload text,p_id text,p_state text,p_decision text,
                p_kind text,p_request text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_finding text:=btrim(p_finding);
                d public.case_document_upload%ROWTYPE; r public.document_review%ROWTYPE; q public.document_request%ROWTYPE;
                v_status text;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO d FROM public.case_document_upload WHERE agency_id=a AND case_id=p_case AND id=p_upload;
                -- People are compared, not accounts, so a second account does not help.
                IF NOT FOUND OR NOT me.independent OR me.person=(SELECT u.person_id FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=d.uploaded_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('verified','rejected')
                    OR (p_decision='verified')<>public.eisc_document_kind(p_kind)
                    OR (p_decision='rejected' AND (p_kind IS NOT NULL OR p_request IS NOT NULL))
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid document decision' USING ERRCODE='22023'; END IF;

                SELECT * INTO r FROM public.document_review WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF (r.upload_id,r.decision,r.kind,r.request_id,r.finding,r.reviewed_by)
                        IS DISTINCT FROM (p_upload,p_decision,p_kind,p_request,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'document_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_document_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF p_state IS DISTINCT FROM public.eisc_document_state(d)
                THEN RAISE EXCEPTION 'document_changed' USING ERRCODE='23514'; END IF;
                IF NOT public.eisc_document_opened(d,p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;

                IF p_request IS NOT NULL THEN
                    SELECT * INTO q FROM public.document_request WHERE agency_id=a AND case_id=p_case AND id=p_request;
                    IF NOT FOUND THEN RAISE EXCEPTION 'Document request unavailable' USING ERRCODE='42501'; END IF;
                    IF q.kind<>p_kind THEN RAISE EXCEPTION 'document_kind_mismatch' USING ERRCODE='23514'; END IF;
                    v_status:=public.eisc_document_request_status(q);
                    IF v_status='withdrawn' THEN RAISE EXCEPTION 'document_request_withdrawn' USING ERRCODE='23514'; END IF;
                    IF v_status='requested' THEN RAISE EXCEPTION 'document_request_not_sent' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l WHERE l.request_id=p_request AND l.upload_id<>p_upload)
                    THEN RAISE EXCEPTION 'document_request_completed' USING ERRCODE='23514'; END IF;
                END IF;
                INSERT INTO public.document_review(agency_id,id,case_id,upload_id,version,decision,kind,request_id,finding,reviewed_by,created_at)
                VALUES(a,p_id,p_case,p_upload,(SELECT coalesce(max(x.version),0)+1 FROM public.document_review x
                    WHERE x.agency_id=a AND x.upload_id=p_upload),p_decision,p_kind,p_request,v_finding,p_actor,clock_timestamp());
                PERFORM public.eisc_document_audit(a,p_actor,'document_'||p_decision,'case_document_upload',p_upload,
                    jsonb_build_object('review',p_id,'state',p_state,'kind',p_kind,'request',p_request,'finding',v_finding));
                RETURN public.eisc_document_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_document_request_add(p_actor text,p_case text,p_id text,p_kind text,p_label text,
                p_recipient text,p_requested date)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; retained public.document_request%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR NOT public.eisc_document_kind(p_kind)
                    OR coalesce(length(btrim(p_label)),0) NOT BETWEEN 3 AND 200
                    OR coalesce(length(btrim(p_recipient)),0) NOT BETWEEN 2 AND 200
                    OR p_requested IS NULL OR p_requested>me.today
                THEN RAISE EXCEPTION 'Invalid document request' USING ERRCODE='22023'; END IF;
                SELECT * INTO retained FROM public.document_request WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF (retained.case_id,retained.kind,retained.label,retained.recipient,retained.requested_on,retained.requested_by)
                        IS DISTINCT FROM (p_case,p_kind,btrim(p_label),btrim(p_recipient),p_requested,p_actor)
                    THEN RAISE EXCEPTION 'document_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_document_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.document_request(agency_id,id,case_id,kind,label,recipient,requested_on,requested_by,created_at)
                VALUES(a,p_id,p_case,p_kind,btrim(p_label),btrim(p_recipient),p_requested,p_actor,clock_timestamp())
                    RETURNING * INTO retained;
                PERFORM public.eisc_document_audit(a,p_actor,'document_requested','document_request',p_id,to_jsonb(retained));
                RETURN public.eisc_document_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_document_request_record(p_actor text,p_case text,p_id text,p_step text,p_on date,p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_reason text:=btrim(p_reason);
                q public.document_request%ROWTYPE; s public.document_request_step%ROWTYPE; v_status text; v_after date;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO q FROM public.document_request WHERE agency_id=a AND case_id=p_case AND id=p_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Document request unavailable' USING ERRCODE='42501'; END IF;
                IF coalesce(p_step,'') NOT IN ('sent','returned','withdrawn') OR p_on IS NULL OR p_on>me.today
                    OR (p_step='withdrawn')<>(p_reason IS NOT NULL) OR length(v_reason) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid request step' USING ERRCODE='22023'; END IF;
                SELECT * INTO s FROM public.document_request_step WHERE agency_id=a AND request_id=p_id AND step=p_step;
                IF FOUND THEN
                    IF (s.occurred_on,s.reason,s.recorded_by) IS DISTINCT FROM (p_on,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'document_step_recorded' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_document_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                v_status:=public.eisc_document_request_status(q);
                IF v_status='withdrawn' THEN RAISE EXCEPTION 'document_request_withdrawn' USING ERRCODE='23514'; END IF;
                IF p_step='returned' AND v_status='requested'
                THEN RAISE EXCEPTION 'document_request_not_sent' USING ERRCODE='23514'; END IF;
                IF p_step='withdrawn' AND (v_status='verified' OR EXISTS (SELECT 1 FROM public.case_document_upload d
                    WHERE d.agency_id=a AND d.request_id=p_id))
                THEN RAISE EXCEPTION 'document_request_answered' USING ERRCODE='23514'; END IF;
                SELECT greatest(q.requested_on,max(x.occurred_on)) INTO v_after FROM public.document_request_step x
                    WHERE x.agency_id=a AND x.request_id=p_id;
                IF p_on<v_after THEN RAISE EXCEPTION 'Request steps must be in order' USING ERRCODE='22023'; END IF;
                INSERT INTO public.document_request_step(agency_id,request_id,case_id,step,occurred_on,reason,recorded_by,created_at)
                VALUES(a,p_id,p_case,p_step,p_on,v_reason,p_actor,clock_timestamp()) RETURNING * INTO s;
                PERFORM public.eisc_document_audit(a,p_actor,'document_request_'||p_step,'document_request',p_id,to_jsonb(s));
                RETURN public.eisc_document_view(a,p_actor,p_case);
            END $$;

            -- Records that a case gained after the reviewer export was built. They join
            -- its direct records, so the export also finds their people, files and audit entries.
            CREATE FUNCTION eisc_case_export_more(p_agency text,p_case text)
            RETURNS TABLE(section text,record_id text,record jsonb) LANGUAGE sql STABLE
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT 'uploaded_document',x.id,to_jsonb(x) FROM public.case_document_upload x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_opening',x.id,to_jsonb(x) FROM public.document_opening x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_review',x.id,to_jsonb(x) FROM public.document_review x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_request',x.id,to_jsonb(x) FROM public.document_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_request_step',x.request_id||':'||x.step,to_jsonb(x) FROM public.document_request_step x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $$;
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_case_records(text,text)'::regprocedure);
                v_new text:=regexp_replace(v_old,'\)\s*,\s*audited AS MATERIALIZED \(',
                    ' UNION ALL SELECT * FROM public.eisc_case_export_more(a,p_case) ), audited AS MATERIALIZED (');
            BEGIN
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_document\_%' OR p.proname='eisc_case_export_more') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
