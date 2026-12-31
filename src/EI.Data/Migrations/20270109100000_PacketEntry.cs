using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets a signed-in evaluator file the documents of the evaluation packet, and a signed-in supervisor
// decide on them. The offline commands keep working, under the same rules.
[DbContext(typeof(EiscDbContext))]
[Migration("20270109100000_PacketEntry")]
public sealed class PacketEntry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE mde_packet_opening(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                intake_id text NOT NULL,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,intake_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX mde_packet_opening_document ON mde_packet_opening(agency_id,intake_id,opened_by);
            ALTER TABLE mde_packet_opening ENABLE ROW LEVEL SECURITY;
            ALTER TABLE mde_packet_opening FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON mde_packet_opening USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON mde_packet_opening
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON mde_packet_opening
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON mde_packet_opening FROM PUBLIC;

            -- Persons are compared for every document, not only for the pathway, team and access plans. A second
            -- account does not help, in the browser or offline.
            CREATE OR REPLACE FUNCTION eisc_guard_evaluation_pathway_review()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.user_account submitter ON submitter.agency_id=p.agency_id AND submitter.id=p.submitted_by
                    JOIN public.user_account reviewer ON reviewer.agency_id=p.agency_id AND reviewer.id=NEW.reviewer_id
                    WHERE p.agency_id=NEW.agency_id AND p.id=to_jsonb(NEW)->>TG_ARGV[0]
                      AND submitter.person_id=reviewer.person_id)
                THEN RAISE EXCEPTION 'Independent person required' USING ERRCODE='42501'; END IF;
                RETURN NEW;
            END $$;
            DROP TRIGGER evaluation_pathway_independent_review ON mde_packet_review;
            CREATE TRIGGER evaluation_pathway_independent_review BEFORE INSERT ON mde_packet_review
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_evaluation_pathway_review('intake_id');
            CREATE TRIGGER evaluation_requirement_independent_review BEFORE INSERT ON mde_packet_applicability
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_evaluation_pathway_review('checklist_id');

            -- Moves the rules of the offline commands into functions that are given the identity. They are taken
            -- from the current definitions, so no rule can differ between the two ways in.
            DO $$
            DECLARE f record; v_shared text; v_old text; v_new text; edit text[]; edits text[][];
            BEGIN
                FOR f IN SELECT p.oid,p.proname::text AS name,pg_get_function_arguments(p.oid) AS args,
                        array_to_string(p.proargnames,',') AS passed,p.proname LIKE '%\_context' AS is_context
                    FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname IN (
                        'eisc_mde_packet_context','eisc_mde_packet_receive','eisc_mde_packet_decide','eisc_mde_packet_applicability')
                    ORDER BY p.proname LIKE '%\_context' DESC,p.proname
                LOOP
                    v_shared:=CASE WHEN f.is_context THEN f.name ELSE f.name||'_apply' END;
                    v_new:=pg_get_functiondef(f.oid);
                    edits:=ARRAY[
                        ARRAY['FUNCTION public\.'||f.name||'\(','FUNCTION public.'||v_shared||'(m public.mde_packet_principal, '],
                        ARRAY['m public\.mde_packet_principal%ROWTYPE;','']]
                        || CASE WHEN f.is_context THEN ARRAY[
                            ARRAY['IF NOT EXISTS \(\s*?SELECT 1 FROM pg_roles.*?''eisc:browser-auth:''\|\|m\.agency_id,0\)\);',''],
                            ARRAY['PERFORM 1 FROM public\.mde_packet_principal.*?Packet binding invalidated''\s+?USING ERRCODE=''42501'';\s*?END IF;','']]
                        ELSE ARRAY[
                            ARRAY[' SECURITY DEFINER\n',''],
                            ARRAY[' SET "eisc\.agency_id" TO ''''\n',''],
                            ARRAY['_context\(\s*p_case,','_context(m,p_case,']] END;
                    FOREACH edit SLICE 1 IN ARRAY edits LOOP
                        v_old:=v_new;
                        v_new:=regexp_replace(v_old,edit[1],edit[2]);
                        IF v_new=v_old THEN RAISE EXCEPTION '% has an unexpected definition: %',f.name,edit[1]; END IF;
                    END LOOP;
                    IF v_new ~ 'session_user' THEN RAISE EXCEPTION '% still depends on its login',f.name; END IF;
                    EXECUTE v_new;
                    EXECUTE format('CREATE OR REPLACE FUNCTION public.%I(%s) RETURNS %s LANGUAGE sql %s SET search_path=pg_catalog,public,pg_temp
                        AS %L',f.name,f.args,pg_get_function_result(f.oid),
                        CASE WHEN f.is_context THEN '' ELSE 'SECURITY DEFINER SET "eisc.agency_id"=''''' END,
                        format('SELECT public.%I(public.eisc_evidence_operator_identity(),%s)',v_shared,f.passed));
                END LOOP;
            END $$;

            CREATE FUNCTION eisc_packet_kinds() RETURNS TABLE(kind text,place integer,consent boolean,conditional boolean)
            LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                VALUES ('mde_submission_checklist',1,false,false),('mde_signed_evaluation_consent',2,true,false),('mde_eihub_summary',3,false,false),
                    ('signed_health_evidence',4,false,false),('mde_report',5,false,false),('mde_summary',6,false,false),
                    ('mde_telehealth_consent',7,true,true),('mde_delay_documentation',8,false,true),
                    ('mde_outside_evaluation',9,false,true),('mde_family_assessment',10,true,true),
                    ('evaluation_team_plan',11,false,false),('evaluation_access_plan',12,false,false),
                    ('screening_plan',13,false,false),('screening_consent',14,true,false),('screening_report',15,false,false),
                    ('diagnosed_condition_pathway',16,false,false);
            $$;

            -- Who this account is on the case: an evaluator who files, a supervisor who reviews, or both.
            CREATE FUNCTION eisc_packet_access(p_agency text,p_actor text,p_case text,OUT person text,OUT is_open boolean,
                OUT files boolean,OUT reviews boolean,OUT files_consent boolean,OUT reviews_consent boolean)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp(); v_held text[];
            BEGIN
                SELECT u.person_id,c.status='open',ARRAY(SELECT x.role||':'||x.scope FROM public.assignment x
                        WHERE x.agency_id=c.agency_id AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role=ANY(u.roles)
                          AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                    INTO person,is_open,v_held
                FROM public.user_account u JOIN public."case" c ON c.agency_id=u.agency_id AND c.id=p_case
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL;
                files:=coalesce('evaluator:evaluation'=ANY(v_held),false);
                reviews:=coalesce('supervisor:documents_review'=ANY(v_held),false);
                IF NOT files AND NOT reviews THEN RAISE EXCEPTION 'Current packet access required' USING ERRCODE='42501'; END IF;
                files_consent:=files AND 'evaluator:consents'=ANY(v_held);
                reviews_consent:=reviews AND 'supervisor:consents'=ANY(v_held);
            END $$;

            -- A decision counts only while the supervisor who made it keeps the access that it needed.
            CREATE FUNCTION eisc_packet_reviewer_current(p_agency text,p_case text,p_account text,p_consent boolean)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=p_agency AND u.id=p_account
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'supervisor'=ANY(u.roles)
                    AND (SELECT count(DISTINCT x.scope) FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case
                        AND x.agency_user_id=u.id AND x.role='supervisor' AND x."start"<=clock_timestamp()
                        AND (x."end" IS NULL OR x."end">clock_timestamp())
                        AND (x.scope='documents_review' OR p_consent AND x.scope='consents'))=CASE WHEN p_consent THEN 2 ELSE 1 END);
            $$;

            CREATE FUNCTION eisc_packet_checklist(p_agency text,p_case text) RETURNS SETOF public.mde_packet_intake
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT p.* FROM public.mde_packet_intake p JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                WHERE p.agency_id=p_agency AND p.case_id=p_case AND p.kind='mde_submission_checklist' AND r.decision='verified'
                  AND public.eisc_packet_reviewer_current(p_agency,p_case,r.reviewer_id,false)
                  AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=p.agency_id AND s.previous_id=p.id);
            $$;

            CREATE FUNCTION eisc_packet_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'files',me.files,'reviews',me.reviews,
                    'checklistId',list.id,'checklistOpenedByMe',EXISTS (SELECT 1 FROM public.mde_packet_opening o
                        WHERE o.agency_id=c.agency_id AND o.intake_id=list.id AND o.opened_by=p_actor),
                    'items',(SELECT jsonb_agg(jsonb_build_object('kind',k.kind,'conditional',k.conditional,'restricted',NOT seen.allowed,
                        'canFile',me.is_open AND me.files AND (NOT k.consent OR me.files_consent) AND NOT held.elsewhere,
                        'verifiedElsewhere',seen.allowed AND held.elsewhere,
                        'canSetRequirement',k.conditional AND me.is_open AND me.reviews AND (NOT k.consent OR me.reviews_consent)
                            AND list.id IS NOT NULL AND me.person<>(SELECT u.person_id FROM public.user_account u
                                WHERE u.agency_id=c.agency_id AND u.id=list.submitted_by),
                        'requirement',(SELECT jsonb_build_object('version',d.version,'decision',d.decision,'reason',d.reason,'by',d.reviewer_id,
                                'at',d.created_at,'current',d.checklist_id=list.id IS TRUE
                                    AND public.eisc_packet_reviewer_current(c.agency_id,c.id,d.reviewer_id,k.consent))
                            FROM public.mde_packet_applicability d WHERE d.agency_id=c.agency_id AND d.case_id=c.id AND d.kind=k.kind
                              AND seen.allowed ORDER BY d.version DESC LIMIT 1),
                        'documents',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'previousId',p.previous_id,
                                'status',CASE WHEN next.replaced THEN 'replaced' ELSE coalesce(r.decision,'waiting') END,
                                'mediaType',b.content_type,'bytes',b.length_bytes,'sha256',b.hash,'filedBy',p.submitted_by,'filedAt',p.created_at,
                                'openedByMe',EXISTS (SELECT 1 FROM public.mde_packet_opening o
                                    WHERE o.agency_id=p.agency_id AND o.intake_id=p.id AND o.opened_by=p_actor),
                                'canReview',me.is_open AND me.reviews AND (NOT k.consent OR me.reviews_consent) AND r.intake_id IS NULL
                                    AND NOT next.replaced AND filer.person_id<>me.person,
                                'reviewerCurrent',public.eisc_packet_reviewer_current(c.agency_id,c.id,r.reviewer_id,k.consent),
                                'review',CASE WHEN r.intake_id IS NOT NULL THEN jsonb_build_object('decision',r.decision,'reason',r.reason,
                                    'by',r.reviewer_id,'at',r.created_at) END,
                                'openings',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',o.id,'by',o.opened_by,'at',o.created_at)
                                    ORDER BY o.created_at DESC,o.id),'[]'::jsonb) FROM public.mde_packet_opening o
                                    WHERE o.agency_id=p.agency_id AND o.intake_id=p.id)) ORDER BY p.created_at DESC,p.id),'[]'::jsonb)
                            FROM public.mde_packet_intake p JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                            JOIN public.user_account filer ON filer.agency_id=p.agency_id AND filer.id=p.submitted_by
                            LEFT JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                            CROSS JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM public.mde_packet_intake s
                                WHERE s.agency_id=p.agency_id AND s.previous_id=p.id) AS replaced) next
                            WHERE p.agency_id=c.agency_id AND p.case_id=c.id AND p.kind=k.kind AND seen.allowed)) ORDER BY k.place)
                        FROM public.eisc_packet_kinds() k
                        CROSS JOIN LATERAL (SELECT NOT k.consent OR me.files_consent OR me.reviews_consent AS allowed) seen
                        CROSS JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM public.case_stage_evidence e WHERE e.agency_id=c.agency_id
                                AND e.case_id=c.id AND e.kind=k.kind) AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake p
                                WHERE p.agency_id=c.agency_id AND p.case_id=c.id AND p.kind=k.kind) AS elsewhere) held))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN LATERAL public.eisc_packet_access(p_agency,p_actor,p_case) me
                LEFT JOIN LATERAL public.eisc_packet_checklist(p_agency,p_case) list ON true
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_packet_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_packet_access(a,p_actor,p_case);
                RETURN public.eisc_packet_view(a,p_actor,p_case);
            END $$;

            -- The refusals that the person can do something about, as codes for the page.
            CREATE FUNCTION eisc_packet_code(p_message text,p_constraint text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN p_constraint='IX_blob_agency_id_bucket_hash' THEN 'packet_file_known'
                    WHEN p_constraint='mde_packet_one_root' THEN 'packet_current_exists'
                    WHEN p_message IN ('Conflicting document request','Conflicting applicability request') THEN 'document_save_reused'
                    WHEN p_message='Existing registration requires reconciliation' THEN 'packet_verified_elsewhere'
                    WHEN p_message='Invalid correction predecessor' THEN 'packet_not_replaceable'
                    WHEN p_message='Review is already recorded' THEN 'packet_decided'
                    WHEN p_message='Review current document version' THEN 'packet_replaced'
                    WHEN p_message='Applicability version changed' THEN 'packet_requirement_changed'
                    WHEN p_message='Current independently verified checklist required' THEN 'packet_checklist_unverified'
                    ELSE p_message END;
            $$;

            CREATE FUNCTION eisc_packet_file(p_actor text,p_case text,p_id text,p_kind text,p_previous text,
                p_hash text,p_length bigint,p_media text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_message text; v_constraint text;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT me.files THEN RAISE EXCEPTION 'Evaluator required' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF p_previous IS NULL AND EXISTS (SELECT 1 FROM public.mde_packet_intake p
                        WHERE p.agency_id=a AND p.case_id=p_case AND p.kind=p_kind)
                    AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake p WHERE p.agency_id=a AND p.id=p_id)
                    AND (me.files_consent OR NOT (SELECT k.consent FROM public.eisc_packet_kinds() k WHERE k.kind=p_kind))
                    AND NOT EXISTS (SELECT 1 FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash)
                THEN RAISE EXCEPTION 'packet_current_exists' USING ERRCODE='23514'; END IF;
                BEGIN
                    PERFORM public.eisc_mde_packet_receive_apply(public.eisc_evidence_browser_identity(p_actor),
                        p_case,p_kind,p_id,p_previous,p_hash,p_length,p_media);
                EXCEPTION WHEN unique_violation OR check_violation THEN
                    GET STACKED DIAGNOSTICS v_message=MESSAGE_TEXT,v_constraint=CONSTRAINT_NAME;
                    RAISE EXCEPTION '%',public.eisc_packet_code(v_message,v_constraint) USING ERRCODE='23514';
                END;
                RETURN public.eisc_packet_view(a,p_actor,p_case);
            END $$;

            -- Records the opening and says which file to serve. The caller commits
            -- only after the stored file matched its hash.
            CREATE FUNCTION eisc_packet_open(p_actor text,p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; source public.blob%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT b.* INTO source FROM public.mde_packet_intake p JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.eisc_packet_kinds() k ON k.kind=p.kind
                    WHERE p.agency_id=a AND p.case_id=p_case AND p.id=p_id AND b.bucket='originals' AND b.superseded_at IS NULL
                      AND (NOT k.consent OR me.files_consent OR me.reviews_consent);
                IF NOT FOUND THEN RAISE EXCEPTION 'Document unavailable' USING ERRCODE='42501'; END IF;
                INSERT INTO public.mde_packet_opening(agency_id,id,case_id,intake_id,opened_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_case,p_id,p_actor,clock_timestamp());
                PERFORM public.eisc_mde_packet_audit(a,p_actor,'mde_document_opened',p_id,
                    jsonb_build_object('case',p_case,'hash',source.hash));
                RETURN jsonb_build_object('sha256',source.hash,'lengthBytes',source.length_bytes,'mediaType',source.content_type);
            END $$;

            CREATE FUNCTION eisc_packet_decide(p_actor text,p_case text,p_id text,p_decision text,p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_kind text; v_hash text; v_filer text;
                v_message text; v_constraint text;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT p.kind,b.hash,u.person_id INTO v_kind,v_hash,v_filer FROM public.mde_packet_intake p
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.user_account u ON u.agency_id=p.agency_id AND u.id=p.submitted_by
                    WHERE p.agency_id=a AND p.case_id=p_case AND p.id=p_id;
                IF NOT FOUND OR NOT me.reviews OR me.person=v_filer
                    OR NOT me.reviews_consent AND (SELECT k.consent FROM public.eisc_packet_kinds() k WHERE k.kind=v_kind)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.mde_packet_opening o WHERE o.agency_id=a AND o.intake_id=p_id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;
                BEGIN
                    PERFORM public.eisc_mde_packet_decide_apply(public.eisc_evidence_browser_identity(p_actor),
                        p_case,v_kind,p_id,v_hash,p_decision,p_reason);
                EXCEPTION WHEN unique_violation OR check_violation THEN
                    GET STACKED DIAGNOSTICS v_message=MESSAGE_TEXT,v_constraint=CONSTRAINT_NAME;
                    RAISE EXCEPTION '%',public.eisc_packet_code(v_message,v_constraint) USING ERRCODE='23514';
                END;
                RETURN public.eisc_packet_view(a,p_actor,p_case);
            END $$;

            -- Whether a conditional document is needed. The verified checklist is the reason for it.
            CREATE FUNCTION eisc_packet_require(p_actor text,p_case text,p_id text,p_kind text,p_version integer,
                p_checklist text,p_decision text,p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_hash text; v_filer text;
                v_message text; v_constraint text;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT b.hash,u.person_id INTO v_hash,v_filer FROM public.mde_packet_intake p
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.user_account u ON u.agency_id=p.agency_id AND u.id=p.submitted_by
                    WHERE p.agency_id=a AND p.case_id=p_case AND p.id=p_checklist AND p.kind='mde_submission_checklist';
                IF NOT FOUND OR NOT me.reviews OR me.person=v_filer
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.mde_packet_opening o WHERE o.agency_id=a AND o.intake_id=p_checklist AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'packet_checklist_unopened' USING ERRCODE='23514'; END IF;
                BEGIN
                    PERFORM public.eisc_mde_packet_applicability_apply(public.eisc_evidence_browser_identity(p_actor),
                        p_case,p_kind,p_id,p_version,p_checklist,v_hash,p_decision,p_reason);
                EXCEPTION WHEN unique_violation OR check_violation THEN
                    GET STACKED DIAGNOSTICS v_message=MESSAGE_TEXT,v_constraint=CONSTRAINT_NAME;
                    RAISE EXCEPTION '%',public.eisc_packet_code(v_message,v_constraint) USING ERRCODE='23514';
                END;
                RETURN public.eisc_packet_view(a,p_actor,p_case);
            END $$;

            -- Consent documents need an evaluator with consent access, so an administrator can grant it.
            -- The supervisor's list counts the packet documents that wait and that they may see.
            DO $$
            DECLARE x record; v_old text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('eisc_case_access_grant(text,text,text,text,text)','THEN v_role:=''coordinator''; END IF;',
                     'THEN v_role:=''coordinator''; END IF;
                        IF p_scope=''consents'' AND v_role=''supervisor'' AND EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a
                            AND u.id=p_account AND ''evaluator''=ANY(u.roles) AND NOT ''supervisor''=ANY(u.roles)) THEN v_role:=''evaluator''; END IF;'),
                    ('eisc_case_access_end(text,text,text)','(role,scope)=(''coordinator'',''consents'')',
                     '(role,scope) IN ((''coordinator'',''consents''),(''evaluator'',''consents''))'),
                    ('eisc_case_access_view(text,text,timestamptz)','(a.role,a.scope)=(''coordinator'',''consents'')',
                     '(a.role,a.scope) IN ((''coordinator'',''consents''),(''evaluator'',''consents''))'),
                    ('eisc_document_cases(text)','''names'',(SELECT count(*)',
                     '''packet'',(SELECT count(*) FROM public.mde_packet_intake n JOIN public.eisc_packet_kinds() k ON k.kind=n.kind
                        WHERE n.agency_id=c.agency_id AND n.case_id=c.id AND c.status=''open''
                          AND NOT EXISTS (SELECT 1 FROM public.mde_packet_review r WHERE r.agency_id=n.agency_id AND r.intake_id=n.id)
                          AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=n.agency_id AND s.previous_id=n.id)
                          AND (NOT k.consent OR EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=c.id
                            AND x.agency_user_id=p_actor AND x.role=''supervisor'' AND x.scope=''consents'' AND x."start"<=v_now
                            AND (x."end" IS NULL OR x."end">v_now)))),''names'',(SELECT count(*)')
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
                UNION ALL SELECT 'evaluation_packet_opening',x.id,to_jsonb(x) FROM public.mde_packet_opening x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_packet\_%' OR p.proname LIKE 'eisc\_mde\_packet\_%') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
