using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Carrying out an approved disposal (design page 17; decision 2 of the gap closure plan). The second half of M27
// part 3.
//
// A supervisor with the case's reviewer export, who is not the administrator that approved it, carries out the
// disposal of a closed case once the approval stands and no legal hold is in place. In one transaction EISC deletes
// every record of the case, with the records that depend on them, and the document rows only that case used. It keeps
// the case row with the child's identifying details blanked, the audit entries, the reviewer export receipts, the
// assignments, the legal holds, the destruction requests and the approval. For every deleted record it keeps the table,
// its key and the SHA-256 of its content. The application removes the document and export files after the commit and
// writes the disposal register that travels with backups. A record that another case still uses stops the disposal.
[DbContext(typeof(EiscDbContext))]
[Migration("20270204100000_DisposalCarryOut")]
public sealed class DisposalCarryOut : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE disposal_record(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                approval_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500 AND reason=btrim(reason)),
                -- The document and export files to remove: [{bucket, sha256}].
                files jsonb NOT NULL CHECK (jsonb_typeof(files)='array'),
                removed_rows integer NOT NULL CHECK (removed_rows>=0),
                carried_out_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id),
                UNIQUE(agency_id,approval_id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,approval_id) REFERENCES disposal_approval(agency_id,id),
                FOREIGN KEY(agency_id,carried_out_by) REFERENCES user_account(agency_id,id)
            );

            -- What was deleted: the table, the key of the record and the SHA-256 of its content as JSON.
            CREATE TABLE disposal_removed_row(
                agency_id text NOT NULL,
                disposal_id text NOT NULL,
                table_name text NOT NULL,
                row_key jsonb NOT NULL,
                row_sha256 text NOT NULL CHECK (row_sha256 ~ '^[0-9a-f]{64}$'),
                PRIMARY KEY(agency_id,disposal_id,table_name,row_key),
                -- Checked at the commit: the disposal is recorded after its rows are deleted.
                FOREIGN KEY(agency_id,disposal_id) REFERENCES disposal_record(agency_id,id) DEFERRABLE INITIALLY DEFERRED
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['disposal_record','disposal_removed_row'] LOOP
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

            -- The one deliberate removal. Only a row that the disposal in this transaction marked may be deleted. The
            -- runtime role has no delete right on any history table, so it cannot reach this either.
            CREATE FUNCTION eisc_disposal_marked(p_table oid,p_row jsonb)
            RETURNS boolean LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF coalesce(current_setting('eisc.disposing',true),'')<>'on' OR to_regclass('pg_temp.eisc_dispose_row') IS NULL
                THEN RETURN false; END IF;
                RETURN EXISTS (SELECT 1 FROM pg_temp.eisc_dispose_row d
                    WHERE d.rel=p_table AND d.row_sha256=encode(sha256(convert_to(p_row::text,'UTF8')),'hex'));
            END $$;

            CREATE OR REPLACE FUNCTION eisc_reject_history_change()
            RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP='DELETE' AND TG_LEVEL='ROW' AND public.eisc_disposal_marked(TG_RELID,to_jsonb(OLD)) THEN RETURN OLD; END IF;
                RAISE EXCEPTION '% is append-only; insert a new version',TG_TABLE_NAME USING ERRCODE='55000';
            END $$;

            CREATE OR REPLACE FUNCTION reject_event_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP='DELETE' AND public.eisc_disposal_marked(TG_RELID,to_jsonb(OLD)) THEN RETURN OLD; END IF;
                RAISE EXCEPTION 'Events are append-only; insert a correction' USING ERRCODE='55000';
            END $$;

            -- Deletes every record of the case, and the records that depend on them, and returns the files to remove.
            -- Kept: the tables below, the audit history and every record of another case (which stops the disposal).
            CREATE FUNCTION eisc_disposal_remove(p_agency text,p_case text,p_disposal text,OUT files jsonb,OUT removed integer)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE kept text[]:=ARRAY['case','person','agency','user_account','assignment','audit_event','audit_export_receipt',
                    'legal_hold','legal_hold_release','destruction_request','disposal_approval','disposal_record','disposal_removed_row',
                    'emergency_access_grant','browser_mutation_pending','database_profile'];
                r record; k record; v_join text; v_added bigint; v_total bigint; v_rounds int:=0; v_child text; v_left bigint;
                v_progress boolean; v_key text;
            BEGIN
                CREATE TEMP TABLE IF NOT EXISTS eisc_dispose_row(rel oid NOT NULL,row_sha256 text NOT NULL,PRIMARY KEY(rel,row_sha256))
                    ON COMMIT DROP;
                DELETE FROM pg_temp.eisc_dispose_row;
                SELECT c.child_id INTO v_child FROM public."case" c WHERE c.agency_id=p_agency AND c.id=p_case;

                -- Every record of the case.
                FOR r IN SELECT c.oid,c.relname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE n.nspname='public' AND c.relkind='r' AND c.relname <> ALL(kept)
                      AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attname='case_id' AND NOT a.attisdropped)
                LOOP
                    EXECUTE format('INSERT INTO pg_temp.eisc_dispose_row SELECT %s,encode(sha256(convert_to(to_jsonb(t)::text,''UTF8'')),''hex'')
                        FROM public.%I t WHERE t.agency_id=$1 AND t.case_id=$2 ON CONFLICT DO NOTHING',r.oid,r.relname) USING p_agency,p_case;
                END LOOP;

                -- The records that depend on them, and the child's own records when the child has no other case.
                LOOP
                    v_rounds:=v_rounds+1;
                    IF v_rounds>60 THEN RAISE EXCEPTION 'disposal_shared_records' USING ERRCODE='23514'; END IF;
                    v_total:=0;
                    FOR k IN SELECT s.oid AS src,s.relname AS src_name,d.oid AS dst,d.relname AS dst_name,
                            EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=s.oid AND a.attname='case_id' AND NOT a.attisdropped) AS has_case,
                            (SELECT string_agg(format('s.%I=d.%I',sa.attname,da.attname),' AND ' ORDER BY i)
                             FROM unnest(f.conkey,f.confkey) WITH ORDINALITY u(sk,dk,i)
                             JOIN pg_attribute sa ON sa.attrelid=s.oid AND sa.attnum=u.sk
                             JOIN pg_attribute da ON da.attrelid=d.oid AND da.attnum=u.dk) AS cond
                        FROM pg_constraint f JOIN pg_class s ON s.oid=f.conrelid JOIN pg_class d ON d.oid=f.confrelid
                        JOIN pg_namespace n ON n.oid=s.relnamespace
                        WHERE f.contype='f' AND n.nspname='public'
                          AND (EXISTS (SELECT 1 FROM pg_temp.eisc_dispose_row x WHERE x.rel=d.oid) OR d.relname='person')
                    LOOP
                        v_join:=CASE WHEN k.dst_name='person'
                            THEN format('d.agency_id=%L AND d.id=%L AND NOT EXISTS (SELECT 1 FROM public."case" o WHERE o.agency_id=d.agency_id
                                AND o.child_id=d.id AND o.id<>%L)',p_agency,v_child,p_case)
                            ELSE format('encode(sha256(convert_to(to_jsonb(d)::text,''UTF8'')),''hex'') IN
                                (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel=%s)',k.dst) END;
                        -- A record of another case, or one EISC keeps, that uses a record being deleted stops the disposal.
                        IF k.src_name=ANY(kept) OR k.has_case THEN
                            EXECUTE format('SELECT EXISTS (SELECT 1 FROM public.%I s JOIN public.%I d ON %s WHERE %s AND %s)',
                                k.src_name,k.dst_name,k.cond,v_join,
                                CASE WHEN k.src_name=ANY(kept) THEN 'true' ELSE format('s.case_id IS DISTINCT FROM %L',p_case) END)
                                INTO v_progress;
                            IF v_progress AND NOT (k.dst_name='person' AND k.src_name=ANY(kept)) THEN
                                RAISE EXCEPTION 'disposal_shared_records' USING ERRCODE='23514';
                            END IF;
                            CONTINUE;
                        END IF;
                        EXECUTE format('INSERT INTO pg_temp.eisc_dispose_row SELECT %s,encode(sha256(convert_to(to_jsonb(s)::text,''UTF8'')),''hex'')
                            FROM public.%I s JOIN public.%I d ON %s WHERE %s ON CONFLICT DO NOTHING',k.src,k.src_name,k.dst_name,k.cond,v_join);
                        GET DIAGNOSTICS v_added=ROW_COUNT;
                        v_total:=v_total+v_added;
                    END LOOP;
                    EXIT WHEN v_total=0;
                END LOOP;

                -- The document rows only these records used. A file is removed only when no document row that stays has it.
                FOR k IN SELECT s.oid AS src,s.relname AS src_name,
                        (SELECT string_agg(format('s.%I=b.%I',sa.attname,da.attname),' AND ' ORDER BY i)
                         FROM unnest(f.conkey,f.confkey) WITH ORDINALITY u(sk,dk,i)
                         JOIN pg_attribute sa ON sa.attrelid=s.oid AND sa.attnum=u.sk
                         JOIN pg_attribute da ON da.attrelid=f.confrelid AND da.attnum=u.dk) AS cond
                    FROM pg_constraint f JOIN pg_class s ON s.oid=f.conrelid
                    WHERE f.contype='f' AND f.confrelid='public.blob'::regclass
                LOOP
                    EXECUTE format('INSERT INTO pg_temp.eisc_dispose_row SELECT ''public.blob''::regclass,
                            encode(sha256(convert_to(to_jsonb(b)::text,''UTF8'')),''hex'')
                        FROM public.%I s JOIN public.blob b ON %s
                        WHERE encode(sha256(convert_to(to_jsonb(s)::text,''UTF8'')),''hex'') IN
                            (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel=%s)
                        ON CONFLICT DO NOTHING',k.src_name,k.cond,k.src);
                END LOOP;
                FOR k IN SELECT s.relname AS src_name,
                        (SELECT string_agg(format('s.%I=b.%I',sa.attname,da.attname),' AND ' ORDER BY i)
                         FROM unnest(f.conkey,f.confkey) WITH ORDINALITY u(sk,dk,i)
                         JOIN pg_attribute sa ON sa.attrelid=s.oid AND sa.attnum=u.sk
                         JOIN pg_attribute da ON da.attrelid=f.confrelid AND da.attnum=u.dk) AS cond, s.oid AS src
                    FROM pg_constraint f JOIN pg_class s ON s.oid=f.conrelid
                    WHERE f.contype='f' AND f.confrelid='public.blob'::regclass
                LOOP
                    -- A document row that a record outside the disposal still uses stays.
                    EXECUTE format('DELETE FROM pg_temp.eisc_dispose_row x WHERE x.rel=''public.blob''::regclass AND x.row_sha256 IN
                        (SELECT encode(sha256(convert_to(to_jsonb(b)::text,''UTF8'')),''hex'') FROM public.%I s JOIN public.blob b ON %s
                         WHERE encode(sha256(convert_to(to_jsonb(s)::text,''UTF8'')),''hex'') NOT IN
                            (SELECT y.row_sha256 FROM pg_temp.eisc_dispose_row y WHERE y.rel=%s))',k.src_name,k.cond,k.src);
                END LOOP;
                SELECT coalesce(jsonb_agg(DISTINCT jsonb_build_object('bucket',f.bucket,'sha256',f.sha256)),'[]'::jsonb) INTO files
                FROM (SELECT b.bucket,b.hash AS sha256 FROM public.blob b
                        WHERE b.agency_id=p_agency AND encode(sha256(convert_to(to_jsonb(b)::text,'UTF8')),'hex') IN
                            (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel='public.blob'::regclass)
                      UNION
                      -- The case's reviewer exports. Their receipts stay, with the hashes.
                      SELECT 'exports',h FROM public.audit_export_receipt e
                        CROSS JOIN LATERAL (SELECT e.jsonl_blob_sha256 UNION SELECT e.manifest_blob_sha256
                            UNION SELECT p->>'sha256' FROM jsonb_array_elements(CASE jsonb_typeof(to_jsonb(e)->'packet_files')
                                WHEN 'array' THEN to_jsonb(e)->'packet_files' ELSE '[]' END) p WHERE p->>'bucket'='exports') z(h)
                        WHERE e.agency_id=p_agency AND e.case_id=p_case AND h IS NOT NULL) f
                WHERE NOT EXISTS (SELECT 1 FROM public.blob o WHERE o.bucket=f.bucket AND o.hash=f.sha256
                        AND encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') NOT IN
                            (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel='public.blob'::regclass))
                  AND NOT EXISTS (SELECT 1 FROM public.audit_export_receipt o WHERE o.case_id IS DISTINCT FROM p_case
                        AND (o.jsonl_blob_sha256=f.sha256 OR o.manifest_blob_sha256=f.sha256));

                -- Keep the key and the hash of every record, then delete. A table waits while another still points at it.
                FOR r IN SELECT DISTINCT x.rel,c.relname FROM pg_temp.eisc_dispose_row x JOIN pg_class c ON c.oid=x.rel LOOP
                    SELECT coalesce(string_agg(format('%L,t.%I',a.attname,a.attname),',' ORDER BY u.i),'''row'',t.ctid::text') INTO v_key
                    FROM pg_index ix CROSS JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY u(n,i)
                    JOIN pg_attribute a ON a.attrelid=ix.indrelid AND a.attnum=u.n
                    WHERE ix.indrelid=r.rel AND ix.indisprimary;
                    EXECUTE format('INSERT INTO public.disposal_removed_row SELECT $1,$2,%L,jsonb_build_object(%s),
                            encode(sha256(convert_to(to_jsonb(t)::text,''UTF8'')),''hex'')
                        FROM public.%I t WHERE encode(sha256(convert_to(to_jsonb(t)::text,''UTF8'')),''hex'') IN
                            (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel=%s) ON CONFLICT DO NOTHING',
                        r.relname,v_key,r.relname,r.rel) USING p_agency,p_disposal;
                END LOOP;
                SELECT count(*) INTO removed FROM pg_temp.eisc_dispose_row;

                PERFORM set_config('eisc.disposing','on',true);
                v_rounds:=0;
                LOOP
                    SELECT count(*) INTO v_left FROM pg_temp.eisc_dispose_row;
                    EXIT WHEN v_left=0;
                    v_rounds:=v_rounds+1;
                    IF v_rounds>60 THEN RAISE EXCEPTION 'disposal_shared_records' USING ERRCODE='23514'; END IF;
                    v_progress:=false;
                    FOR r IN SELECT DISTINCT x.rel,c.relname FROM pg_temp.eisc_dispose_row x JOIN pg_class c ON c.oid=x.rel LOOP
                        BEGIN
                            EXECUTE format('DELETE FROM public.%I t WHERE encode(sha256(convert_to(to_jsonb(t)::text,''UTF8'')),''hex'') IN
                                (SELECT x.row_sha256 FROM pg_temp.eisc_dispose_row x WHERE x.rel=%s)',r.relname,r.rel);
                            DELETE FROM pg_temp.eisc_dispose_row x WHERE x.rel=r.rel;
                            v_progress:=true;
                        EXCEPTION WHEN foreign_key_violation THEN NULL;
                        END;
                    END LOOP;
                    IF NOT v_progress THEN RAISE EXCEPTION 'disposal_shared_records' USING ERRCODE='23514'; END IF;
                END LOOP;
                PERFORM set_config('eisc.disposing','off',true);

                -- The case row stays, without the child's identifying details.
                UPDATE public."case" c SET ei_number=NULL WHERE c.agency_id=p_agency AND c.id=p_case;
                UPDATE public.person p SET display_name=NULL,birth_date=NULL
                WHERE p.agency_id=p_agency AND p.id=v_child
                  AND NOT EXISTS (SELECT 1 FROM public."case" o WHERE o.agency_id=p.agency_id AND o.child_id=p.id AND o.id<>p_case);
            END $$;

            -- After a disposal nothing more is done with the case.
            ALTER FUNCTION eisc_disposal_gate(text,text,date) RENAME TO eisc_disposal_base_gate;
            CREATE FUNCTION eisc_disposal_gate(p_agency text,p_case text,p_today date,
                OUT blocked_by text,OUT case_keep_until date,OUT billing_keep_until date)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN EXISTS (SELECT 1 FROM public.disposal_record d WHERE d.agency_id=p_agency AND d.case_id=p_case)
                        THEN 'disposed' ELSE g.blocked_by END,g.case_keep_until,g.billing_keep_until
                FROM public.eisc_disposal_base_gate(p_agency,p_case,p_today) g;
            $$;

            CREATE FUNCTION eisc_disposal_item(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT jsonb_build_object('id',d.id,'approvalId',d.approval_id,'reason',d.reason,'files',jsonb_array_length(d.files),
                    'removedRows',d.removed_rows,'carriedOutBy',d.carried_out_by,'at',d.created_at)
                FROM public.disposal_record d WHERE d.agency_id=p_agency AND d.case_id=p_case;
            $$;

            ALTER FUNCTION eisc_records_view(text,text,text) RENAME TO eisc_records_requests_view;
            CREATE FUNCTION eisc_records_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_set(v,'{disposal,record}',coalesce(public.eisc_disposal_item(p_agency,p_case),'null'::jsonb))
                FROM public.eisc_records_requests_view(p_agency,p_actor,p_case) v;
            $$;

            ALTER FUNCTION eisc_disposal_list_view(text) RENAME TO eisc_disposal_approvals_view;
            CREATE FUNCTION eisc_disposal_list_view(p_agency text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_set(v,'{cases}',coalesce((SELECT jsonb_agg(c||jsonb_build_object('record',
                        public.eisc_disposal_item(p_agency,c->>'caseId')) ORDER BY o) FROM jsonb_array_elements(v->'cases') WITH ORDINALITY x(c,o)),
                    '[]'::jsonb))
                FROM public.eisc_disposal_approvals_view(p_agency) v;
            $$;

            -- The cases a disposal register lists whose disposal this database does not hold, such as after a restore of
            -- an older backup. The register gives case ids and disposal ids only.
            CREATE FUNCTION eisc_disposal_outstanding(p_agency text,p_register jsonb)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce(jsonb_agg(DISTINCT jsonb_build_object('caseId',e->>'caseId','disposalId',e->>'id','at',e->>'at')),'[]'::jsonb)
                FROM jsonb_array_elements(CASE jsonb_typeof(p_register) WHEN 'array' THEN p_register ELSE '[]' END) e
                WHERE e->>'agencyId'=p_agency
                  AND NOT EXISTS (SELECT 1 FROM public.disposal_record d WHERE d.agency_id=p_agency AND d.case_id=e->>'caseId');
            $$;

            CREATE OR REPLACE FUNCTION eisc_disposal_list(p_actor text,p_register jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin']);
                RETURN public.eisc_disposal_list_view(a)||jsonb_build_object('outstanding',public.eisc_disposal_outstanding(a,p_register));
            END $$;

            -- The supervisor carries out an approved disposal. The approver may not. Returns the records page with the
            -- files to remove; the same request again returns them again, so a failed removal can be repeated.
            CREATE FUNCTION eisc_disposal_carry_out(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; g record; ap public.disposal_approval%ROWTYPE;
                d public.disposal_record%ROWTYPE; v_id text:=p_body->>'id'; v_reason text:=btrim(coalesce(p_body->>'reason',''));
                x record;
            BEGIN
                SELECT * INTO me FROM public.eisc_inspection_access(a,p_actor,p_case);
                IF me.acting_as<>'supervisor' THEN RAISE EXCEPTION 'Supervisor with the audit export required' USING ERRCODE='42501'; END IF;
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object'
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['id','approvalId','reason']))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR length(v_reason) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid disposal' USING ERRCODE='22023'; END IF;
                SELECT * INTO d FROM public.disposal_record z WHERE z.agency_id=a AND z.id=v_id;
                IF FOUND THEN
                    IF (d.case_id,d.approval_id,d.reason,d.carried_out_by) IS DISTINCT FROM (p_case,p_body->>'approvalId',v_reason,p_actor)
                    THEN RAISE EXCEPTION 'disposal_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_records_view(a,p_actor,p_case)||jsonb_build_object('carriedOut',jsonb_build_object('id',d.id,
                        'agencyId',a,'caseId',d.case_id,'at',d.created_at,'files',d.files));
                END IF;
                PERFORM 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case FOR UPDATE;
                SELECT * INTO ap FROM public.disposal_approval z WHERE z.agency_id=a AND z.case_id=p_case AND z.id=p_body->>'approvalId';
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid disposal' USING ERRCODE='22023'; END IF;
                IF ap.approved_by=p_actor THEN RAISE EXCEPTION 'disposal_same_person' USING ERRCODE='23514'; END IF;
                SELECT * INTO g FROM public.eisc_disposal_gate(a,p_case,me.today);
                IF g.blocked_by IS DISTINCT FROM 'approved' THEN RAISE EXCEPTION 'disposal_%',g.blocked_by USING ERRCODE='23514'; END IF;

                SELECT * INTO x FROM public.eisc_disposal_remove(a,p_case,v_id);
                INSERT INTO public.disposal_record VALUES (a,v_id,p_case,ap.id,v_reason,x.files,x.removed,p_actor,clock_timestamp())
                RETURNING * INTO d;
                PERFORM public.eisc_document_audit(a,p_actor,'disposal_carried_out','case',p_case,
                    to_jsonb(d)-'files'||jsonb_build_object('files',jsonb_array_length(d.files)));
                RETURN public.eisc_records_view(a,p_actor,p_case)||jsonb_build_object('carriedOut',jsonb_build_object('id',d.id,
                    'agencyId',a,'caseId',d.case_id,'at',d.created_at,'files',d.files));
            END $$;

            -- The reviewer export of a disposed case holds the disposal and what was deleted.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'disposal_record',x.id,to_jsonb(x) FROM public.disposal_record x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'disposal_removed_row',r.disposal_id||':'||r.table_name||':'||r.row_key::text,to_jsonb(r)
                    FROM public.disposal_removed_row r JOIN public.disposal_record x ON x.agency_id=r.agency_id AND x.id=r.disposal_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DROP FUNCTION eisc_disposal_list(text);
            REVOKE ALL ON FUNCTION eisc_disposal_marked(oid,jsonb),eisc_disposal_remove(text,text,text),eisc_disposal_base_gate(text,text,date),
                eisc_disposal_gate(text,text,date),eisc_disposal_item(text,text),eisc_records_requests_view(text,text,text),
                eisc_records_view(text,text,text),eisc_disposal_approvals_view(text),eisc_disposal_list_view(text),
                eisc_disposal_outstanding(text,jsonb),eisc_disposal_list(text,jsonb),eisc_disposal_carry_out(text,text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
