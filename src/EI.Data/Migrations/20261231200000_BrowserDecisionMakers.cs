using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets a signed-in supervisor verify staffing evidence and record who may decide
// for the child. The offline commands keep working, under the same rules.
[DbContext(typeof(EiscDbContext))]
[Migration("20261231200000_BrowserDecisionMakers")]
public sealed class BrowserDecisionMakers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE browser_evidence_review DROP CONSTRAINT browser_evidence_review_area_check;
            ALTER TABLE browser_evidence_review ADD CONSTRAINT browser_evidence_review_area_check
                CHECK (area IN ('stage','intake','reconciliation','signing','staffing','authority'));

            -- A supervisor read this person's name on a document of the case. That links the person to
            -- the case, so that their authority can be reviewed before any consent exists.
            CREATE TABLE document_person(
                agency_id text NOT NULL,
                case_id text NOT NULL,
                upload_id text NOT NULL,
                person_id text NOT NULL,
                named_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,upload_id,person_id),
                FOREIGN KEY(agency_id,case_id,upload_id) REFERENCES case_document_upload(agency_id,case_id,id),
                FOREIGN KEY(agency_id,person_id) REFERENCES person(agency_id,id),
                FOREIGN KEY(agency_id,named_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE document_person ENABLE ROW LEVEL SECURITY;
            ALTER TABLE document_person FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON document_person USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON document_person
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON document_person
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON document_person FROM PUBLIC;

            -- Timing evidence needs this assignment, and until now nobody could grant it in EISC.
            CREATE OR REPLACE FUNCTION eisc_case_access_role(p_scope text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE WHEN p_scope IN ('transition','staffing') THEN 'coordinator'
                    WHEN p_scope IN ('documents_review','consents','coordination_assignment','billing_review',
                        'audit_export') THEN 'supervisor'
                    WHEN p_scope='billing' THEN 'biller'
                    WHEN p_scope='evaluation' THEN 'evaluator' END;
            $$;

            -- These rules compare times as text, so a server that is not set to UTC refused valid documents.
            ALTER FUNCTION eisc_guard_verified_document() SET TimeZone='UTC';
            ALTER FUNCTION eisc_consent_authority_status(text,text,integer,text,text) SET TimeZone='UTC';

            -- Moves the rules of the staffing and authority reviews into functions that are given the
            -- identity, as BrowserEvidenceReview did for the other reviews.
            DO $$
            DECLARE f record; v_shared text; v_old text; v_new text; edit text[]; edits text[][];
            BEGIN
                FOR f IN SELECT p.oid,p.proname::text AS name,pg_get_function_arguments(p.oid) AS args,
                        array_to_string(p.proargnames,',') AS passed,p.proname LIKE '%\_target' AS is_target
                    FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname IN (
                        'eisc_staffing_review_target','eisc_decision_review_target','eisc_staffing_review_decide','eisc_decision_review_decide')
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
                            ARRAY['_target\(\s*p_case,','_target(m,p_case,']] END;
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

            -- The people that a verified, intact document of the case names.
            CREATE FUNCTION eisc_evidence_named(p_agency text,p_case text)
            RETURNS TABLE(person_id text,upload_id text) LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT n.person_id,n.upload_id FROM public.document_person n
                JOIN public.case_document_upload d ON d.agency_id=n.agency_id AND d.id=n.upload_id
                JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                JOIN public.eisc_document_latest(p_agency,p_case) latest ON latest.upload_id=d.id
                WHERE n.agency_id=p_agency AND n.case_id=p_case AND latest.decision='verified'
                  AND b.bucket='originals' AND b.superseded_at IS NULL;
            $$;

            -- A new case has no signed consent yet, so such a document is enough to start a review.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_decision_review_target(mde_packet_principal,text,text,text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=replace(v_old,'AND r.service_id=s.id AND r.purpose=p_purpose))',
                    'AND r.service_id=s.id AND r.purpose=p_purpose)
                      OR EXISTS (SELECT 1 FROM public.eisc_evidence_named(c.agency_id,c.id) n WHERE n.person_id=p.id))');
                IF v_new=v_old THEN RAISE EXCEPTION 'The authority target has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            -- The document that a decision uses: current, opened by this account and, where needed, verified.
            CREATE FUNCTION eisc_evidence_document(p_agency text,p_actor text,d public.case_document_upload,p_state text,p_verified boolean)
            RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF p_state IS DISTINCT FROM public.eisc_document_state(d)
                THEN RAISE EXCEPTION 'document_changed' USING ERRCODE='23514'; END IF;
                -- An original never changes, so one opening by this account is enough.
                IF NOT EXISTS (SELECT 1 FROM public.document_opening o WHERE o.agency_id=p_agency AND o.upload_id=d.id AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'document_not_opened' USING ERRCODE='23514'; END IF;
                IF p_verified AND NOT EXISTS (SELECT 1 FROM public.eisc_document_latest(p_agency,d.case_id) x
                    WHERE x.upload_id=d.id AND x.decision='verified')
                THEN RAISE EXCEPTION 'evidence_document_unverified' USING ERRCODE='23514'; END IF;
            END $$;

            -- A document of the case that somebody else filed.
            CREATE FUNCTION eisc_evidence_upload(p_agency text,p_case text,p_upload text,p_person text)
            RETURNS public.case_document_upload LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE d public.case_document_upload%ROWTYPE;
            BEGIN
                SELECT * INTO d FROM public.case_document_upload WHERE agency_id=p_agency AND case_id=p_case AND id=p_upload;
                IF NOT FOUND OR p_person=(SELECT u.person_id FROM public.user_account u WHERE u.agency_id=p_agency AND u.id=d.uploaded_by)
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;
                RETURN d;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_evidence_target(m public.mde_packet_principal,p_case text,p_area text,p_subject text,p_detail text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_service text;
            BEGIN
                IF p_area='stage' THEN RETURN public.eisc_stage_evidence_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='intake' THEN RETURN public.eisc_intake_operator_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='reconciliation' THEN RETURN public.eisc_intake_reconciliation_target(m,p_case,p_subject,p_detail); END IF;
                IF p_area='signing' AND p_detail IS NULL THEN RETURN public.eisc_papone_signing_target(m,p_case,p_subject); END IF;
                IF p_area='staffing' THEN
                    -- A report belongs to one service.
                    SELECT r.service_id INTO v_service FROM (
                        SELECT service_id,agency_id,case_id,evidence_event_id FROM public.staffing_timing_report
                        UNION ALL SELECT service_id,agency_id,case_id,evidence_event_id FROM public.staffing_delivery_report) r
                        WHERE r.agency_id=m.agency_id AND r.case_id=p_case AND r.evidence_event_id=p_subject;
                    RETURN public.eisc_staffing_review_target(m,p_case,v_service,p_subject,p_detail);
                END IF;
                RAISE EXCEPTION 'Unknown evidence area' USING ERRCODE='22023';
            END $$;

            CREATE OR REPLACE FUNCTION eisc_evidence_code(p_message text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE p_message
                    WHEN 'Current independent evidence target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Current independent intake target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Current independent reconciliation target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Independent current PAPONE note required' THEN 'evidence_unavailable'
                    WHEN 'Exact closure evidence validation failed' THEN 'evidence_unavailable'
                    WHEN 'Service review scope denied' THEN 'evidence_unavailable'
                    WHEN 'Reported anchor is not established' THEN 'evidence_unavailable'
                    WHEN 'Exact report unavailable' THEN 'evidence_unavailable'
                    WHEN 'Independent current report required' THEN 'evidence_unavailable'
                    WHEN 'Independent review target unavailable' THEN 'evidence_unavailable'
                    WHEN 'Independent case decision-authority evidence required' THEN 'evidence_unavailable'
                    WHEN 'Separate consent scope required' THEN 'evidence_consent_scope'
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

            -- Who may decide for the child, for one service and one purpose, and whether that holds today.
            CREATE FUNCTION eisc_evidence_makers(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                WITH here AS (
                    SELECT c.*,g.iana_tz,clock_timestamp() AS now_at,me.person_id AS me FROM public."case" c
                    JOIN public.agency g ON g.id=c.agency_id JOIN public.user_account me ON me.agency_id=c.agency_id AND me.id=p_actor
                    WHERE c.agency_id=p_agency AND c.id=p_case
                ), signer AS (
                    SELECT e.payload->>'signer_id' AS person_id,e.payload->>'purpose' AS purpose FROM public.case_document_evidence e
                    JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                    WHERE e.agency_id=p_agency AND e.case_id=p_case AND e.kind='consent' AND b.bucket='originals' AND b.superseded_at IS NULL
                ), decided AS (
                    SELECT r.*,row_number() OVER (PARTITION BY r.person_id,r.service_id,r.purpose ORDER BY r.version DESC) AS age
                    FROM public.decision_authority_review r WHERE r.agency_id=p_agency AND r.case_id=p_case
                ), people AS (
                    SELECT person_id FROM signer UNION SELECT person_id FROM decided UNION SELECT person_id FROM public.eisc_evidence_named(p_agency,p_case)
                )
                SELECT jsonb_build_object(
                    -- Always true for a case that was admitted here. A prepared demo case starts without it.
                    'required',public.eisc_requires_decision_authority(p_case),
                    'people',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'name',p.display_name,
                            'documents',(SELECT coalesce(jsonb_agg(n.upload_id ORDER BY n.upload_id),'[]'::jsonb)
                                FROM public.eisc_evidence_named(p_agency,p_case) n WHERE n.person_id=p.id)) ORDER BY p.display_name,p.id),'[]'::jsonb)
                        FROM people x JOIN public.person p ON p.agency_id=p_agency AND p.id=x.person_id
                        WHERE p.kind<>'child' AND p.verified_identity AND p.id<>here.me),
                    'services',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'discipline',s.discipline) ORDER BY s.discipline,s.id),'[]'::jsonb)
                        FROM public.service s WHERE s.agency_id=p_agency AND s.case_id=p_case),
                    -- The transfer to the preschool committee is the one purpose that EISC itself looks for.
                    'purposes',(SELECT jsonb_agg(x.purpose ORDER BY x.purpose) FROM (SELECT 'cpse_transition' AS purpose
                        UNION SELECT purpose FROM signer UNION SELECT purpose FROM decided
                        UNION SELECT c.purpose FROM public.consent c WHERE c.agency_id=p_agency AND c.case_id=p_case) x),
                    'decisions',(SELECT coalesce(jsonb_agg(jsonb_build_object('personId',r.person_id,'personName',p.display_name,
                            'serviceId',r.service_id,'discipline',s.discipline,'purpose',r.purpose,'relationship',r.relationship,
                            'validFrom',(r.effective_from AT TIME ZONE here.iana_tz)::date,
                            'validUntil',((r.effective_to-interval '1 microsecond') AT TIME ZONE here.iana_tz)::date,
                            'status',CASE WHEN r.decision<>'authorized' THEN r.decision
                                WHEN b.superseded_at IS NOT NULL OR NOT p.verified_identity OR u.disabled_at IS NOT NULL
                                    OR u.argon2_hash IS NULL OR u.totp_secret IS NULL OR NOT 'supervisor'=ANY(u.roles)
                                    OR NOT EXISTS (SELECT 1 FROM public.assignment a WHERE a.agency_id=p_agency AND a.case_id=p_case
                                        AND a.agency_user_id=r.reviewer_id AND a.role='supervisor' AND a.scope='documents_review'
                                        AND a."start"<=here.now_at AND (a."end" IS NULL OR a."end">here.now_at)) THEN 'review_required'
                                WHEN r.effective_from>here.now_at THEN 'not_started'
                                WHEN r.effective_to<=here.now_at THEN 'ended' ELSE 'authorized' END,
                            'reviews',(SELECT jsonb_agg(jsonb_build_object('version',h.version,'decision',h.decision,'finding',h.finding,
                                    'by',h.reviewer_id,'at',h.created_at,'document',d.label) ORDER BY h.version DESC)
                                FROM decided h LEFT JOIN public.browser_evidence_review w ON w.agency_id=p_agency AND w.id=h.request_id
                                LEFT JOIN public.case_document_upload d ON d.agency_id=w.agency_id AND d.id=w.upload_id
                                WHERE (h.person_id,h.service_id,h.purpose)=(r.person_id,r.service_id,r.purpose)))
                            ORDER BY p.display_name,s.discipline,r.purpose,r.person_id,r.service_id),'[]'::jsonb)
                        FROM decided r JOIN public.person p ON p.agency_id=p_agency AND p.id=r.person_id
                        JOIN public.service s ON s.agency_id=p_agency AND s.id=r.service_id
                        JOIN public.user_account u ON u.agency_id=p_agency AND u.id=r.reviewer_id
                        JOIN public.blob b ON b.agency_id=p_agency AND b.id=r.blob_id WHERE r.age=1))
                FROM here;
            $$;

            CREATE OR REPLACE FUNCTION eisc_evidence_view(p_agency text,p_actor text,p_case text)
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
                ), timing AS (
                    -- The dates of a plan may reveal consent, so they need their own assignment.
                    SELECT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=p_agency AND x.case_id=p_case
                        AND x.agency_user_id=p_actor AND x.role='supervisor' AND x.scope='consents'
                        AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())) AS allowed
                ), report(event_id,service_id,kind) AS (
                    SELECT r.evidence_event_id,r.service_id,k.kind FROM timing JOIN public.staffing_timing_report r ON timing.allowed
                    CROSS JOIN LATERAL (VALUES ('parent_signature',r.result_json->'Anchors'->>'ParentSignatureOn' IS NOT NULL),
                        ('written_consent',r.result_json->'Anchors'->>'WrittenConsentOn' IS NOT NULL),
                        ('projected_initiation',r.result_json->'Anchors'->>'ProjectedInitiationOn' IS NOT NULL),
                        ('later_projection',r.result_json->'Anchors'->>'LaterProjectionOn' IS NOT NULL),
                        ('device_applicability',coalesce(r.result_json->'Anchors'->>'DeviceApplicability','unknown')<>'unknown'),
                        ('exception_disposition',r.result_json->'Anchors'->>'DeviceApplicability'='device'
                            OR r.result_json->'Anchors'->>'LaterProjectionOn' IS NOT NULL)) k(kind,reported)
                    WHERE r.agency_id=p_agency AND r.case_id=p_case AND k.reported
                    UNION ALL SELECT r.evidence_event_id,r.service_id,'delivery' FROM public.staffing_delivery_report r
                    WHERE r.agency_id=p_agency AND r.case_id=p_case AND r.operation IN ('reported_start','reported_resume')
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
                    UNION ALL SELECT 6,'staffing',e.id,r.kind,r.kind,s.discipline,e.bt_effective_at
                    FROM report r JOIN current_event e ON e.id=r.event_id JOIN public.service s ON s.agency_id=e.agency_id AND s.id=r.service_id
                    JOIN public.user_account author ON author.agency_id=e.agency_id AND author.id=e.author_id
                    JOIN public.user_account me ON me.agency_id=e.agency_id AND me.id=p_actor AND me.person_id<>author.person_id
                    WHERE s.discipline<>'service_coordination'
                ), review(area,subject,detail,id,version,decision,finding,reviewer,at) AS (
                    SELECT 'stage',kind,service_id,id,version,decision,finding,reviewer_id,created_at FROM public.stage_evidence_review
                        WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'intake',task_id,event_id,id,version,decision,finding,reviewer_id,created_at FROM public.intake_milestone_review
                        WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'reconciliation',task_id,event_id,id,version,decision,finding,reviewer_id,created_at
                        FROM public.intake_milestone_reconciliation WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'signing',target_event_id,NULL,id,version,decision,finding,reviewer_id,created_at FROM public.papone_signing_review
                        WHERE agency_id=p_agency AND case_id=p_case
                    UNION ALL SELECT 'staffing',target_event_id,kind,id,version,decision,finding,reviewer_id,created_at FROM public.staffing_report_review
                        WHERE agency_id=p_agency AND case_id=p_case
                )
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',c.status='open',
                    'reviewsTiming',(SELECT allowed FROM timing),
                    'decisionMakers',public.eisc_evidence_makers(p_agency,p_actor,p_case),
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

            CREATE OR REPLACE FUNCTION eisc_evidence_source(p_actor text,p_case text,p_area text,p_subject text,p_detail text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); v jsonb; v_code text;
            BEGIN
                PERFORM public.eisc_evidence_reviewer(m.agency_id,p_actor,p_case);
                v:=public.eisc_evidence_target(m,p_case,p_area,p_subject,p_detail);
                CASE p_area
                    WHEN 'stage' THEN PERFORM public.eisc_stage_evidence_audit(m.agency_id,p_actor,'read_stage_evidence_target',p_case,v->>'targetHash');
                    WHEN 'staffing' THEN PERFORM public.eisc_staffing_review_audit(m.agency_id,p_actor,'read_staffing_review_target',p_subject,
                        jsonb_build_object('classification',p_detail,'targetHash',v->>'targetHash'));
                    WHEN 'intake' THEN PERFORM public.eisc_intake_operator_audit(m.agency_id,p_actor,'read_intake_review_target',p_subject,v->>'targetHash');
                    WHEN 'reconciliation' THEN PERFORM public.eisc_intake_reconciliation_audit(m.agency_id,p_actor,
                        'read_intake_reconciliation_target',p_subject,v->>'targetHash');
                    ELSE PERFORM public.eisc_papone_signing_audit(m.agency_id,p_actor,'read_papone_signing_target',p_subject,v->>'targetHash');
                END CASE;
                RETURN v-'agency'-'actor';
            EXCEPTION WHEN insufficient_privilege OR check_violation THEN
                v_code:=public.eisc_evidence_code(SQLERRM);
                IF v_code IS NULL THEN RAISE; END IF;
                RAISE EXCEPTION '%',v_code USING ERRCODE='23514';
            END $$;

            CREATE OR REPLACE FUNCTION eisc_evidence_decide(p_actor text,p_case text,p_area text,p_subject text,p_detail text,p_id text,
                p_target_hash text,p_expected integer,p_upload text,p_upload_state text,p_decision text,p_finding text,
                p_occurred timestamptz,p_ended timestamptz,p_note_hash text,p_signer text,p_signed timestamptz,p_receipt text,
                p_policy text,p_policy_version integer)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); a text:=m.agency_id;
                v_person text; v jsonb; v_digest text; v_code text; v_system text; v_media text; v_hash text; v_length bigint;
                d public.case_document_upload%ROWTYPE; w public.browser_evidence_review%ROWTYPE;
            BEGIN
                v_person:=public.eisc_evidence_reviewer(a,p_actor,p_case);
                d:=public.eisc_evidence_upload(a,p_case,p_upload,v_person);
                IF p_area IN ('signing','staffing') AND v_person=(SELECT u.person_id FROM public.user_account u JOIN public.event e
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
                PERFORM public.eisc_evidence_document(a,p_actor,d,p_upload_state,p_decision='verified');
                IF p_decision='verified' AND p_subject='signed_health_evidence' AND (SELECT x.kind FROM public.eisc_document_latest(a,p_case) x
                    WHERE x.upload_id=p_upload)<>'health_form'
                THEN RAISE EXCEPTION 'evidence_document_kind' USING ERRCODE='23514'; END IF;
                IF (p_area<>'stage' AND (p_occurred IS NOT NULL OR p_ended IS NOT NULL))
                    OR (p_area<>'signing' AND num_nonnulls(p_note_hash,p_signer,p_signed,p_receipt,p_policy,p_policy_version)>0)
                THEN RAISE EXCEPTION 'Invalid evidence decision' USING ERRCODE='22023'; END IF;

                SELECT b.hash,b.length_bytes,b.content_type INTO STRICT v_hash,v_length,v_media
                    FROM public.blob b WHERE b.agency_id=a AND b.id=d.blob_id;
                CASE p_area
                    WHEN 'stage' THEN PERFORM public.eisc_stage_evidence_apply(m,p_case,p_subject,p_detail,p_id,p_expected,p_target_hash,
                        v_hash,v_length,v_media,p_decision,p_finding,p_occurred,p_ended);
                    WHEN 'staffing' THEN PERFORM public.eisc_staffing_review_apply(m,p_case,v->'target'->>'serviceId',p_subject,p_detail,
                        p_id,p_expected,p_target_hash,v_hash,v_length,v_media,p_decision,p_finding);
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

            -- Records that a document names a person. EISC compares the name, because the list of all
            -- people is not for reading.
            CREATE FUNCTION eisc_evidence_person(p_actor text,p_case text,p_upload text,p_upload_state text,p_name text,p_person text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me text; d public.case_document_upload%ROWTYPE; found_ids text[];
                v_name text:=lower(regexp_replace(btrim(coalesce(p_name,'')),'\s+',' ','g'));
            BEGIN
                me:=public.eisc_evidence_reviewer(a,p_actor,p_case);
                d:=public.eisc_evidence_upload(a,p_case,p_upload,me);
                IF v_name='' THEN RAISE EXCEPTION 'A name is required' USING ERRCODE='22023'; END IF;
                PERFORM public.eisc_evidence_document(a,p_actor,d,p_upload_state,true);
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case AND c.status='open')
                THEN RAISE EXCEPTION 'evidence_unavailable' USING ERRCODE='23514'; END IF;
                SELECT array_agg(p.id) INTO found_ids FROM public.person p WHERE p.agency_id=a AND p.verified_identity AND p.kind<>'child'
                    AND p.id<>me AND lower(regexp_replace(btrim(p.display_name),'\s+',' ','g'))=v_name
                    AND (p_person IS NULL OR p.id=p_person);
                IF found_ids IS NULL THEN RAISE EXCEPTION 'person_not_found' USING ERRCODE='23514'; END IF;
                IF cardinality(found_ids)>1 THEN RAISE EXCEPTION 'person_ambiguous' USING ERRCODE='23514'; END IF;
                INSERT INTO public.document_person(agency_id,case_id,upload_id,person_id,named_by,created_at)
                VALUES(a,p_case,p_upload,found_ids[1],p_actor,clock_timestamp()) ON CONFLICT DO NOTHING;
                IF FOUND THEN PERFORM public.eisc_document_audit(a,p_actor,'document_person_named','case_document_upload',p_upload,
                    jsonb_build_object('case',p_case,'person',found_ids[1])); END IF;
                RETURN public.eisc_evidence_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_evidence_authority_source(p_actor text,p_case text,p_person text,p_service text,p_purpose text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); v jsonb; v_code text;
            BEGIN
                PERFORM public.eisc_evidence_reviewer(m.agency_id,p_actor,p_case);
                v:=public.eisc_decision_review_target(m,p_case,p_person,p_service,p_purpose);
                PERFORM public.eisc_decision_review_audit(m.agency_id,p_actor,'read_decision_review_target',p_case,v->>'targetHash');
                RETURN v-'agency'-'actor';
            EXCEPTION WHEN insufficient_privilege OR check_violation THEN
                v_code:=public.eisc_evidence_code(SQLERRM);
                IF v_code IS NULL THEN RAISE; END IF;
                RAISE EXCEPTION '%',v_code USING ERRCODE='23514';
            END $$;

            CREATE FUNCTION eisc_evidence_authority_decide(p_actor text,p_case text,p_person text,p_service text,p_purpose text,p_id text,
                p_target_hash text,p_expected integer,p_upload text,p_upload_state text,p_relationship text,p_decision text,
                p_from date,p_until date,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor); a text:=m.agency_id;
                d public.case_document_upload%ROWTYPE; w public.browser_evidence_review%ROWTYPE; b public.blob%ROWTYPE;
                v jsonb; v_digest text; v_code text; v_zone text;
            BEGIN
                d:=public.eisc_evidence_upload(a,p_case,p_upload,public.eisc_evidence_reviewer(a,p_actor,p_case));
                v_digest:=encode(sha256(convert_to(jsonb_build_array(p_case,p_person,p_service,p_purpose,p_target_hash,p_expected,p_upload,
                    p_relationship,p_decision,p_from,p_until,btrim(p_finding))::text,'UTF8')),'hex');
                SELECT * INTO w FROM public.browser_evidence_review WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF (w.reviewed_by,w.request_hash) IS DISTINCT FROM (p_actor,v_digest)
                    THEN RAISE EXCEPTION 'document_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_evidence_view(a,p_actor,p_case);
                END IF;
                v:=public.eisc_decision_review_target(m,p_case,p_person,p_service,p_purpose);
                IF p_target_hash IS DISTINCT FROM v->>'targetHash' OR p_expected IS DISTINCT FROM (v->>'reviewVersion')::integer
                THEN RAISE EXCEPTION 'evidence_changed' USING ERRCODE='23514'; END IF;
                PERFORM public.eisc_evidence_document(a,p_actor,d,p_upload_state,p_decision='authorized');
                IF p_decision='authorized' AND NOT EXISTS (SELECT 1 FROM public.eisc_evidence_named(a,p_case) n
                    WHERE n.person_id=p_person AND n.upload_id=p_upload)
                THEN RAISE EXCEPTION 'authority_document_person' USING ERRCODE='23514'; END IF;
                SELECT g.iana_tz INTO STRICT v_zone FROM public.agency g WHERE g.id=a;
                SELECT * INTO STRICT b FROM public.blob x WHERE x.agency_id=a AND x.id=d.blob_id;
                -- Whole days of the agency. The last day still counts.
                PERFORM public.eisc_decision_review_apply(m,p_case,p_person,p_service,p_purpose,p_id,p_expected,p_target_hash,b.hash,
                    b.length_bytes,b.content_type,p_relationship,p_decision,p_from::timestamp AT TIME ZONE v_zone,
                    (p_until+1)::timestamp AT TIME ZONE v_zone,p_finding);
                INSERT INTO public.browser_evidence_review(agency_id,id,case_id,area,subject,detail,upload_id,reviewed_by,request_hash,created_at)
                VALUES(a,p_id,p_case,'authority',p_person,p_service||'|'||p_purpose,p_upload,p_actor,v_digest,clock_timestamp());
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
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'document_person',x.upload_id||':'||x.person_id,to_jsonb(x) FROM public.document_person x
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
