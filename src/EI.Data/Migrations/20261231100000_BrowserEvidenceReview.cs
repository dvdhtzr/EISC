using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets a signed-in supervisor verify stage, intake and signing evidence from a
// document of the case. The offline commands keep working, under the same rules.
[DbContext(typeof(EiscDbContext))]
[Migration("20261231100000_BrowserEvidenceReview")]
public sealed class BrowserEvidenceReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Which filed document a decision in the browser was based on. The decision itself
            -- is in the review table of its area, under the same ID.
            CREATE TABLE browser_evidence_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                area text NOT NULL CHECK (area IN ('stage','intake','reconciliation','signing')),
                subject text NOT NULL,
                detail text,
                upload_id text NOT NULL,
                reviewed_by text NOT NULL,
                request_hash text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE browser_evidence_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE browser_evidence_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON browser_evidence_review USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON browser_evidence_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON browser_evidence_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON browser_evidence_review FROM PUBLIC;

            -- The two ways in. Everything after the identity is shared.
            CREATE FUNCTION eisc_evidence_operator_identity()
            RETURNS public.mde_packet_principal LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_runtime','MEMBER')
                THEN RAISE EXCEPTION 'Independent operator required' USING ERRCODE='42501'; END IF;
                SELECT * INTO m FROM public.mde_packet_principal WHERE login_name=session_user AND revoked_at IS NULL;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active operator binding required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',m.agency_id,true);
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||m.agency_id,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||m.agency_id,0));
                PERFORM 1 FROM public.mde_packet_principal b WHERE b.login_name=session_user AND b.agency_id=m.agency_id
                    AND b.actor_id=m.actor_id AND b.revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Operator binding invalidated' USING ERRCODE='42501'; END IF;
                RETURN m;
            END $$;
            CREATE FUNCTION eisc_evidence_browser_identity(p_actor text)
            RETURNS public.mde_packet_principal LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT ROW(NULL,public.eisc_delegated_work_runtime_agency(),p_actor,NULL,NULL)::public.mde_packet_principal;
            $$;

            -- Moves the rules of each offline review into a function that is given the identity.
            -- They are taken from the current definitions, so no rule can differ between the two ways in.
            DO $$
            DECLARE f record; v_name text; v_shared text; v_old text; v_new text; edit text[]; edits text[][];
            BEGIN
                FOR f IN SELECT p.oid,p.proname::text AS name,pg_get_function_arguments(p.oid) AS args,
                        array_to_string(p.proargnames,',') AS passed,p.proname LIKE '%\_target' AS is_target
                    FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname IN (
                        'eisc_stage_evidence_target','eisc_intake_operator_target','eisc_intake_reconciliation_target','eisc_papone_signing_target',
                        'eisc_stage_evidence_decide','eisc_intake_review_decide','eisc_intake_reconciliation_decide','eisc_papone_signing_decide')
                    ORDER BY p.proname LIKE '%\_target' DESC,p.proname
                LOOP
                    v_shared:=CASE WHEN f.is_target THEN f.name ELSE replace(f.name,'_decide','_apply') END;
                    v_new:=pg_get_functiondef(f.oid);
                    edits:=ARRAY[ARRAY['FUNCTION public\.'||f.name||'\(','FUNCTION public.'||v_shared||'(m public.mde_packet_principal, ']]
                        || CASE WHEN f.is_target THEN ARRAY[
                            ARRAY['m public\.mde_packet_principal%ROWTYPE;',''],
                            ARRAY['IF NOT EXISTS \(\s*?SELECT 1 FROM pg_roles.*?''eisc:browser-auth:''\|\|m\.agency_id,0\)\);',''],
                            ARRAY['PERFORM 1 FROM public\.mde_packet_principal.*?Operator binding invalidated''\s+?USING ERRCODE=''42501'';\s*?END IF;','']]
                        ELSE ARRAY[
                            ARRAY[' SECURITY DEFINER\n',''],
                            ARRAY[' SET "eisc\.agency_id" TO ''''\n',''],
                            ARRAY['_target\(p_case,','_target(m,p_case,']] END;
                    FOREACH edit SLICE 1 IN ARRAY edits LOOP
                        v_old:=v_new;
                        v_new:=regexp_replace(v_old,edit[1],edit[2]);
                        IF v_new=v_old THEN RAISE EXCEPTION '% has an unexpected definition: %',f.name,edit[1]; END IF;
                    END LOOP;
                    IF v_new ~ 'session_user' THEN RAISE EXCEPTION '% still depends on its login',f.name; END IF;
                    EXECUTE v_new;
                    EXECUTE format('CREATE OR REPLACE FUNCTION public.%I(%s) RETURNS %s LANGUAGE sql %s SET search_path=pg_catalog,public,pg_temp
                        AS %L',f.name,f.args,pg_get_function_result(f.oid),
                        CASE WHEN f.is_target THEN '' ELSE 'SECURITY DEFINER SET "eisc.agency_id"=''''' END,
                        format('SELECT public.%I(public.eisc_evidence_operator_identity(),%s)',v_shared,f.passed));
                END LOOP;
            END $$;

            -- A signature that was verified in the browser has no offline login to check.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_papone_signing_projection(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,'AND (EXISTS \(SELECT 1 FROM public\.mde_packet_principal m.*?''eisc_runtime'',''MEMBER''\)\))',
                    'AND (\1 OR EXISTS (SELECT 1 FROM public.browser_evidence_review w WHERE w.agency_id=r.agency_id AND w.id=r.id AND w.area=''signing''))');
                IF v_new=v_old THEN RAISE EXCEPTION 'The signing projection has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            CREATE FUNCTION eisc_evidence_target(m public.mde_packet_principal,p_case text,p_area text,p_subject text,p_detail text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF p_area='stage' THEN RETURN public.eisc_stage_evidence_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='intake' THEN RETURN public.eisc_intake_operator_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='reconciliation' THEN RETURN public.eisc_intake_reconciliation_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='signing' AND p_detail IS NULL THEN RETURN public.eisc_papone_signing_target(m,p_case,p_subject); END IF;
                RAISE EXCEPTION 'Unknown evidence area' USING ERRCODE='22023';
            END $$;

            -- The refusals that a supervisor can do something about, as codes for the page.
            CREATE FUNCTION eisc_evidence_code(p_message text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE p_message
                    WHEN 'Current independent evidence target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Current independent intake target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Current independent reconciliation target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Independent current PAPONE note required' THEN 'evidence_unavailable'
                    WHEN 'Exact closure evidence validation failed' THEN 'evidence_unavailable'
                    WHEN 'Corrected milestone cannot support historical closure' THEN 'evidence_correction_ineligible'
                    WHEN 'Actual occurrence time required' THEN 'evidence_time'
                    WHEN 'Evidence already registered' THEN 'evidence_registered'
                    WHEN 'Review changed or already verified' THEN 'evidence_registered'
                    WHEN 'Rejected original requires new supporting evidence' THEN 'evidence_original_rejected'
                    WHEN 'Another signed health source is already verified' THEN 'evidence_health_source'
                    WHEN 'Original source requires review' THEN 'document_integrity_blocked'
                    WHEN 'Receipt must match exact note, author and actual signing time' THEN 'evidence_receipt_mismatch'
                    WHEN 'Receipt already bound to a different note' THEN 'evidence_receipt_used'
                    WHEN 'Approved signing route required' THEN 'evidence_signing_policy' END;
            $$;

            -- The person who decides: an assigned supervisor who does not coordinate the case.
            CREATE FUNCTION eisc_evidence_reviewer(p_agency text,p_actor text,p_case text)
            RETURNS text LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE me record;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(p_agency,p_actor,p_case);
                IF NOT me.independent THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                RETURN me.person;
            END $$;

            CREATE FUNCTION eisc_evidence_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                WITH RECURSIVE current_event AS (
                    SELECT e.* FROM public.event e WHERE e.agency_id=p_agency AND e.case_id=p_case
                      AND e.st_known_at<=clock_timestamp() AND e.bt_effective_at<=clock_timestamp()
                      AND NOT EXISTS (SELECT 1 FROM public.event s WHERE s.agency_id=e.agency_id AND s.case_id=e.case_id AND s.prev_event_id=e.id)
                ), corrected(task_id,task_kind,event_id) AS (
                    SELECT t.id,t.kind,r.event_id FROM public.task t JOIN public.task_close_receipt r ON r.agency_id=t.agency_id AND r.task_id=t.id
                    WHERE t.agency_id=p_agency AND t.case_id=p_case AND t.status='closed' AND r.stage_evidence_id IS NOT NULL
                      AND t.service_id IS NULL AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                    UNION
                    SELECT c.task_id,c.task_kind,s.id FROM corrected c JOIN public.event s
                        ON s.agency_id=p_agency AND s.case_id=p_case AND s.prev_event_id=c.event_id
                ), item(place,area,subject,detail,kind,about,occurred_at) AS (
                    SELECT k.place,'stage',k.kind,NULL::text,k.kind,NULL::text,NULL::timestamptz
                    FROM (VALUES (1,'signed_health_evidence'),(3,'written_opt_out'),(3,'verified_cpse_notification'),(3,'verified_ei_closure')) k(place,kind)
                    UNION ALL SELECT 2,'stage','verified_first_visit',s.id,'verified_first_visit',s.discipline,NULL FROM public.service s
                    WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.discipline<>'service_coordination' AND s.first_visit_on IS NULL
                    UNION ALL SELECT 0,'intake',t.id,e.id,t.kind,f.value->>'text',e.bt_effective_at FROM public.task t
                    JOIN current_event e ON e.author_id=t.owner_id
                    JOIN LATERAL (SELECT x.value FROM jsonb_array_elements(e.confirmed_facts) x WHERE x.value->>'id'='intake_'||t.kind LIMIT 1) f ON true
                    WHERE t.agency_id=p_agency AND t.case_id=p_case AND t.status='open' AND t.service_id IS NULL
                      AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                    UNION ALL SELECT 4,'reconciliation',c.task_id,e.id,c.task_kind,e.papone_json->'content'->>'purpose',e.bt_effective_at
                    FROM corrected c JOIN current_event e ON e.id=c.event_id
                    WHERE NOT EXISTS (SELECT 1 FROM public.task_close_receipt r WHERE r.agency_id=p_agency AND r.task_id=c.task_id AND r.event_id=e.id)
                    UNION ALL SELECT 5,'signing',e.id,NULL,'contact_note',e.papone_json->'content'->>'purpose',e.bt_effective_at
                    FROM current_event e JOIN public.user_account author ON author.agency_id=e.agency_id AND author.id=e.author_id
                    JOIN public.user_account me ON me.agency_id=e.agency_id AND me.id=p_actor AND me.person_id<>author.person_id
                    WHERE e.papone_json IS NOT NULL
                ), review(area,subject,detail,id,version,decision,finding,reviewer,at) AS (
                    SELECT 'stage',kind,service_id,id,version,decision,finding,reviewer_id,created_at FROM public.stage_evidence_review
                        WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'intake',task_id,event_id,id,version,decision,finding,reviewer_id,created_at FROM public.intake_milestone_review
                        WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'reconciliation',task_id,event_id,id,version,decision,finding,reviewer_id,created_at
                        FROM public.intake_milestone_reconciliation WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'signing',target_event_id,NULL,id,version,decision,finding,reviewer_id,created_at FROM public.papone_signing_review
                        WHERE agency_id=p_agency AND case_id=p_case
                )
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',c.status='open',
                    'items',(SELECT coalesce(jsonb_agg(jsonb_build_object('area',i.area,'subject',i.subject,'detail',i.detail,'kind',i.kind,
                            'about',i.about,'occurredAt',i.occurred_at,'status',coalesce(done.reviews->0->>'decision','waiting'),
                            'reviews',coalesce(done.reviews,'[]'::jsonb)) ORDER BY i.place,i.occurred_at DESC NULLS LAST,i.subject,i.detail),'[]'::jsonb)
                        FROM item i LEFT JOIN LATERAL (SELECT jsonb_agg(jsonb_build_object('id',r.id,'decision',r.decision,'finding',r.finding,
                                'by',r.reviewer,'at',r.at,'document',d.label) ORDER BY r.version DESC) AS reviews
                            FROM review r LEFT JOIN public.browser_evidence_review w ON w.agency_id=p_agency AND w.id=r.id
                            LEFT JOIN public.case_document_upload d ON d.agency_id=w.agency_id AND d.id=w.upload_id
                            WHERE (r.area,r.subject)=(i.area,i.subject) AND r.detail IS NOT DISTINCT FROM i.detail) done ON true
                        WHERE c.status='open'),
                    'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'label',d.label,'kind',coalesce(latest.kind,d.kind),
                            'status',coalesce(latest.decision,'waiting'),'state',public.eisc_document_state(d),
                            'mediaType',b.content_type,'openedByMe',EXISTS (SELECT 1 FROM public.document_opening o
                                WHERE o.agency_id=d.agency_id AND o.upload_id=d.id AND o.opened_by=p_actor),
                            'filedByMe',filer.person_id=me.person_id) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                        FROM public.case_document_upload d JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                        JOIN public.user_account filer ON filer.agency_id=d.agency_id AND filer.id=d.uploaded_by
                        JOIN public.user_account me ON me.agency_id=d.agency_id AND me.id=p_actor
                        LEFT JOIN public.eisc_document_latest(p_agency,p_case) latest ON latest.upload_id=d.id
                        WHERE d.agency_id=c.agency_id AND d.case_id=c.id),
                    'signingSystems',(SELECT coalesce(jsonb_agg(jsonb_build_object('policyId',p.id,'policyVersion',p.version,
                            'system',p.rule_json->>'system') ORDER BY p.rule_json->>'system',p.id),'[]'::jsonb)
                        FROM (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r JOIN public.agency g ON g.id=r.agency_id
                            WHERE r.agency_id=p_agency AND r.activity='papone_external_signing'
                              AND r.effective_from<=(clock_timestamp() AT TIME ZONE g.iana_tz)::date ORDER BY r.id,r.version DESC) p
                        WHERE p.rule_json @> '{"approved":true}'))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_evidence_list(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_evidence_reviewer(a,p_actor,p_case);
                RETURN public.eisc_evidence_view(a,p_actor,p_case);
            END $$;

            -- The facts that the document must support, and the version of them that a decision names.
            CREATE FUNCTION eisc_evidence_source(p_actor text,p_case text,p_area text,p_subject text,p_detail text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); v jsonb; v_code text;
            BEGIN
                PERFORM public.eisc_evidence_reviewer(m.agency_id,p_actor,p_case);
                v:=public.eisc_evidence_target(m,p_case,p_area,p_subject,p_detail);
                CASE p_area
                    WHEN 'stage' THEN PERFORM public.eisc_stage_evidence_audit(m.agency_id,p_actor,'read_stage_evidence_target',p_case,v->>'targetHash');
                    WHEN 'intake' THEN PERFORM public.eisc_intake_operator_audit(m.agency_id,p_actor,'read_intake_review_target',p_subject,v->>'targetHash');
                    WHEN 'reconciliation' THEN PERFORM public.eisc_intake_reconciliation_audit(m.agency_id,p_actor,
                        'read_intake_reconciliation_target',p_subject,v->>'targetHash');
                    ELSE PERFORM public.eisc_papone_signing_audit(m.agency_id,p_actor,'read_papone_signing_target',p_subject,v->>'targetHash');
                END CASE;
                RETURN v-'agency'-'actor';
            EXCEPTION WHEN insufficient_privilege THEN
                v_code:=public.eisc_evidence_code(SQLERRM);
                IF v_code IS NULL THEN RAISE; END IF;
                RAISE EXCEPTION '%',v_code USING ERRCODE='23514';
            END $$;

            CREATE FUNCTION eisc_evidence_decide(p_actor text,p_case text,p_area text,p_subject text,p_detail text,p_id text,
                p_target_hash text,p_expected integer,p_upload text,p_upload_state text,p_decision text,p_finding text,
                p_occurred timestamptz,p_ended timestamptz,p_note_hash text,p_signer text,p_signed timestamptz,p_receipt text,
                p_policy text,p_policy_version integer)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); a text:=m.agency_id;
                v_person text; v jsonb; v_digest text; v_code text; v_system text; v_media text; v_hash text; v_length bigint;
                d public.case_document_upload%ROWTYPE; r public.document_review%ROWTYPE; w public.browser_evidence_review%ROWTYPE;
            BEGIN
                v_person:=public.eisc_evidence_reviewer(a,p_actor,p_case);
                SELECT * INTO d FROM public.case_document_upload WHERE agency_id=a AND case_id=p_case AND id=p_upload;
                IF NOT FOUND OR v_person=(SELECT u.person_id FROM public.user_account u WHERE u.agency_id=a AND u.id=d.uploaded_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF p_area='signing' AND v_person=(SELECT u.person_id FROM public.user_account u JOIN public.event e
                    ON e.agency_id=u.agency_id AND e.author_id=u.id WHERE e.agency_id=a AND e.case_id=p_case AND e.id=p_subject)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;

                v_digest:=encode(sha256(convert_to(jsonb_build_array(p_case,p_area,p_subject,p_detail,p_target_hash,p_expected,p_upload,
                    p_decision,btrim(p_finding),p_occurred,p_ended,p_note_hash,p_signer,p_signed,p_receipt,p_policy,p_policy_version)::text,'UTF8')),'hex');
                SELECT * INTO w FROM public.browser_evidence_review WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF (w.reviewed_by,w.request_hash) IS DISTINCT FROM (p_actor,v_digest)
                    THEN RAISE EXCEPTION 'document_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_evidence_view(a,p_actor,p_case);
                END IF;

                v:=public.eisc_evidence_target(m,p_case,p_area,p_subject,p_detail);
                IF p_target_hash IS DISTINCT FROM v->>'targetHash' OR p_expected IS DISTINCT FROM (v->>'reviewVersion')::integer
                THEN RAISE EXCEPTION 'evidence_changed' USING ERRCODE='23514'; END IF;
                IF p_upload_state IS DISTINCT FROM public.eisc_document_state(d)
                THEN RAISE EXCEPTION 'document_changed' USING ERRCODE='23514'; END IF;
                -- An original never changes, so one opening by this account is enough.
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=a AND o.upload_id=p_upload AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;
                IF p_decision='verified' THEN
                    SELECT * INTO r FROM public.eisc_document_latest(a,p_case) x WHERE x.upload_id=p_upload;
                    IF r.decision IS DISTINCT FROM 'verified'
                    THEN RAISE EXCEPTION 'evidence_document_unverified' USING ERRCODE='23514'; END IF;
                    IF p_subject='signed_health_evidence' AND r.kind<>'health_form'
                    THEN RAISE EXCEPTION 'evidence_document_kind' USING ERRCODE='23514'; END IF;
                END IF;
                IF (p_area<>'stage' AND (p_occurred IS NOT NULL OR p_ended IS NOT NULL))
                    OR (p_area<>'signing' AND num_nonnulls(p_note_hash,p_signer,p_signed,p_receipt,p_policy,p_policy_version)>0)
                THEN RAISE EXCEPTION 'Invalid evidence decision' USING ERRCODE='22023'; END IF;

                SELECT b.hash,b.length_bytes,b.content_type INTO STRICT v_hash,v_length,v_media
                    FROM public.blob b WHERE b.agency_id=a AND b.id=d.blob_id;
                CASE p_area
                    WHEN 'stage' THEN PERFORM public.eisc_stage_evidence_apply(m,p_case,p_subject,p_detail,p_id,p_expected,p_target_hash,
                        v_hash,v_length,v_media,p_decision,p_finding,p_occurred,p_ended);
                    WHEN 'intake' THEN PERFORM public.eisc_intake_review_apply(m,p_case,p_subject,p_detail,p_id,p_expected,p_target_hash,
                        v_hash,v_length,v_media,p_decision,p_finding);
                    WHEN 'reconciliation' THEN PERFORM public.eisc_intake_reconciliation_apply(m,p_case,p_subject,p_detail,p_id,p_expected,
                        p_target_hash,v_hash,v_length,v_media,p_decision,p_finding);
                    ELSE
                        -- The approved policy names the system, so nobody types it.
                        SELECT p.rule_json->>'system' INTO v_system FROM public.policy_rule p WHERE p.agency_id=a AND p.id=p_policy
                            AND p.version=p_policy_version AND p.activity='papone_external_signing';
                        IF p_decision='verified' AND v_system IS NULL
                        THEN RAISE EXCEPTION 'evidence_signing_policy' USING ERRCODE='23514'; END IF;
                        PERFORM public.eisc_papone_signing_apply(m,p_case,p_subject,p_id,p_expected,p_target_hash,v_hash,v_length,v_media,
                            p_decision,p_finding,p_note_hash,p_signer,p_signed,v_system,p_receipt,p_policy,p_policy_version);
                END CASE;
                INSERT INTO public.browser_evidence_review(agency_id,id,case_id,area,subject,detail,upload_id,reviewed_by,request_hash,created_at)
                VALUES(a,p_id,p_case,p_area,p_subject,p_detail,p_upload,p_actor,v_digest,clock_timestamp());
                RETURN public.eisc_evidence_view(a,p_actor,p_case);
            EXCEPTION WHEN insufficient_privilege OR check_violation THEN
                v_code:=public.eisc_evidence_code(SQLERRM);
                IF v_code IS NULL THEN RAISE; END IF;
                RAISE EXCEPTION '%',v_code USING ERRCODE='23514';
            END $$;

            CREATE OR REPLACE FUNCTION eisc_case_export_more(p_agency text,p_case text)
            RETURNS TABLE(section text,record_id text,record jsonb) LANGUAGE sql STABLE
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT 'uploaded_document',x.id,to_jsonb(x) FROM public.case_document_upload x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_opening',x.id,to_jsonb(x) FROM public.document_opening x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_review',x.id,to_jsonb(x) FROM public.document_review x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_request',x.id,to_jsonb(x) FROM public.document_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_request_step',x.request_id||':'||x.step,to_jsonb(x) FROM public.document_request_step x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'browser_evidence_review',x.id,to_jsonb(x) FROM public.browser_evidence_review x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_evidence\_%' OR p.proargtypes[0]='public.mde_packet_principal'::regtype) LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
