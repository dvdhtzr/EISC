using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214180000_StaffingEvidenceReview")]
public sealed class StaffingEvidenceReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE staffing_report_review (
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                target_event_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN (
                    'parent_signature','written_consent',
                    'projected_initiation','later_projection',
                    'device_applicability','delivery')),
                version integer NOT NULL CHECK (version>0),
                target_hash text NOT NULL
                    CHECK (target_hash ~ '^[0-9a-f]{64}$'),
                blob_id text NOT NULL,
                source_hash text NOT NULL
                    CHECK (source_hash ~ '^[0-9a-f]{64}$'),
                reviewer_id text NOT NULL,
                decision text NOT NULL
                    CHECK (decision IN ('verified','rejected')),
                finding text NOT NULL
                    CHECK (char_length(finding) BETWEEN 12 AND 500),
                request_hash text NOT NULL
                    CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,target_event_id,kind,version),
                FOREIGN KEY (agency_id,case_id,service_id)
                    REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY (agency_id,case_id,target_event_id)
                    REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY (agency_id,blob_id)
                    REFERENCES blob(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id)
            );

            ALTER TABLE staffing_report_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staffing_report_review FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON staffing_report_review
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON staffing_report_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON staffing_report_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            -- Reuse the individually bound offline principal.
            -- This is a distinct staffing review operation, not
            -- an evaluation-packet classification.

            CREATE FUNCTION eisc_staffing_review_target(
                p_case text,p_service text,p_target text,p_kind text)
            RETURNS jsonb
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                v_now timestamptz;
                v_report jsonb;
                v_author text;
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

                IF p_kind IS NULL OR p_kind NOT IN (
                    'parent_signature','written_consent',
                    'projected_initiation','later_projection',
                    'device_applicability','delivery')
                THEN
                    RAISE EXCEPTION 'Invalid staffing classification'
                        USING ERRCODE='22023';
                END IF;

                -- Timing originals may contain consent information.
                -- Do not infer permission from staffing scope alone.
                IF p_kind<>'delivery' THEN
                    PERFORM 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id
                      AND a.case_id=p_case
                      AND a.agency_user_id=m.actor_id
                      AND a.role='supervisor'
                      AND a.scope='consents'
                      AND a.created_at<=v_now
                      AND a."start"<=v_now
                      AND (a."end" IS NULL OR a."end">v_now)
                    FOR SHARE;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Separate consent scope required'
                            USING ERRCODE='42501';
                    END IF;
                END IF;

                PERFORM 1 FROM public."case" c
                JOIN public.service s
                  ON s.agency_id=c.agency_id AND s.case_id=c.id
                WHERE c.agency_id=m.agency_id
                  AND c.id=p_case AND c.status='open'
                  AND s.id=p_service
                  AND s.discipline<>'service_coordination'
                FOR SHARE OF c,s;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Service review scope denied'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind='delivery' THEN
                    SELECT r.result_json INTO v_report
                    FROM public.staffing_delivery_report r
                    WHERE r.agency_id=m.agency_id
                      AND r.case_id=p_case
                      AND r.service_id=p_service
                      AND r.evidence_event_id=p_target
                      AND r.created_at<=v_now
                      AND r.operation IN (
                          'reported_start','reported_resume');
                ELSE
                    SELECT r.result_json INTO v_report
                    FROM public.staffing_timing_report r
                    WHERE r.agency_id=m.agency_id
                      AND r.case_id=p_case
                      AND r.service_id=p_service
                      AND r.evidence_event_id=p_target
                      AND r.created_at<=v_now;

                    IF (CASE p_kind
                        WHEN 'parent_signature' THEN
                            v_report->'Anchors'->>'ParentSignatureOn' IS NULL
                        WHEN 'written_consent' THEN
                            v_report->'Anchors'->>'WrittenConsentOn' IS NULL
                        WHEN 'projected_initiation' THEN
                            v_report->'Anchors'->>'ProjectedInitiationOn' IS NULL
                        WHEN 'later_projection' THEN
                            v_report->'Anchors'->>'LaterProjectionOn' IS NULL
                        WHEN 'device_applicability' THEN
                            COALESCE(
                                v_report->'Anchors'->>'DeviceApplicability',
                                'unknown')='unknown'
                        ELSE true
                    END) THEN
                        RAISE EXCEPTION 'Reported anchor is not established'
                            USING ERRCODE='23514';
                    END IF;
                END IF;

                IF v_report IS NULL THEN
                    RAISE EXCEPTION 'Exact report unavailable'
                        USING ERRCODE='42501';
                END IF;

                SELECT e.author_id INTO v_author
                FROM public.event e
                WHERE e.agency_id=m.agency_id
                  AND e.case_id=p_case AND e.id=p_target
                  AND e.author_id<>m.actor_id
                  AND e.st_known_at<=v_now
                  AND e.bt_effective_at<=v_now
                  AND NOT EXISTS (
                    SELECT 1 FROM public.event successor
                    WHERE successor.agency_id=e.agency_id
                      AND successor.case_id=e.case_id
                      AND successor.prev_event_id=e.id
                      AND successor.st_known_at<=v_now);

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Independent current report required'
                        USING ERRCODE='42501';
                END IF;

                v_target:=jsonb_build_object(
                    'caseId',p_case,
                    'serviceId',p_service,
                    'targetEventId',p_target,
                    'classification',p_kind,
                    'reporterId',v_author,
                    'report',v_report);

                SELECT COALESCE(max(version),0) INTO v_version
                FROM public.staffing_report_review
                WHERE agency_id=m.agency_id
                  AND target_event_id=p_target AND kind=p_kind;

                RETURN jsonb_build_object(
                    'agency',m.agency_id,
                    'actor',m.actor_id,
                    'target',v_target,
                    'targetHash',encode(sha256(
                        convert_to(v_target::text,'UTF8')),'hex'),
                    'reviewVersion',v_version);
            END;
            $$;

            CREATE FUNCTION eisc_staffing_review_audit(
                p_agency text,p_actor text,p_action text,
                p_id text,p_payload jsonb)
            RETURNS void
            LANGUAGE sql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
                INSERT INTO public.audit_event(
                    agency_id,id,actor_id,purpose,action,
                    target_kind,target_id,"at",
                    request_hash,created_by,created_at)
                VALUES (
                    p_agency,
                    replace(gen_random_uuid()::text,'-',''),
                    p_actor,'coordination',p_action,
                    'staffing_report_review',p_id,clock_timestamp(),
                    encode(sha256(convert_to(
                        p_payload::text,'UTF8')),'hex'),
                    p_actor,clock_timestamp())
            $$;

            CREATE FUNCTION eisc_staffing_review_source(
                p_case text,p_service text,p_target text,p_kind text)
            RETURNS jsonb
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                v jsonb;
            BEGIN
                v:=public.eisc_staffing_review_target(
                    p_case,p_service,p_target,p_kind);

                PERFORM public.eisc_staffing_review_audit(
                    v->>'agency',v->>'actor',
                    'read_staffing_review_target',p_target,
                    jsonb_build_object(
                        'classification',p_kind,
                        'targetHash',v->>'targetHash'));

                RETURN v-'agency'-'actor';
            END;
            $$;

            CREATE FUNCTION eisc_staffing_review_decide(
                p_case text,p_service text,p_target text,p_kind text,
                p_id text,p_expected integer,p_target_hash text,
                p_hash text,p_length bigint,p_media text,
                p_decision text,p_finding text)
            RETURNS text
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                v jsonb;
                v_agency text;
                v_actor text;
                v_request text;
                v_blob public.blob%ROWTYPE;
                v_retained public.staffing_report_review%ROWTYPE;
                v_blob_id text;
                v_now timestamptz;
            BEGIN
                v:=public.eisc_staffing_review_target(
                    p_case,p_service,p_target,p_kind);

                v_agency:=v->>'agency';
                v_actor:=v->>'actor';

                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$'
                   OR p_expected IS NULL OR p_expected<0
                   OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                   OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_length IS NULL
                   OR p_length NOT BETWEEN 1 AND 16777216
                   OR p_media IS NULL OR p_media NOT IN (
                        'application/pdf','image/png','image/jpeg')
                   OR p_decision IS NULL
                   OR p_decision NOT IN ('verified','rejected')
                   OR p_finding IS NULL
                   OR char_length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN
                    RAISE EXCEPTION 'Invalid independent review'
                        USING ERRCODE='22023';
                END IF;

                v_request:=encode(sha256(convert_to(
                    jsonb_build_object(
                        'case',p_case,'service',p_service,
                        'target',p_target,'kind',p_kind,
                        'id',p_id,'actor',v_actor,
                        'expected',p_expected,
                        'targetHash',p_target_hash,
                        'sourceHash',p_hash,'length',p_length,
                        'media',p_media,'decision',p_decision,
                        'finding',btrim(p_finding))::text,
                    'UTF8')),'hex');

                SELECT * INTO v_retained
                FROM public.staffing_report_review
                WHERE agency_id=v_agency AND id=p_id;

                IF FOUND THEN
                    IF v_retained.request_hash=v_request THEN
                        RETURN v_retained.id;
                    END IF;

                    RAISE EXCEPTION 'Conflicting review request'
                        USING ERRCODE='23505';
                END IF;

                IF (v->>'reviewVersion')::integer<>p_expected THEN
                    RAISE EXCEPTION 'Review version changed'
                        USING ERRCODE='23514';
                END IF;

                v_now:=clock_timestamp();

                -- Reuse only an exact, current original object.
                -- The operator supplies and verifies its bytes;
                -- no cross-case object lookup is exposed to callers.
                SELECT * INTO v_blob
                FROM public.blob
                WHERE agency_id=v_agency
                  AND bucket='originals' AND hash=p_hash;

                IF FOUND THEN
                    IF v_blob.superseded_at IS NOT NULL
                       OR v_blob.length_bytes<>p_length
                       OR v_blob.content_type<>p_media
                    THEN
                        RAISE EXCEPTION 'Original source requires review'
                            USING ERRCODE='23514';
                    END IF;

                    v_blob_id:=v_blob.id;
                ELSE
                    v_blob_id:='staffing-review-'||p_id;

                    INSERT INTO public.blob(
                        agency_id,id,bucket,hash,length_bytes,
                        content_type,created_by,created_at)
                    VALUES (
                        v_agency,v_blob_id,'originals',
                        p_hash,p_length,p_media,v_actor,v_now);
                END IF;

                INSERT INTO public.staffing_report_review(
                    agency_id,id,case_id,service_id,
                    target_event_id,kind,version,target_hash,
                    blob_id,source_hash,reviewer_id,
                    decision,finding,request_hash,created_at)
                VALUES (
                    v_agency,p_id,p_case,p_service,
                    p_target,p_kind,p_expected+1,p_target_hash,
                    v_blob_id,p_hash,v_actor,
                    p_decision,btrim(p_finding),v_request,v_now);

                PERFORM public.eisc_staffing_review_audit(
                    v_agency,v_actor,'staffing_review_'||p_decision,p_id,
                    jsonb_build_object(
                        'target',p_target,
                        'classification',p_kind,
                        'targetHash',p_target_hash,
                        'sourceHash',p_hash,
                        'version',p_expected+1,
                        'finding',btrim(p_finding)));

                RETURN p_id;
            END;
            $$;

            REVOKE ALL ON staffing_report_review FROM PUBLIC;

            REVOKE ALL ON FUNCTION
                eisc_staffing_review_target(text,text,text,text),
                eisc_staffing_review_audit(text,text,text,text,jsonb),
                eisc_staffing_review_source(text,text,text,text),
                eisc_staffing_review_decide(
                    text,text,text,text,text,integer,text,
                    text,bigint,text,text,text)
            FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Independent staffing evidence history must be retained.");
}
