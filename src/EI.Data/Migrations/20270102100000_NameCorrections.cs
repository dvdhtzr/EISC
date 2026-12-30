using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the coordinator propose a corrected name of the child, and an independent supervisor
// approve it. Approval changes the one person record and opens the change form for the city.
[DbContext(typeof(EiscDbContext))]
[Migration("20270102100000_NameCorrections")]
public sealed class NameCorrections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE child_name_correction(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                child_id text NOT NULL,
                old_name text,
                new_name text NOT NULL CHECK (length(new_name) BETWEEN 2 AND 200),
                upload_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
                proposed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,child_id) REFERENCES person(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,proposed_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX child_name_correction_child ON child_name_correction(agency_id,child_id);
            CREATE TABLE child_name_correction_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                correction_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','rejected')),
                finding text NOT NULL CHECK (length(finding) BETWEEN 10 AND 500),
                -- The change form that tells the city about the new name.
                form_id text CHECK ((form_id IS NOT NULL)=(decision='approved')),
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,correction_id),
                FOREIGN KEY(agency_id,case_id,correction_id) REFERENCES child_name_correction(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,form_id) REFERENCES document_request(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['child_name_correction','child_name_correction_review'] LOOP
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

            CREATE FUNCTION eisc_family_former_names(p_agency text,p_child text)
            RETURNS SETOF text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT btrim(n.old_name) FROM public.child_name_correction n JOIN public.child_name_correction_review r
                    ON r.agency_id=n.agency_id AND r.correction_id=n.id AND r.decision='approved'
                WHERE n.agency_id=p_agency AND n.child_id=p_child AND n.old_name IS NOT NULL;
            $$;

            CREATE FUNCTION eisc_family_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'birthDate',child.birth_date,'eiNumber',c.ei_number,
                    'isOpen',me.is_open,'canPropose',me.is_open AND c.assigned_coordinator_id=p_actor,
                    'documents',CASE WHEN c.assigned_coordinator_id=p_actor THEN
                        (SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.eisc_document_latest(p_agency,p_case) latest
                            ON latest.upload_id=d.id AND latest.decision='verified'
                        WHERE d.agency_id=c.agency_id AND d.case_id=c.id) ELSE '[]'::jsonb END,
                    'corrections',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',n.id,'oldName',n.old_name,'newName',n.new_name,
                            'reason',n.reason,'proposedBy',n.proposed_by,'proposedAt',n.created_at,'status',coalesce(r.decision,'pending'),
                            'document',jsonb_build_object('id',d.id,'label',d.label,'mediaType',b.content_type,
                                'openedByMe',EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=d.agency_id
                                    AND o.upload_id=d.id AND o.opened_by=p_actor)),
                            'canReview',r.id IS NULL AND me.is_open AND me.independent AND proposer.person_id<>me.person,
                            'review',CASE WHEN r.id IS NOT NULL THEN jsonb_build_object('finding',r.finding,'by',r.reviewed_by,'at',r.created_at) END,
                            'form',CASE WHEN q.id IS NOT NULL THEN jsonb_build_object('id',q.id,'status',public.eisc_document_request_status(q)) END)
                            ORDER BY n.created_at DESC,n.id),'[]'::jsonb)
                        FROM public.child_name_correction n
                        JOIN public.case_document_upload d ON d.agency_id=n.agency_id AND d.id=n.upload_id
                        JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        JOIN public.user_account proposer ON proposer.agency_id=n.agency_id AND proposer.id=n.proposed_by
                        LEFT JOIN public.child_name_correction_review r ON r.agency_id=n.agency_id AND r.correction_id=n.id
                        LEFT JOIN public.document_request q ON q.agency_id=r.agency_id AND q.id=r.form_id
                        WHERE n.agency_id=c.agency_id AND n.case_id=c.id))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN LATERAL public.eisc_document_access(p_agency,p_actor,p_case) me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_family_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_document_access(a,p_actor,p_case);
                RETURN public.eisc_family_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_family_name_propose(p_actor text,p_case text,p_id text,p_name text,p_upload text,p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; child record; n public.child_name_correction%ROWTYPE;
                v_name text:=btrim(regexp_replace(p_name,'\s+',' ','g')); v_reason text:=btrim(p_reason);
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT p.id,p.display_name INTO child FROM public."case" c JOIN public.person p ON p.agency_id=c.agency_id AND p.id=c.child_id
                    WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND THEN RAISE EXCEPTION 'Coordinator of the case required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(length(v_name),0) NOT BETWEEN 2 AND 200
                    OR coalesce(length(v_reason),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid name' USING ERRCODE='22023'; END IF;
                SELECT * INTO n FROM public.child_name_correction x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (n.case_id,n.new_name,n.upload_id,n.reason,n.proposed_by) IS DISTINCT FROM (p_case,v_name,p_upload,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'name_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_family_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF v_name=child.display_name THEN RAISE EXCEPTION 'The name is the same' USING ERRCODE='22023'; END IF;
                IF EXISTS (SELECT 1 FROM public.child_name_correction x WHERE x.agency_id=a AND x.child_id=child.id AND NOT EXISTS (
                    SELECT 1 FROM public.child_name_correction_review r WHERE r.agency_id=a AND r.correction_id=x.id))
                THEN RAISE EXCEPTION 'name_pending' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l WHERE l.upload_id=p_upload AND l.decision='verified')
                THEN RAISE EXCEPTION 'name_document_unverified' USING ERRCODE='23514'; END IF;
                INSERT INTO public.child_name_correction(agency_id,id,case_id,child_id,old_name,new_name,upload_id,reason,proposed_by,created_at)
                VALUES(a,p_id,p_case,child.id,child.display_name,v_name,p_upload,v_reason,p_actor,clock_timestamp()) RETURNING * INTO n;
                PERFORM public.eisc_document_audit(a,p_actor,'name_proposed','child_name_correction',p_id,to_jsonb(n));
                RETURN public.eisc_family_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_family_name_decide(p_actor text,p_case text,p_correction text,p_id text,p_decision text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; n public.child_name_correction%ROWTYPE;
                r public.child_name_correction_review%ROWTYPE; q public.document_request%ROWTYPE; child public.person%ROWTYPE;
                v_finding text:=btrim(p_finding); v_form text; v_number text;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT * INTO n FROM public.child_name_correction x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_correction;
                IF NOT FOUND OR NOT me.independent OR me.person=(SELECT u.person_id FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=n.proposed_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('approved','rejected')
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid name decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO r FROM public.child_name_correction_review x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.correction_id,r.decision,r.finding,r.reviewed_by) IS DISTINCT FROM (p_correction,p_decision,v_finding,p_actor)
                    THEN RAISE EXCEPTION 'name_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_family_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.child_name_correction_review x WHERE x.agency_id=a AND x.correction_id=p_correction)
                THEN RAISE EXCEPTION 'name_decided' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=a AND o.upload_id=n.upload_id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;

                IF p_decision='approved' THEN
                    IF NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(a,p_case) l WHERE l.upload_id=n.upload_id AND l.decision='verified')
                    THEN RAISE EXCEPTION 'name_document_unverified' USING ERRCODE='23514'; END IF;
                    SELECT p.* INTO STRICT child FROM public.person p WHERE p.agency_id=a AND p.id=n.child_id FOR UPDATE;
                    IF child.display_name IS DISTINCT FROM n.old_name THEN RAISE EXCEPTION 'name_changed' USING ERRCODE='23514'; END IF;
                    -- Two children with one name and birth date must have different known EI numbers.
                    SELECT upper(btrim(c.ei_number)) INTO v_number FROM public."case" c WHERE c.agency_id=a AND c.id=p_case;
                    IF EXISTS (SELECT 1 FROM public.person p WHERE p.agency_id=a AND p.kind='child' AND p.id<>child.id
                        AND p.birth_date=child.birth_date AND lower(btrim(p.display_name))=lower(n.new_name)
                        AND NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.child_id=p.id
                            AND upper(btrim(c.ei_number))<>v_number))
                    THEN RAISE EXCEPTION 'name_of_another_child' USING ERRCODE='23514'; END IF;
                    UPDATE public.person p SET display_name=n.new_name WHERE p.agency_id=a AND p.id=child.id;
                    v_form:=p_id;
                    INSERT INTO public.document_request(agency_id,id,case_id,kind,label,recipient,requested_on,requested_by,created_at)
                    VALUES(a,v_form,p_case,'change_form','Change form for the corrected name','City Early Intervention office',
                        me.today,p_actor,clock_timestamp()) RETURNING * INTO q;
                    PERFORM public.eisc_document_audit(a,p_actor,'document_requested','document_request',v_form,to_jsonb(q));
                END IF;
                INSERT INTO public.child_name_correction_review(agency_id,id,case_id,correction_id,decision,finding,form_id,reviewed_by,created_at)
                VALUES(a,p_id,p_case,p_correction,p_decision,v_finding,v_form,p_actor,clock_timestamp()) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'name_'||p_decision,'child_name_correction',p_correction,to_jsonb(r));
                RETURN public.eisc_family_view(a,p_actor,p_case);
            END $$;

            -- Referrals compare with former names too, and show the current name of an admitted child.
            -- The supervisor's list counts proposals.
            DO $$
            DECLARE x record; v_old text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('eisc_referral_entry_matches(referral_entry)',
                     'p.birth_date=e.birth_date AND lower(btrim(p.display_name))=lower(e.child_name)',
                     'p.birth_date=e.birth_date AND (lower(btrim(p.display_name))=lower(e.child_name) OR EXISTS (SELECT 1 FROM public.eisc_family_former_names(p.agency_id,p.id) f(name) WHERE lower(f.name)=lower(e.child_name)))'),
                    ('eisc_referral_entry_decide(text,text,text,text,text,text,text,text[],text)',
                     'AND m.id=ANY(v_different) AND m.ei_number IS NOT NULL',
                     'AND m.id=ANY(v_different) AND m.ei_number IS NOT NULL AND lower(btrim(m.child_name))=lower(e.child_name)'),
                    ('eisc_referral_entry_view(text,text)',
                     '''childName'',e.child_name,',
                     '''childName'',CASE WHEN s.status=''admitted'' THEN (SELECT p.display_name FROM public.person p WHERE p.agency_id=p_agency AND p.id=v.child_id) ELSE e.child_name END,'),
                    ('eisc_document_cases(text)',
                     '''documents'',(SELECT count(*)',
                     '''names'',(SELECT count(*) FROM public.child_name_correction n WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND c.status=''open'' AND NOT EXISTS (SELECT 1 FROM public.child_name_correction_review r WHERE r.agency_id=n.agency_id AND r.correction_id=n.id)),''documents'',(SELECT count(*)')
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
                UNION ALL SELECT 'name_correction',x.id,to_jsonb(x) FROM public.child_name_correction x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'name_correction_review',x.id,to_jsonb(x) FROM public.child_name_correction_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND p.proname LIKE 'eisc\_family\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
