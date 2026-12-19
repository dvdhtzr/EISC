using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215080000_PaponeSigningEvidence")]
public sealed class PaponeSigningEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- External receipt review is not an electronic signature operation.
            CREATE TABLE papone_signing_review (
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                target_event_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                target_hash text NOT NULL CHECK (target_hash ~ '^[0-9a-f]{64}$'),
                blob_id text NOT NULL,
                source_hash text NOT NULL CHECK (source_hash ~ '^[0-9a-f]{64}$'),
                reviewer_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('verified','rejected')),
                finding text NOT NULL CHECK (char_length(finding) BETWEEN 12 AND 500),
                signer_id text,
                signed_at timestamptz,
                signing_system text,
                receipt_reference text,
                policy_id text,
                policy_version integer,
                request_hash text NOT NULL CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,target_event_id,version),
                FOREIGN KEY (agency_id,case_id,target_event_id)
                    REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY (agency_id,blob_id) REFERENCES blob(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,signer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,policy_id,policy_version)
                    REFERENCES policy_rule(agency_id,id,version),
                CHECK ((decision='verified' AND signer_id IS NOT NULL
                    AND signed_at IS NOT NULL AND isfinite(signed_at)
                    AND signing_system IS NOT NULL AND receipt_reference IS NOT NULL
                    AND policy_id IS NOT NULL AND policy_version IS NOT NULL)
                    OR (decision='rejected' AND signer_id IS NULL
                    AND signed_at IS NULL AND signing_system IS NULL
                    AND receipt_reference IS NULL AND policy_id IS NULL
                    AND policy_version IS NULL))
            );
            ALTER TABLE papone_signing_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE papone_signing_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON papone_signing_review
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON papone_signing_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON papone_signing_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_papone_signing_target(p_case text,p_target text)
            RETURNS jsonb LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            SET TimeZone='UTC'
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                v_now timestamptz;
                v_target jsonb;
                v_version integer;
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

                SELECT jsonb_build_object(
                    'caseId',e.case_id,'targetEventId',e.id,
                    'authorId',e.author_id,'record',to_jsonb(e)) INTO v_target
                FROM public.event e
                JOIN public."case" c ON c.agency_id=e.agency_id AND c.id=e.case_id
                WHERE e.agency_id=m.agency_id AND e.case_id=p_case AND e.id=p_target
                  AND c.status='open' AND e.papone_json IS NOT NULL
                  AND e.author_id<>m.actor_id
                  AND e.st_known_at<=v_now AND e.bt_effective_at<=v_now
                  AND NOT EXISTS (SELECT 1 FROM public.event s
                      WHERE s.agency_id=e.agency_id AND s.case_id=e.case_id
                        AND s.prev_event_id=e.id AND s.st_known_at<=v_now)
                FOR SHARE OF e,c;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Independent current PAPONE note required'
                        USING ERRCODE='42501';
                END IF;
                SELECT COALESCE(max(version),0) INTO v_version
                FROM public.papone_signing_review
                WHERE agency_id=m.agency_id AND target_event_id=p_target;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,
                    'target',v_target,'targetHash',encode(sha256(convert_to(
                        v_target::text,'UTF8')),'hex'),'reviewVersion',v_version);
            END;
            $$;

            CREATE FUNCTION eisc_papone_signing_audit(
                p_agency text,p_actor text,p_action text,p_id text,p_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp
            AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,
                    target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES (p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,
                    'coordination',p_action,'papone_signing_review',p_id,
                    clock_timestamp(),p_hash,p_actor,clock_timestamp())
            $$;

            CREATE FUNCTION eisc_papone_signing_source(p_case text,p_target text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id=''
            AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_papone_signing_target(p_case,p_target);
                PERFORM public.eisc_papone_signing_audit(v->>'agency',v->>'actor',
                    'read_papone_signing_target',p_target,v->>'targetHash');
                RETURN v-'agency'-'actor';
            END;
            $$;

            CREATE FUNCTION eisc_papone_signing_decide(
                p_case text,p_target text,p_id text,p_expected integer,
                p_target_hash text,p_hash text,p_length bigint,p_media text,
                p_decision text,p_finding text,p_receipt_note_hash text,
                p_signer text,p_signed timestamptz,p_system text,
                p_receipt text,p_policy text,p_policy_version integer)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id=''
            SET TimeZone='UTC'
            AS $$
            DECLARE
                v jsonb;
                v_agency text;
                v_actor text;
                v_now timestamptz;
                v_day date;
                v_signed_day date;
                v_zone text;
                v_request text;
                v_blob public.blob%ROWTYPE;
                v_retained public.papone_signing_review%ROWTYPE;
                v_blob_id text;
            BEGIN
                v:=public.eisc_papone_signing_target(p_case,p_target);
                v_agency:=v->>'agency'; v_actor:=v->>'actor';
                v_now:=clock_timestamp();
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$'
                    OR p_expected IS NULL OR p_expected<0
                    OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                    OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_decision IS NULL OR p_decision NOT IN ('verified','rejected')
                    OR p_finding IS NULL OR char_length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid independent review' USING ERRCODE='22023'; END IF;

                IF p_decision='verified' THEN
                    IF p_receipt_note_hash IS DISTINCT FROM p_target_hash
                       OR p_signer IS DISTINCT FROM (v->'target'->>'authorId')
                       OR NULLIF(v->'target'->'record'->'papone_json'->>'authorName','') IS NULL
                       OR p_signed IS NULL OR NOT isfinite(p_signed)
                       OR p_signed<(v->'target'->'record'->>'created_at')::timestamptz
                       OR p_signed>v_now OR p_system IS NULL
                       OR char_length(btrim(p_system)) NOT BETWEEN 1 AND 100
                       OR p_receipt IS NULL OR char_length(btrim(p_receipt)) NOT BETWEEN 1 AND 200
                       OR p_policy IS NULL OR p_policy_version IS NULL OR p_policy_version<1
                    THEN RAISE EXCEPTION 'Receipt must match exact note, author and actual signing time'
                        USING ERRCODE='23514'; END IF;
                    SELECT iana_tz INTO v_zone FROM public.agency WHERE id=v_agency;
                    v_day:=(v_now AT TIME ZONE v_zone)::date;
                    v_signed_day:=(p_signed AT TIME ZONE v_zone)::date;
                    -- Explicit agency policy, effective on signing and review dates.
                    -- A later effective policy version cannot be bypassed by choosing an old one.
                    IF NOT EXISTS (SELECT 1 FROM public.policy_rule r
                        WHERE r.agency_id=v_agency AND r.id=p_policy
                          AND r.version=p_policy_version AND r.activity='papone_external_signing'
                          AND r.created_at<=p_signed AND r.effective_from<=v_signed_day
                          AND (r.effective_to IS NULL OR r.effective_to>=v_day)
                          AND r.rule_json @> jsonb_build_object('approved',true,'system',p_system)
                          AND NOT EXISTS (SELECT 1 FROM public.policy_rule newer
                              WHERE newer.agency_id=r.agency_id AND newer.id=r.id
                                AND newer.version>r.version AND newer.created_at<=v_now
                                AND newer.effective_from<=v_day))
                    THEN RAISE EXCEPTION 'Approved signing route required' USING ERRCODE='42501'; END IF;
                    -- A single receipt or source cannot establish signatures on different notes.
                    IF EXISTS (SELECT 1 FROM public.papone_signing_review r
                        WHERE r.agency_id=v_agency AND r.decision='verified'
                          AND r.target_event_id<>p_target
                          AND (r.source_hash=p_hash OR (r.signing_system=p_system AND r.receipt_reference=p_receipt)))
                    THEN RAISE EXCEPTION 'Receipt already bound to a different note' USING ERRCODE='23514'; END IF;
                ELSIF p_receipt_note_hash IS NOT NULL OR p_signer IS NOT NULL OR p_signed IS NOT NULL
                      OR p_system IS NOT NULL OR p_receipt IS NOT NULL OR p_policy IS NOT NULL
                      OR p_policy_version IS NOT NULL
                THEN RAISE EXCEPTION 'Rejected evidence cannot establish signing metadata' USING ERRCODE='23514';
                END IF;

                v_request:=encode(sha256(convert_to(jsonb_build_object(
                    'case',p_case,'target',p_target,'actor',v_actor,'id',p_id,
                    'expected',p_expected,'targetHash',p_target_hash,'sourceHash',p_hash,
                    'length',p_length,'media',p_media,'decision',p_decision,'finding',btrim(p_finding),
                    'signer',p_signer,'signedAt',p_signed,'system',p_system,'receipt',p_receipt,
                    'policy',p_policy,'policyVersion',p_policy_version)::text,'UTF8')),'hex');
                SELECT * INTO v_retained FROM public.papone_signing_review
                WHERE agency_id=v_agency AND id=p_id;
                IF FOUND THEN
                    IF v_retained.request_hash=v_request THEN RETURN v_retained.id; END IF;
                    RAISE EXCEPTION 'Conflicting review request' USING ERRCODE='23505';
                END IF;
                IF (v->>'reviewVersion')::integer<>p_expected THEN
                    RAISE EXCEPTION 'Review version changed' USING ERRCODE='23514'; END IF;
                SELECT * INTO v_blob FROM public.blob
                WHERE agency_id=v_agency AND bucket='originals' AND hash=p_hash;
                IF FOUND THEN
                    IF v_blob.superseded_at IS NOT NULL OR v_blob.length_bytes<>p_length
                       OR v_blob.content_type<>p_media
                    THEN RAISE EXCEPTION 'Original source requires review' USING ERRCODE='23514'; END IF;
                    v_blob_id:=v_blob.id;
                ELSE
                    v_blob_id:='papone-signing-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(v_agency,v_blob_id,'originals',p_hash,p_length,p_media,v_actor,v_now);
                END IF;
                INSERT INTO public.papone_signing_review(agency_id,id,case_id,target_event_id,
                    version,target_hash,blob_id,source_hash,reviewer_id,decision,finding,
                    signer_id,signed_at,signing_system,receipt_reference,policy_id,policy_version,request_hash,created_at)
                VALUES(v_agency,p_id,p_case,p_target,p_expected+1,p_target_hash,v_blob_id,p_hash,
                    v_actor,p_decision,btrim(p_finding),p_signer,p_signed,p_system,p_receipt,
                    p_policy,p_policy_version,v_request,v_now);
                PERFORM public.eisc_papone_signing_audit(v_agency,v_actor,
                    'papone_signing_review_'||p_decision,p_id,v_request);
                RETURN p_id;
            END;
            $$;
            REVOKE ALL ON papone_signing_review FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_papone_signing_target(text,text),
                eisc_papone_signing_audit(text,text,text,text,text),
                eisc_papone_signing_source(text,text),
                eisc_papone_signing_decide(text,text,text,integer,text,text,bigint,text,
                    text,text,text,text,timestamptz,text,text,text,integer) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Signing evidence history must be retained.");
}
