using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215150000_ReferralIdentityOperator")]
public sealed class ReferralIdentityOperator : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE referral_identity_scope (
                agency_id text NOT NULL, id text NOT NULL, evidence_id text NOT NULL,
                reviewer_id text NOT NULL, starts_at timestamptz NOT NULL,
                ends_at timestamptz NOT NULL, revoked_at timestamptz,
                created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,evidence_id) REFERENCES referral_admission_evidence(agency_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                CHECK (isfinite(starts_at) AND isfinite(ends_at) AND starts_at<ends_at)
            );
            ALTER TABLE referral_identity_scope ENABLE ROW LEVEL SECURITY;
            ALTER TABLE referral_identity_scope FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON referral_identity_scope
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE FUNCTION eisc_guard_identity_scope_change()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF OLD.revoked_at IS NOT NULL OR NEW.revoked_at IS NULL OR
                    (to_jsonb(OLD)-'revoked_at') IS DISTINCT FROM (to_jsonb(NEW)-'revoked_at')
                THEN RAISE EXCEPTION 'Identity review scope history is immutable' USING ERRCODE='23514'; END IF;
                NEW.revoked_at=clock_timestamp();
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER identity_scope_revoke_only BEFORE UPDATE ON referral_identity_scope
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_identity_scope_change();
            CREATE TRIGGER identity_scope_no_delete BEFORE DELETE ON referral_identity_scope
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER identity_scope_no_truncate BEFORE TRUNCATE ON referral_identity_scope
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON FUNCTION eisc_guard_identity_scope_change() FROM PUBLIC;
            ALTER TABLE referral_identity_review ADD COLUMN scope_id text;
            ALTER TABLE referral_identity_review ADD COLUMN request_id text;
            ALTER TABLE referral_identity_review ADD COLUMN request_hash text;
            ALTER TABLE referral_identity_review ADD CONSTRAINT identity_review_scope_fk
                FOREIGN KEY(agency_id,scope_id) REFERENCES referral_identity_scope(agency_id,id);
            ALTER TABLE referral_identity_review ADD CONSTRAINT identity_review_request_pair CHECK (
                (scope_id IS NULL AND request_id IS NULL AND request_hash IS NULL) OR
                (scope_id IS NOT NULL AND request_id IS NOT NULL AND request_hash IS NOT NULL AND
                 request_id ~ '^[0-9a-f]{32}$' AND request_hash ~ '^[0-9a-f]{64}$'));
            CREATE UNIQUE INDEX identity_review_request ON referral_identity_review(agency_id,request_id)
                WHERE request_id IS NOT NULL;
            -- A hold may record an incomplete identity; a verification never may.
            ALTER TABLE referral_identity_review ALTER COLUMN reviewed_birth_date DROP NOT NULL;
            ALTER TABLE referral_identity_review ADD CONSTRAINT identity_verified_birth CHECK (
                decision<>'verified' OR reviewed_birth_date IS NOT NULL);

            CREATE FUNCTION eisc_identity_review_target(p_evidence text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz;
                v_target jsonb; v_version integer; v_scope text;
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

                SELECT s.id INTO STRICT v_scope FROM public.referral_identity_scope s
                WHERE s.agency_id=m.agency_id AND s.evidence_id=p_evidence
                    AND s.reviewer_id=m.actor_id AND s.created_at<=v_now
                    AND s.starts_at<=v_now AND s.ends_at>v_now AND s.revoked_at IS NULL
                FOR SHARE;
                SELECT jsonb_build_object('evidenceId',e.id,'caseId',e.case_id,'childId',p.id,
                    'childName',p.display_name,'birthDate',p.birth_date,'verifiedIdentity',p.verified_identity,
                    'referralDate',e.referral_date,'sourceHash',b.hash,'sourceLength',b.length_bytes,
                    'sourceId',b.id,'sourceType',b.content_type,'scopeId',v_scope) INTO v_target
                FROM public.referral_admission_evidence e
                JOIN public.person p ON p.agency_id=e.agency_id AND p.id=e.child_id
                JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                WHERE e.agency_id=m.agency_id AND e.id=p_evidence AND e.coordinator_id<>m.actor_id
                    AND e.created_at<=v_now AND p.kind='child' AND b.bucket='originals'
                    AND b.superseded_at IS NULL
                    AND NOT EXISTS (SELECT 1 FROM public.referral_admission_receipt r
                        WHERE r.agency_id=e.agency_id AND r.evidence_id=e.id)
                FOR SHARE OF e,p,b;
                IF v_target IS NULL THEN RAISE EXCEPTION 'Referral unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(version),0) INTO v_version FROM public.referral_identity_review
                WHERE agency_id=m.agency_id AND evidence_id=p_evidence;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',v_target,
                    'targetHash',encode(sha256(convert_to(v_target::text,'UTF8')),'hex'),'reviewVersion',v_version);
            EXCEPTION WHEN no_data_found OR too_many_rows THEN
                RAISE EXCEPTION 'Exact active referral review scope required' USING ERRCODE='42501';
            END;
            $$;
            CREATE FUNCTION eisc_identity_review_audit(p_agency text,p_actor text,p_action text,p_id text,p_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,
                    "at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',p_action,
                    'referral_identity_review',p_id,clock_timestamp(),p_hash,p_actor,clock_timestamp());
            $$;
            CREATE FUNCTION eisc_identity_review_source(p_evidence text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id='' AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_identity_review_target(p_evidence);
                PERFORM public.eisc_identity_review_audit(v->>'agency',v->>'actor','read_identity_review_target',p_evidence,v->>'targetHash');
                RETURN v-'agency'-'actor';
            END;
            $$;
            CREATE FUNCTION eisc_identity_review_decide(p_evidence text,p_id text,p_expected integer,
                p_target_hash text,p_hash text,p_length bigint,p_media text,p_decision text,p_number text,
                p_peers jsonb,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id='' SET TimeZone='UTC' AS $$
            DECLARE v jsonb; t jsonb; a text; actor text; request_digest text; source public.blob%ROWTYPE;
                retained public.referral_identity_review%ROWTYPE; blob_key text;
            BEGIN
                v:=public.eisc_identity_review_target(p_evidence); t:=v->'target';
                a:=v->>'agency'; actor:=v->>'actor';
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_decision IS NULL OR p_decision NOT IN ('verified','hold')
                    OR p_peers IS NULL OR jsonb_typeof(p_peers)<>'object' OR length(p_peers::text)>16000
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                    OR (p_decision='verified' AND (p_number IS NULL OR p_number !~ '^[A-Z0-9][A-Z0-9-]{0,99}$'
                        OR (t->>'verifiedIdentity')::boolean IS DISTINCT FROM true OR t->>'birthDate' IS NULL
                        OR (t->>'birthDate')::date>(t->>'referralDate')::date))
                    OR (p_decision='hold' AND (p_number IS NOT NULL OR p_peers<>'{}'::jsonb))
                THEN RAISE EXCEPTION 'Invalid independent identity review' USING ERRCODE='22023'; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_each(p_peers) k WHERE length(k.key) NOT BETWEEN 1 AND 200
                    OR jsonb_typeof(k.value)<>'string' OR (k.value#>>'{}') !~ '^[A-Z0-9][A-Z0-9-]{0,99}$')
                THEN RAISE EXCEPTION 'Invalid distinct identity references' USING ERRCODE='22023'; END IF;
                request_digest:=encode(sha256(convert_to(jsonb_build_object('target',p_target_hash,'actor',actor,
                    'id',p_id,'expected',p_expected,'hash',p_hash,'length',p_length,'media',p_media,
                    'decision',p_decision,'number',p_number,'peers',p_peers,'finding',btrim(p_finding))::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.referral_identity_review WHERE agency_id=a AND request_id=p_id;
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
                    blob_key:='identity-review-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,blob_key,'originals',p_hash,p_length,p_media,actor,clock_timestamp());
                END IF;
                INSERT INTO public.referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,
                    decision,reviewed_name,reviewed_birth_date,ei_number,distinct_peers,finding,scope_id,request_id,request_hash)
                VALUES(a,p_evidence,p_expected+1,actor,blob_key,p_decision,t->>'childName',(t->>'birthDate')::date,
                    p_number,p_peers,btrim(p_finding),t->>'scopeId',p_id,request_digest);
                PERFORM public.eisc_identity_review_audit(a,actor,'identity_review_'||p_decision,p_id,request_digest);
                RETURN p_id;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_identity_review_target(text),eisc_identity_review_audit(text,text,text,text,text),
                eisc_identity_review_source(text),eisc_identity_review_decide(text,text,integer,text,text,bigint,text,text,text,jsonb,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Referral identity review history must be retained.");
}
