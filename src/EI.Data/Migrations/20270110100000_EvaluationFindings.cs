using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the signed-in supervisor who verified a document record what it shows: the team, language and access,
// the family's choice, the domains, the sources and the team's conclusion. The offline commands share the rules.
[DbContext(typeof(EiscDbContext))]
[Migration("20270110100000_EvaluationFindings")]
public sealed class EvaluationFindings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- What the team concluded, next to the existing check of whether the evidence supports it. It stays
            -- empty for a conclusion of the offline command, which does not ask for it.
            ALTER TABLE evaluation_team_conclusion ADD COLUMN outcome text
                CHECK (outcome IN ('eligible','not_eligible','not_decided') AND (outcome='not_decided')=(disposition='not_concluded'));

            -- Moves the rules of the offline commands into functions that are given the identity, as in PacketEntry.
            DO $$
            DECLARE f record; x record; v_old text; v_new text; edit text[]; v_extra text;
            BEGIN
                FOR f IN SELECT p.oid,p.proname::text AS name,pg_get_function_arguments(p.oid) AS args,
                        array_to_string(p.proargnames,',') AS passed
                    FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname IN (
                        'eisc_record_evaluation_team','eisc_record_evaluation_access','eisc_record_family_assessment_choice',
                        'eisc_record_evaluation_domain_evidence','eisc_record_evaluation_source_evidence','eisc_record_evaluation_team_conclusion')
                LOOP
                    v_new:=pg_get_functiondef(f.oid);
                    v_extra:='';
                    FOREACH edit SLICE 1 IN ARRAY ARRAY[
                        ARRAY['FUNCTION public\.'||f.name||'\(','FUNCTION public.'||f.name||'_apply(m public.mde_packet_principal, '],
                        ARRAY['m public\.mde_packet_principal%ROWTYPE;',''],
                        ARRAY[' SECURITY DEFINER\n',''],
                        ARRAY[' SET "eisc\.agency_id" TO ''''\n',''],
                        ARRAY['_context\(\s*p_case,','_context(m,p_case,']] LOOP
                        v_old:=v_new;
                        v_new:=regexp_replace(v_old,edit[1],edit[2]);
                        IF v_new=v_old THEN RAISE EXCEPTION '% has an unexpected definition: %',f.name,edit[1]; END IF;
                    END LOOP;
                    FOR x IN SELECT * FROM (VALUES
                        ('eisc_record_evaluation_team_conclusion','p_finding text)','p_finding text, p_outcome text)'),
                        ('eisc_record_evaluation_team_conclusion','''not_concluded'')','''not_concluded'')
                            OR p_outcome IS NOT NULL AND (p_outcome NOT IN (''eligible'',''not_eligible'',''not_decided'')
                                OR (p_outcome=''not_decided'')<>(p_disposition=''not_concluded''))'),
                        ('eisc_record_evaluation_team_conclusion','AND saved.finding=btrim(p_finding)',
                            'AND saved.finding=btrim(p_finding) AND saved.outcome IS NOT DISTINCT FROM p_outcome'),
                        ('eisc_record_evaluation_team_conclusion','btrim(p_finding),checked_at);','btrim(p_finding),checked_at,p_outcome);'),
                        ('eisc_record_evaluation_team_conclusion','''disposition'',p_disposition,','''disposition'',p_disposition,''outcome'',p_outcome,'),
                        -- A source that nobody measured has no instrument.
                        ('eisc_record_evaluation_source_evidence','p_source_kind=''measurement'' AND (','p_source_kind=''measurement'' AND p_disposition<>''not_assessed'' AND (')
                        ) v(name,old_text,new_text) WHERE v.name=f.name LOOP
                        v_old:=v_new;
                        v_new:=replace(v_old,x.old_text,x.new_text);
                        IF length(v_new)-length(v_old)<>length(x.new_text)-length(x.old_text)
                        THEN RAISE EXCEPTION '% has an unexpected definition: %',f.name,x.old_text; END IF;
                        v_extra:=CASE WHEN f.name LIKE '%\_conclusion' THEN ',NULL' ELSE '' END;
                    END LOOP;
                    EXECUTE v_new;
                    EXECUTE format('CREATE OR REPLACE FUNCTION public.%I(%s) RETURNS text LANGUAGE sql SECURITY DEFINER
                        SET search_path=pg_catalog,public,pg_temp SET "eisc.agency_id"='''' AS %L',f.name,f.args,
                        format('SELECT public.%I(public.eisc_evidence_operator_identity(),%s%s)',f.name||'_apply',f.passed,v_extra));
                END LOOP;
            END $$;

            -- Whether this account belongs to a person of the current evaluation team.
            CREATE FUNCTION eisc_finding_on_team(p_agency text,p_case text,p_account text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.evaluation_team_record t CROSS JOIN LATERAL jsonb_each(t.person_bindings) b
                    JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=p_account AND u.person_id=b.value->>'personId'
                    WHERE t.agency_id=p_agency AND t.case_id=p_case AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s
                        WHERE s.agency_id=t.agency_id AND s.previous_id=t.document_id));
            $$;

            -- Nobody judges the findings of their own team, with whichever account.
            CREATE FUNCTION eisc_guard_evaluation_finding()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF public.eisc_finding_on_team(NEW.agency_id,NEW.case_id,NEW.reviewer_id)
                THEN RAISE EXCEPTION 'Independent person required' USING ERRCODE='42501'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER evaluation_domain_independent_review BEFORE INSERT ON evaluation_domain_evidence
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_evaluation_finding();
            CREATE TRIGGER evaluation_source_independent_review BEFORE INSERT ON evaluation_source_evidence
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_evaluation_finding();
            CREATE TRIGGER evaluation_conclusion_independent_review BEFORE INSERT ON evaluation_team_conclusion
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_evaluation_finding();

            -- A team counts while its plan is the newest one and every member keeps the case, the role and the identity.
            CREATE FUNCTION eisc_finding_team_current(p_agency text,p_document text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.evaluation_team_record t WHERE t.agency_id=p_agency AND t.document_id=p_document
                    AND public.eisc_packet_reviewer_current(t.agency_id,t.case_id,t.reviewer_id,false)
                    AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=t.agency_id AND s.previous_id=t.document_id)
                    AND NOT EXISTS (SELECT 1 FROM jsonb_each(t.person_bindings) b WHERE NOT EXISTS (
                        SELECT 1 FROM public.user_account u JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        JOIN public.assignment x ON x.agency_id=u.agency_id AND x.id=b.value->>'assignmentId' AND x.agency_user_id=u.id
                        WHERE u.agency_id=t.agency_id AND u.id=b.key AND u.person_id=b.value->>'personId' AND u.disabled_at IS NULL
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'evaluator'=ANY(u.roles)
                          AND p.verified_identity AND p.kind='staff' AND x.case_id=t.case_id AND x.role='evaluator' AND x.scope='evaluation'
                          AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))));
            $$;

            CREATE FUNCTION eisc_finding_areas() RETURNS TABLE(area text,kind text)
            LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                VALUES ('team','evaluation_team_plan'),('access','evaluation_access_plan'),('familyChoice','mde_family_assessment'),('report','mde_report');
            $$;

            -- What a supervisor recorded from one version of a document.
            CREATE FUNCTION eisc_finding_saved(p_agency text,p_area text,p_document text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT CASE p_area
                    WHEN 'team' THEN (SELECT jsonb_build_object('disciplines',t.required_disciplines,
                            'members',(SELECT jsonb_agg(jsonb_build_object('accountId',x->>'actorId','discipline',x->>'discipline',
                                'qualification',x->>'qualificationReference') ORDER BY x->>'actorId') FROM jsonb_array_elements(t.members) x),
                            'finding',t.finding,'by',t.reviewer_id,'at',t.created_at,'current',public.eisc_finding_team_current(p_agency,p_document))
                        FROM public.evaluation_team_record t WHERE t.agency_id=p_agency AND t.document_id=p_document)
                    WHEN 'access' THEN (SELECT jsonb_build_object('teamDocumentId',x.team_document_id,'plan',x.plan,'finding',x.finding,
                            'by',x.reviewer_id,'at',x.created_at,'teamCurrent',public.eisc_finding_team_current(p_agency,x.team_document_id))
                        FROM public.evaluation_access_record x WHERE x.agency_id=p_agency AND x.document_id=p_document)
                    WHEN 'familyChoice' THEN (SELECT jsonb_build_object('choice',x.choice,'finding',x.finding,'by',x.reviewer_id,'at',x.created_at)
                        FROM public.evaluation_family_choice x WHERE x.agency_id=p_agency AND x.document_id=p_document)
                    ELSE jsonb_build_object(
                        'domains',(SELECT coalesce(jsonb_agg(jsonb_build_object('name',x.domain,'disposition',x.disposition,'finding',x.finding,
                                'by',x.reviewer_id,'at',x.created_at) ORDER BY x.domain),'[]'::jsonb)
                            FROM public.evaluation_domain_evidence x WHERE x.agency_id=p_agency AND x.report_document_id=p_document),
                        'sources',(SELECT coalesce(jsonb_agg(jsonb_build_object('name',x.source_kind,'disposition',x.disposition,'finding',x.finding,
                                'instrument',x.detail->>'instrument','unit',x.detail->>'unit','by',x.reviewer_id,'at',x.created_at) ORDER BY x.source_kind),'[]'::jsonb)
                            FROM public.evaluation_source_evidence x WHERE x.agency_id=p_agency AND x.report_document_id=p_document),
                        'conclusion',(SELECT jsonb_build_object('outcome',x.outcome,'disposition',x.disposition,'finding',x.finding,
                                'by',x.reviewer_id,'at',x.created_at,'teamCurrent',public.eisc_finding_team_current(p_agency,x.team_document_id))
                            FROM public.evaluation_team_conclusion x WHERE x.agency_id=p_agency AND x.report_document_id=p_document))
                    END;
            $$;

            CREATE FUNCTION eisc_finding_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',me.is_open,'reviews',me.reviews,
                    'candidates',CASE WHEN me.reviews THEN (SELECT coalesce(jsonb_agg(jsonb_build_object('accountId',u.id,'problem',
                            CASE WHEN u.person_id=me.person THEN 'same_person' WHEN NOT p.verified_identity OR p.kind<>'staff' THEN 'identity' END)
                            ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=c.agency_id AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                          AND 'evaluator'=ANY(u.roles) AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=u.agency_id AND x.case_id=c.id
                            AND x.agency_user_id=u.id AND x.role='evaluator' AND x.scope='evaluation' AND x."start"<=clock_timestamp()
                            AND (x."end" IS NULL OR x."end">clock_timestamp()))) ELSE '[]'::jsonb END)
                    || (SELECT jsonb_object_agg(f.area,jsonb_build_object('restricted',NOT seen.allowed,
                        'versions',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',d.id,'filedAt',d.created_at,'replaced',next.replaced,
                                'status',coalesce(r.decision,'waiting'),'verifiedBy',r.reviewer_id,
                                'reviewerCurrent',public.eisc_packet_reviewer_current(c.agency_id,c.id,r.reviewer_id,k.consent),
                                'canRecord',me.is_open AND me.reviews AND (NOT k.consent OR me.reviews_consent) AND NOT next.replaced
                                    AND r.decision='verified' IS TRUE AND r.reviewer_id=p_actor
                                    AND (f.area<>'report' OR NOT public.eisc_finding_on_team(c.agency_id,c.id,p_actor)),
                                'record',public.eisc_finding_saved(c.agency_id,f.area,d.id)) ORDER BY d.created_at DESC,d.id),'[]'::jsonb)
                            FROM public.mde_packet_intake d LEFT JOIN public.mde_packet_review r ON r.agency_id=d.agency_id AND r.intake_id=d.id
                            CROSS JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM public.mde_packet_intake s
                                WHERE s.agency_id=d.agency_id AND s.previous_id=d.id) AS replaced) next
                            WHERE d.agency_id=c.agency_id AND d.case_id=c.id AND d.kind=f.kind AND seen.allowed)))
                        FROM public.eisc_finding_areas() f JOIN public.eisc_packet_kinds() k ON k.kind=f.kind
                        CROSS JOIN LATERAL (SELECT NOT k.consent OR me.files_consent OR me.reviews_consent AS allowed) seen)
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN LATERAL public.eisc_packet_access(p_agency,p_actor,p_case) me
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            -- The verified documents that still wait for this supervisor to record what they show.
            CREATE FUNCTION eisc_finding_waiting(p_agency text,p_actor text,p_case text)
            RETURNS bigint LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT count(*) FROM jsonb_each(public.eisc_finding_view(p_agency,p_actor,p_case)) x
                CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(x.value)='object' THEN x.value->'versions' ELSE '[]'::jsonb END) v
                WHERE (v->>'canRecord')::boolean AND CASE WHEN x.key='report'
                    THEN jsonb_array_length(v->'record'->'domains')<5 OR jsonb_array_length(v->'record'->'sources')<4 OR v->'record'->'conclusion'='null'::jsonb
                    ELSE v->'record'='null'::jsonb END;
            $$;

            CREATE FUNCTION eisc_finding_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record;
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                IF NOT me.evaluates AND NOT me.reviews THEN RAISE EXCEPTION 'Evaluation access required' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_finding_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_finding_code(p_message text)
            RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT CASE
                    WHEN p_message LIKE 'Immutable % differs' THEN 'finding_recorded'
                    WHEN p_message='Current distinct assigned evaluator identities required' THEN 'finding_member_ineligible'
                    WHEN p_message='Explicit covered disciplines and distinct members required' THEN 'finding_team_incomplete'
                    WHEN p_message='Current independently reviewed team required' THEN 'finding_team_missing'
                    WHEN p_message IN ('Unsupported access disposition','Invalid access evidence field','Explicit access evidence fields required')
                        THEN 'finding_access_incomplete'
                    WHEN p_message LIKE 'Current %reviewed % required' THEN 'finding_document_changed'
                    ELSE p_message END;
            $$;

            -- Records what a verified document shows. Saving the same content again changes nothing, and other
            -- content needs a new version of the document.
            CREATE FUNCTION eisc_finding_record(p_actor text,p_case text,p_area text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); m public.mde_packet_principal:=public.eisc_evidence_browser_identity(p_actor);
                me record; x jsonb; v_id text:=p_body->>'documentId'; v_hash text; v_message text; v_finding text:=p_body->>'finding';
            BEGIN
                SELECT * INTO me FROM public.eisc_packet_access(a,p_actor,p_case);
                SELECT b.hash INTO v_hash FROM public.mde_packet_intake d
                    JOIN public.mde_packet_review r ON r.agency_id=d.agency_id AND r.intake_id=d.id
                    JOIN public.blob b ON b.agency_id=d.agency_id AND b.id=d.blob_id
                    JOIN public.eisc_finding_areas() f ON f.kind=d.kind JOIN public.eisc_packet_kinds() k ON k.kind=d.kind
                    WHERE d.agency_id=a AND d.case_id=p_case AND d.id=v_id AND r.decision='verified' AND r.reviewer_id=p_actor
                      AND f.area=CASE WHEN p_area IN ('domains','sources','conclusion') THEN 'report' ELSE p_area END
                      AND (NOT k.consent OR me.reviews_consent);
                IF NOT FOUND OR NOT me.reviews THEN RAISE EXCEPTION 'Only the supervisor who verified it' USING ERRCODE='42501'; END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF p_area IN ('domains','sources') AND (coalesce(jsonb_typeof(p_body->'items'),'')<>'array'
                    OR jsonb_array_length(p_body->'items') NOT BETWEEN 1 AND 5)
                THEN RAISE EXCEPTION 'Invalid findings' USING ERRCODE='22023'; END IF;
                BEGIN
                    IF p_area='team' THEN
                        PERFORM public.eisc_record_evaluation_team_apply(m,p_case,v_id,v_hash,p_body->'disciplines',
                            (SELECT jsonb_agg(jsonb_build_object('actorId',y->>'accountId','discipline',y->>'discipline',
                                'qualificationReference',btrim(y->>'qualification')) ORDER BY y->>'accountId') FROM jsonb_array_elements(p_body->'members') y),v_finding);
                    ELSIF p_area='access' THEN
                        PERFORM public.eisc_record_evaluation_access_apply(m,p_case,v_id,p_body->>'teamDocumentId',v_hash,p_body->'plan',v_finding);
                    ELSIF p_area='familyChoice' THEN
                        PERFORM public.eisc_record_family_assessment_choice_apply(m,p_case,v_id,v_hash,coalesce(p_body->>'choice',''),v_finding);
                    ELSIF p_area='conclusion' THEN
                        PERFORM public.eisc_record_evaluation_team_conclusion_apply(m,p_case,v_id,p_body->>'teamDocumentId',v_hash,
                            coalesce(p_body->>'disposition',''),v_finding,coalesce(p_body->>'outcome',''));
                    ELSE
                        FOR x IN SELECT * FROM jsonb_array_elements(p_body->'items') LOOP
                            IF p_area='domains' THEN
                                PERFORM public.eisc_record_evaluation_domain_evidence_apply(m,p_case,v_id,v_hash,coalesce(x->>'name',''),
                                    coalesce(x->>'disposition',''),x->>'finding');
                            ELSE
                                PERFORM public.eisc_record_evaluation_source_evidence_apply(m,p_case,v_id,v_hash,coalesce(x->>'name',''),
                                    coalesce(x->>'disposition',''),x->>'finding',jsonb_strip_nulls(jsonb_build_object(
                                        'instrument',nullif(btrim(x->>'instrument'),''),'unit',nullif(btrim(x->>'unit'),''))));
                            END IF;
                        END LOOP;
                    END IF;
                EXCEPTION WHEN unique_violation OR check_violation OR insufficient_privilege THEN
                    GET STACKED DIAGNOSTICS v_message=MESSAGE_TEXT;
                    IF public.eisc_finding_code(v_message)=v_message THEN RAISE; END IF;
                    RAISE EXCEPTION '%',public.eisc_finding_code(v_message) USING ERRCODE='23514';
                END;
                RETURN public.eisc_finding_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_document_cases(text)'::regprocedure); v_new text;
            BEGIN
                v_new:=replace(v_old,'''names'',(SELECT count(*)','''findings'',public.eisc_finding_waiting(a,p_actor,c.id),''names'',(SELECT count(*)');
                IF length(v_new)-length(v_old)<>length('''findings'',public.eisc_finding_waiting(a,p_actor,c.id),')
                THEN RAISE EXCEPTION 'The document review list has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_finding\_%' OR p.proname LIKE 'eisc\_record\_%\_apply' OR p.proname='eisc_guard_evaluation_finding') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
