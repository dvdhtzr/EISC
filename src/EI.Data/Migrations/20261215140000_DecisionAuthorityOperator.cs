using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215140000_DecisionAuthorityOperator")]
public sealed class DecisionAuthorityOperator : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE decision_authority_review ADD COLUMN request_id text;
            ALTER TABLE decision_authority_review ADD COLUMN request_hash text;
            ALTER TABLE decision_authority_review ADD CONSTRAINT decision_review_request_pair CHECK (
                (request_id IS NULL AND request_hash IS NULL) OR
                (request_id IS NOT NULL AND request_hash IS NOT NULL AND
                 request_id ~ '^[0-9a-f]{32}$' AND request_hash ~ '^[0-9a-f]{64}$'));
            CREATE UNIQUE INDEX decision_review_request ON decision_authority_review(agency_id,request_id)
                WHERE request_id IS NOT NULL;

            CREATE FUNCTION eisc_decision_review_target(p_case text,p_person text,p_service text,p_purpose text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz; v_target jsonb; v_version integer;
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname=session_user
                      AND rolcanlogin AND NOT rolsuper
                      AND NOT rolcreatedb AND NOT rolcreaterole
                      AND NOT rolbypassrls AND NOT rolreplication)
                OR NOT pg_has_role(
                    session_user,'eisc_packet_operator','MEMBER')
                OR pg_has_role(
                    session_user,'eisc_runtime','MEMBER')
                THEN
                    RAISE EXCEPTION 'Independent operator required'
                        USING ERRCODE='42501';
                END IF;

                SELECT * INTO m
                FROM public.mde_packet_principal
                WHERE login_name=session_user AND revoked_at IS NULL;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active operator binding required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM set_config('eisc.agency_id',m.agency_id,true);

                PERFORM pg_advisory_xact_lock(
                    hashtextextended('eisc:history:'||m.agency_id,0));

                PERFORM pg_advisory_xact_lock(
                    hashtextextended('eisc:browser-auth:'||m.agency_id,0));

                v_now:=clock_timestamp();

                PERFORM 1 FROM public.mde_packet_principal p
                WHERE p.login_name=session_user
                  AND p.agency_id=m.agency_id
                  AND p.actor_id=m.actor_id
                  AND p.revoked_at IS NULL
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Operator binding invalidated'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.user_account u
                WHERE u.agency_id=m.agency_id
                  AND u.id=m.actor_id
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND 'supervisor'=ANY(u.roles)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active supervisor required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.assignment a
                WHERE a.agency_id=m.agency_id
                  AND a.case_id=p_case
                  AND a.agency_user_id=m.actor_id
                  AND a.role='supervisor'
                  AND a.scope='documents_review'
                  AND a.created_at<=v_now
                  AND a."start"<=v_now
                  AND (a."end" IS NULL OR a."end">v_now)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Explicit document review scope required'
                        USING ERRCODE='42501';
                END IF;

                IF p_purpose IS NULL OR length(btrim(p_purpose)) NOT BETWEEN 1 AND 200
                    OR p_purpose<>btrim(p_purpose)
                THEN RAISE EXCEPTION 'Exact review purpose required' USING ERRCODE='22023'; END IF;
                SELECT jsonb_build_object('caseId',c.id,'childId',c.child_id,
                    'childName',child.display_name,'childBirthDate',child.birth_date,
                    'personId',p.id,'personName',p.display_name,'personKind',p.kind,
                    'serviceId',s.id,'discipline',s.discipline,'planId',s.plan_id,
                    'planVersion',s.plan_version,'purpose',p_purpose) INTO v_target
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.person p ON p.agency_id=c.agency_id AND p.id=p_person
                JOIN public.service s ON s.agency_id=c.agency_id AND s.case_id=c.id AND s.id=p_service
                JOIN public.user_account u ON u.agency_id=c.agency_id AND u.id=m.actor_id
                WHERE c.agency_id=m.agency_id AND c.id=p_case AND c.status='open'
                    AND p.verified_identity AND p.kind<>'child' AND u.person_id<>p.id
                    -- Establish a case-specific link before exposing person details.
                    AND (EXISTS (SELECT 1 FROM public.case_document_evidence e
                        JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                        WHERE e.agency_id=c.agency_id AND e.case_id=c.id AND e.kind='consent'
                        AND e.payload->>'signer_id'=p.id AND e.payload->>'service_id'=s.id
                        AND e.payload->>'purpose'=p_purpose AND b.bucket='originals' AND b.superseded_at IS NULL)
                      OR EXISTS (SELECT 1 FROM public.decision_authority_review r
                        WHERE r.agency_id=c.agency_id AND r.case_id=c.id AND r.person_id=p.id
                        AND r.service_id=s.id AND r.purpose=p_purpose))
                    AND NOT EXISTS (SELECT 1 FROM public.assignment a WHERE a.agency_id=m.agency_id
                        AND a.case_id=p_case AND a.agency_user_id=m.actor_id AND a.role='coordinator'
                        AND a.scope='events' AND a."start"<=v_now AND (a."end" IS NULL OR a."end">v_now))
                FOR SHARE OF c,child,p,s,u;
                IF NOT FOUND THEN RAISE EXCEPTION 'Independent review target unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(version),0) INTO v_version FROM public.decision_authority_review
                    WHERE agency_id=m.agency_id AND case_id=p_case AND person_id=p_person
                      AND service_id=p_service AND purpose=p_purpose;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',v_target,
                    'targetHash',encode(sha256(convert_to(v_target::text,'UTF8')),'hex'),'reviewVersion',v_version);
            END;
            $$;
            CREATE FUNCTION eisc_decision_review_audit(p_agency text,p_actor text,p_action text,p_id text,p_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,
                    "at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',p_action,
                    'decision_authority_review',p_id,clock_timestamp(),p_hash,p_actor,clock_timestamp());
            $$;
            CREATE FUNCTION eisc_decision_review_source(p_case text,p_person text,p_service text,p_purpose text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id='' AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_decision_review_target(p_case,p_person,p_service,p_purpose);
                PERFORM public.eisc_decision_review_audit(v->>'agency',v->>'actor','read_decision_review_target',p_case,v->>'targetHash');
                RETURN v-'agency'-'actor';
            END;
            $$;
            CREATE FUNCTION eisc_decision_review_decide(p_case text,p_person text,p_service text,p_purpose text,
                p_id text,p_expected integer,p_target_hash text,p_hash text,p_length bigint,p_media text,
                p_relationship text,p_decision text,p_from timestamptz,p_to timestamptz,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id='' SET TimeZone='UTC' AS $$
            DECLARE v jsonb; a text; actor text; request_digest text; source public.blob%ROWTYPE;
                retained public.decision_authority_review%ROWTYPE; blob_key text;
            BEGIN
                v:=public.eisc_decision_review_target(p_case,p_person,p_service,p_purpose);
                a:=v->>'agency'; actor:=v->>'actor';
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_relationship IS NULL OR p_relationship NOT IN ('parent','guardian','foster_caregiver','other_caregiver','authorized_representative','unknown')
                    OR p_decision IS NULL OR p_decision NOT IN ('authorized','hold','revoked')
                    OR (p_decision='authorized' AND p_relationship='unknown')
                    OR p_from IS NULL OR NOT isfinite(p_from) OR (p_to IS NOT NULL AND (NOT isfinite(p_to) OR p_to<=p_from))
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid independent decision review' USING ERRCODE='22023'; END IF;
                request_digest:=encode(sha256(convert_to(jsonb_build_object('target',p_target_hash,'actor',actor,
                    'id',p_id,'expected',p_expected,'hash',p_hash,'length',p_length,'media',p_media,
                    'relationship',p_relationship,'decision',p_decision,'from',p_from,'to',p_to,'finding',btrim(p_finding))::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.decision_authority_review WHERE agency_id=a AND request_id=p_id;
                IF FOUND THEN
                    IF retained.request_hash=request_digest THEN RETURN retained.request_id; END IF;
                    RAISE EXCEPTION 'Conflicting review request' USING ERRCODE='23505';
                END IF;
                IF (v->>'reviewVersion')::integer<>p_expected THEN RAISE EXCEPTION 'Review version changed' USING ERRCODE='23514'; END IF;
                SELECT * INTO source FROM public.blob WHERE agency_id=a AND bucket='originals' AND hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'Original source requires review' USING ERRCODE='23514'; END IF;
                    blob_key:=source.id;
                ELSE
                    blob_key:='decision-review-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,blob_key,'originals',p_hash,p_length,p_media,actor,clock_timestamp());
                END IF;
                INSERT INTO public.decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,
                    relationship,decision,effective_from,effective_to,reviewer_id,blob_id,finding,request_id,request_hash)
                VALUES(a,p_case,p_person,p_service,p_purpose,p_expected+1,p_relationship,p_decision,p_from,p_to,
                    actor,blob_key,btrim(p_finding),p_id,request_digest);
                PERFORM public.eisc_decision_review_audit(a,actor,'decision_review_'||p_decision,p_id,request_digest);
                RETURN p_id;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_decision_review_target(text,text,text,text),
                eisc_decision_review_audit(text,text,text,text,text),eisc_decision_review_source(text,text,text,text),
                eisc_decision_review_decide(text,text,text,text,text,integer,text,text,bigint,text,text,text,timestamptz,timestamptz,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Decision authority review history must be retained.");
}
