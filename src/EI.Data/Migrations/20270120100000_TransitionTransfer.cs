using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The transfer of documents to the school district: the parent's permission for the transition forms and, separately,
// for the evaluation reports; each transfer with its day, channel and exact list; and each receipt with the documents
// it lists. A document counts as delivered only when a receipt lists it (guide case EI-16). EISC sends nothing.
[DbContext(typeof(EiscDbContext))]
[Migration("20270120100000_TransitionTransfer")]
public sealed class TransitionTransfer : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE transition_permission(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                covers text NOT NULL CHECK (covers IN ('forms','evaluation_reports')),
                signed_on date NOT NULL,
                signed_by text NOT NULL CHECK (length(signed_by) BETWEEN 2 AND 200),
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE transition_transfer(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                sent_on date NOT NULL,
                channel text NOT NULL CHECK (length(channel) BETWEEN 2 AND 200),
                documents jsonb NOT NULL CHECK (jsonb_typeof(documents)='array' AND jsonb_array_length(documents) BETWEEN 1 AND 30),
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE transition_receipt(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                transfer_id text NOT NULL,
                received_on date NOT NULL,
                reference text NOT NULL CHECK (length(reference) BETWEEN 2 AND 200),
                documents jsonb NOT NULL CHECK (jsonb_typeof(documents)='array' AND jsonb_array_length(documents) BETWEEN 1 AND 30),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id,transfer_id) REFERENCES transition_transfer(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['transition_permission','transition_transfer','transition_receipt'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', t);
                    EXECUTE format($p$CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting('eisc.agency_id',true))
                        WITH CHECK (agency_id=current_setting('eisc.agency_id',true))$p$, t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()', t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()', t);
                    EXECUTE format('REVOKE ALL ON %I FROM PUBLIC', t);
                END LOOP;
            END $$;

            -- The page of parts 1 and 2, with the permissions and transfers added. A document is delivered when a receipt
            -- for its transfer lists it.
            ALTER FUNCTION eisc_transition_view(text,text,text) RENAME TO eisc_transition_view_steps;

            CREATE FUNCTION eisc_transition_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT public.eisc_transition_view_steps(p_agency,p_actor,p_case)||jsonb_build_object(
                    'permissions',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'covers',p.covers,'signedOn',p.signed_on,'signedBy',p.signed_by,
                        'note',p.note) ORDER BY p.signed_on,p.created_at),'[]'::jsonb)
                        FROM public.transition_permission p WHERE p.agency_id=p_agency AND p.case_id=p_case),
                    'transfers',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',t.id,'sentOn',t.sent_on,'channel',t.channel,'note',t.note,
                        'documents',(SELECT jsonb_agg(d.doc||jsonb_build_object('delivered',EXISTS (SELECT 1 FROM public.transition_receipt r
                                WHERE r.agency_id=t.agency_id AND r.transfer_id=t.id AND r.documents ? (d.doc->>'name'))) ORDER BY d.n)
                            FROM jsonb_array_elements(t.documents) WITH ORDINALITY d(doc,n)),
                        'receipts',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'receivedOn',r.received_on,'reference',r.reference,
                            'documents',r.documents) ORDER BY r.received_on,r.created_at),'[]'::jsonb)
                            FROM public.transition_receipt r WHERE r.agency_id=t.agency_id AND r.transfer_id=t.id))
                        ORDER BY t.sent_on,t.created_at),'[]'::jsonb)
                        FROM public.transition_transfer t WHERE t.agency_id=p_agency AND t.case_id=p_case));
            $$;

            -- The parent's permission to send one kind of document, signed on a day that has passed.
            CREATE FUNCTION eisc_transition_permission(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_permission%ROWTYPE;
                v_id text:=p_body->>'id'; v_covers text:=p_body->>'covers'; v_by text:=btrim(coalesce(p_body->>'signedBy',''));
                v_note text:=nullif(btrim(coalesce(p_body->>'note','')),''); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'signedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid permission' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_covers,'') NOT IN ('forms','evaluation_reports') OR v_on IS NULL
                    OR v_on>me.today OR v_on<me.referral OR length(v_by) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid permission' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_permission x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.covers,saved.signed_on,saved.signed_by,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_covers,v_on,v_by,v_note,p_actor)
                    THEN RAISE EXCEPTION 'transition_permission_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_permission(agency_id,id,case_id,covers,signed_on,signed_by,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_covers,v_on,v_by,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_permission','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            -- One transfer with its exact list. Each kind listed needs its own permission, and a document a receipt already
            -- lists is not sent again.
            CREATE FUNCTION eisc_transition_transfer(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_transfer%ROWTYPE;
                v_id text:=p_body->>'id'; v_channel text:=btrim(coalesce(p_body->>'channel','')); v_note text:=nullif(btrim(coalesce(p_body->>'note','')),'');
                v_docs jsonb; v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'sentOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid transfer' USING ERRCODE='22023'; END;
                IF jsonb_typeof(p_body->'documents') IS DISTINCT FROM 'array' OR jsonb_array_length(p_body->'documents') NOT BETWEEN 1 AND 30
                    OR EXISTS (SELECT 1 FROM jsonb_array_elements(p_body->'documents') d(x) WHERE jsonb_typeof(d.x)<>'object'
                        OR (SELECT count(*) FROM jsonb_object_keys(d.x))<>2 OR jsonb_typeof(d.x->'name') IS DISTINCT FROM 'string'
                        OR coalesce(d.x->>'category','') NOT IN ('form','evaluation_report') OR length(btrim(d.x->>'name')) NOT BETWEEN 2 AND 200)
                THEN RAISE EXCEPTION 'Invalid transfer' USING ERRCODE='22023'; END IF;
                SELECT jsonb_agg(jsonb_build_object('name',btrim(d.x->>'name'),'category',d.x->>'category') ORDER BY d.n) INTO v_docs
                FROM jsonb_array_elements(p_body->'documents') WITH ORDINALITY d(x,n);
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_channel) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                    OR (SELECT count(DISTINCT lower(d->>'name')) FROM jsonb_array_elements(v_docs) d)<>jsonb_array_length(v_docs)
                THEN RAISE EXCEPTION 'Invalid transfer' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_transfer x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.sent_on,saved.channel,saved.documents,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_on,v_channel,v_docs,v_note,p_actor)
                    THEN RAISE EXCEPTION 'transition_transfer_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_array_elements(v_docs) d WHERE d->>'category'='form')
                    AND NOT EXISTS (SELECT 1 FROM public.transition_permission p WHERE p.agency_id=a AND p.case_id=p_case AND p.covers='forms' AND p.signed_on<=v_on)
                THEN RAISE EXCEPTION 'transition_needs_forms_permission' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_array_elements(v_docs) d WHERE d->>'category'='evaluation_report')
                    AND NOT EXISTS (SELECT 1 FROM public.transition_permission p WHERE p.agency_id=a AND p.case_id=p_case
                        AND p.covers='evaluation_reports' AND p.signed_on<=v_on)
                THEN RAISE EXCEPTION 'transition_needs_report_permission' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_array_elements(v_docs) d, public.transition_receipt r, jsonb_array_elements_text(r.documents) got(name)
                    WHERE r.agency_id=a AND r.case_id=p_case AND lower(got.name)=lower(d->>'name'))
                THEN RAISE EXCEPTION 'transition_document_delivered' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_transfer(agency_id,id,case_id,sent_on,channel,documents,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_on,v_channel,v_docs,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_transfer','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            -- A receipt for one transfer, listing the documents it names. Each must be on that transfer's list.
            CREATE FUNCTION eisc_transition_receipt(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_receipt%ROWTYPE; sent public.transition_transfer%ROWTYPE;
                v_id text:=p_body->>'id'; v_transfer text:=p_body->>'transferId'; v_ref text:=btrim(coalesce(p_body->>'reference',''));
                v_docs jsonb; v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'receivedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END;
                IF jsonb_typeof(p_body->'documents') IS DISTINCT FROM 'array' OR jsonb_array_length(p_body->'documents') NOT BETWEEN 1 AND 30
                    OR EXISTS (SELECT 1 FROM jsonb_array_elements(p_body->'documents') d(x) WHERE jsonb_typeof(d.x)<>'string')
                THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END IF;
                SELECT * INTO sent FROM public.transition_transfer t WHERE t.agency_id=a AND t.case_id=p_case AND t.id=v_transfer;
                -- The transfer's own spelling of each name, so a receipt matches its list exactly.
                SELECT jsonb_agg((SELECT s->>'name' FROM jsonb_array_elements(sent.documents) s WHERE lower(s->>'name')=lower(btrim(d.x)))
                    ORDER BY d.n) INTO v_docs FROM jsonb_array_elements_text(p_body->'documents') WITH ORDINALITY d(x,n);
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR sent.id IS NULL OR v_on IS NULL OR v_on>me.today OR v_on<sent.sent_on
                    OR length(v_ref) NOT BETWEEN 2 AND 200
                THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_array_elements(v_docs) d WHERE d='null'::jsonb)
                THEN RAISE EXCEPTION 'transition_receipt_not_sent' USING ERRCODE='23514'; END IF;
                IF (SELECT count(DISTINCT d) FROM jsonb_array_elements_text(v_docs) d)<>jsonb_array_length(v_docs)
                THEN RAISE EXCEPTION 'Invalid receipt' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_receipt x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.transfer_id,saved.received_on,saved.reference,saved.documents,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_transfer,v_on,v_ref,v_docs,p_actor)
                    THEN RAISE EXCEPTION 'transition_receipt_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_receipt(agency_id,id,case_id,transfer_id,received_on,reference,documents,entered_by,created_at)
                VALUES(a,v_id,p_case,v_transfer,v_on,v_ref,v_docs,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_receipt','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'transition_permission',x.id,to_jsonb(x) FROM public.transition_permission x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'transition_transfer',x.id,to_jsonb(x) FROM public.transition_transfer x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'transition_receipt',x.id,to_jsonb(x) FROM public.transition_receipt x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_transition_view(text,text,text),eisc_transition_view_steps(text,text,text),
                eisc_transition_permission(text,text,jsonb),eisc_transition_transfer(text,text,jsonb),eisc_transition_receipt(text,text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
