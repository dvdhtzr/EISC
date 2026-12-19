using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215210000_ReferralExceptionReview")]
public sealed class ReferralExceptionReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE referral_exception_review (
                agency_id text NOT NULL, id text NOT NULL CHECK(id ~ '^[0-9a-f]{32}$'),
                report_id text NOT NULL, reviewer_id text NOT NULL,
                version integer NOT NULL CHECK(version>0),
                blob_id text NOT NULL, decision text NOT NULL CHECK(decision IN ('verified','rejected')),
                finding text NOT NULL CHECK(length(btrim(finding)) BETWEEN 12 AND 500 AND finding=btrim(finding)),
                target_hash text NOT NULL CHECK(target_hash ~ '^[0-9a-f]{64}$'),
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id), UNIQUE(agency_id,report_id,version),
                FOREIGN KEY(agency_id,report_id) REFERENCES referral_exception_report(agency_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id)
            );
            ALTER TABLE referral_exception_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE referral_exception_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON referral_exception_review
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON referral_exception_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON referral_exception_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_referral_exception_review_target(p_case text,p_report text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE; r public.referral_exception_report%ROWTYPE;
                v_now timestamptz; target jsonb; eligible boolean; n integer;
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
                v_now:=clock_timestamp();
                PERFORM 1 FROM public.user_account u WHERE u.agency_id=m.agency_id AND u.id=m.actor_id
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                    AND 'supervisor'=ANY(u.roles) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.mde_packet_principal b WHERE b.login_name=session_user AND b.actor_id=m.actor_id
                    AND b.agency_id=m.agency_id AND b.revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Operator binding invalidated' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=p_case
                    AND x.agency_user_id=m.actor_id AND x.role='supervisor' AND x.scope='referral_exception_review'
                    AND x.created_at<=v_now AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Explicit exception review scope required' USING ERRCODE='42501'; END IF;
                SELECT q.* INTO r FROM public.referral_exception_report q
                    JOIN public."case" c ON c.agency_id=q.agency_id AND c.id=q.case_id
                    JOIN public.user_account reporter ON reporter.agency_id=q.agency_id AND reporter.id=q.reporter_id
                    JOIN public.user_account reviewer ON reviewer.agency_id=q.agency_id AND reviewer.id=m.actor_id
                    WHERE q.agency_id=m.agency_id AND q.case_id=p_case AND q.id=p_report AND q.created_at<=v_now
                      AND c.status='open' AND c.assigned_coordinator_id=q.reporter_id AND reporter.disabled_at IS NULL
                      AND 'coordinator'=ANY(reporter.roles) AND reporter.id<>reviewer.id AND reporter.person_id<>reviewer.person_id
                      AND NOT EXISTS (SELECT 1 FROM public.referral_exception_report later
                          WHERE later.agency_id=q.agency_id AND later.case_id=q.case_id AND later.version>q.version)
                      AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=q.agency_id AND x.case_id=q.case_id
                          AND x.agency_user_id=m.actor_id AND x.role='coordinator' AND x.scope IN ('events','intake')
                          AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                      AND NOT EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                          WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=q.agency_id
                          AND x.case_id=q.case_id AND x.agency_user_id=q.reporter_id AND x.role='coordinator'
                          AND x.scope=s.scope AND x.created_at<=v_now AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)));
                IF NOT FOUND THEN RAISE EXCEPTION 'Current independent exception target unavailable' USING ERRCODE='42501'; END IF;
                IF EXISTS (SELECT 1 FROM unnest(ARRAY[r.source_event_id,r.clearance_event_id]||r.effort_event_ids) x(id)
                    WHERE x.id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.event e WHERE e.agency_id=r.agency_id
                    AND e.case_id=r.case_id AND e.id=x.id AND e.author_id=r.reporter_id AND e.st_known_at<=r.created_at
                    AND e.bt_effective_at<=r.created_at AND NOT EXISTS (SELECT 1 FROM public.event s
                        WHERE s.agency_id=e.agency_id AND s.case_id=e.case_id AND s.prev_event_id=e.id)))
                THEN RAISE EXCEPTION 'Current exact exception evidence required' USING ERRCODE='42501'; END IF;
                eligible:=coalesce(r.result_json#>>'{AtAdmission,Status}'='independent_exception_review_required'
                    AND (r.result_json#>>'{Report,Reason}'='exceptional_family_circumstances'
                      OR (r.result_json#>>'{Report,Reason}'='consent_unavailable_after_efforts' AND cardinality(r.effort_event_ids)>=2))
                    AND EXISTS (SELECT 1 FROM public.event e, LATERAL jsonb_array_elements(e.confirmed_facts) f
                        WHERE e.agency_id=r.agency_id AND e.case_id=r.case_id AND e.id=r.source_event_id
                          AND f->>'id'='referral_exception_'||(r.result_json#>>'{Report,Reason}')
                          AND f->>'attributedTo' IN ('osc',r.reporter_id) AND length(btrim(f->>'text'))>0)
                    AND NOT EXISTS (SELECT 1 FROM unnest(r.effort_event_ids) x(id) WHERE NOT EXISTS (
                        SELECT 1 FROM public.event e, LATERAL jsonb_array_elements(e.confirmed_facts) f
                        WHERE e.agency_id=r.agency_id AND e.case_id=r.case_id AND e.id=x.id
                          AND f->>'id'='referral_consent_effort_unsuccessful'
                          AND f->>'attributedTo' IN ('osc',r.reporter_id) AND length(btrim(f->>'text'))>0))
                    AND (r.clearance_event_id IS NULL OR EXISTS (
                        SELECT 1 FROM public.event e, LATERAL jsonb_array_elements(e.confirmed_facts) f
                        WHERE e.agency_id=r.agency_id AND e.case_id=r.case_id AND e.id=r.clearance_event_id
                          AND f->>'id'='referral_exception_cleared' AND f->>'attributedTo' IN ('osc',r.reporter_id)
                          AND length(btrim(f->>'text'))>0)),false);
                SELECT jsonb_build_object('caseId',r.case_id,'reportId',r.id,'receipt',r.result_json,
                    'eligibleForVerification',eligible,'sourceEvents',jsonb_agg(to_jsonb(e) ORDER BY e.id))
                    INTO target FROM public.event e WHERE e.agency_id=r.agency_id AND e.case_id=r.case_id
                    AND e.id=ANY(ARRAY[r.source_event_id,r.clearance_event_id]||r.effort_event_ids);
                SELECT coalesce(max(version),0) INTO n FROM public.referral_exception_review
                    WHERE agency_id=m.agency_id AND report_id=r.id;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',target,
                    'targetHash',encode(sha256(convert_to(target::text,'UTF8')),'hex'),'reviewVersion',n);
            END $$;

            CREATE FUNCTION eisc_referral_exception_review_source(p_case text,p_report text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_referral_exception_review_target(p_case,p_report);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(v->>'agency',replace(gen_random_uuid()::text,'-',''),v->>'actor','coordination','read_referral_exception_target',
                    'referral_exception_report',p_report,clock_timestamp(),v->>'targetHash',v->>'actor',clock_timestamp());
                RETURN v-'agency'-'actor';
            END $$;

            CREATE FUNCTION eisc_referral_exception_review_decide(p_case text,p_report text,p_id text,p_expected integer,
                p_target_hash text,p_hash text,p_length bigint,p_media text,p_decision text,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE v jsonb; a text; actor text; digest text; blob_key text;
                retained public.referral_exception_review%ROWTYPE; source public.blob%ROWTYPE;
            BEGIN
                v:=public.eisc_referral_exception_review_target(p_case,p_report); a:=v->>'agency'; actor:=v->>'actor';
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_decision IS NULL OR p_decision NOT IN ('verified','rejected')
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid independent exception decision' USING ERRCODE='22023'; END IF;
                digest:=encode(sha256(convert_to(jsonb_build_object('target',p_target_hash,'actor',actor,'id',p_id,
                    'expected',p_expected,'hash',p_hash,'length',p_length,'media',p_media,'decision',p_decision,'finding',btrim(p_finding))::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.referral_exception_review WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF retained.request_hash=digest THEN RETURN retained.id; END IF;
                    RAISE EXCEPTION 'Conflicting exception review request' USING ERRCODE='23505';
                END IF;
                IF (v->>'reviewVersion')::integer<>p_expected OR EXISTS (
                    SELECT 1 FROM public.referral_exception_review e WHERE e.agency_id=a AND e.report_id=p_report AND e.decision='verified')
                THEN RAISE EXCEPTION 'Review changed or already verified' USING ERRCODE='23514'; END IF;
                IF p_decision='verified' AND NOT (v->'target'->>'eligibleForVerification')::boolean
                THEN RAISE EXCEPTION 'Exception evidence is incomplete or ordinary delay' USING ERRCODE='23514'; END IF;
                IF p_decision='verified' AND EXISTS (
                    SELECT 1 FROM public.referral_exception_review q JOIN public.blob b ON b.agency_id=q.agency_id AND b.id=q.blob_id
                    JOIN public.referral_exception_report r ON r.agency_id=q.agency_id AND r.id=q.report_id
                    WHERE q.agency_id=a AND r.case_id=p_case AND q.decision='rejected' AND b.hash=p_hash)
                THEN RAISE EXCEPTION 'Rejected original requires new supporting evidence' USING ERRCODE='23514'; END IF;
                SELECT * INTO source FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'Original source requires review' USING ERRCODE='23514'; END IF;
                    blob_key:=source.id;
                ELSE
                    blob_key:='referral-exception-review-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,blob_key,'originals',p_hash,p_length,p_media,actor,clock_timestamp());
                END IF;
                INSERT INTO public.referral_exception_review(agency_id,id,report_id,reviewer_id,version,blob_id,decision,
                    finding,target_hash,request_hash,created_at)
                VALUES(a,p_id,p_report,actor,p_expected+1,blob_key,p_decision,btrim(p_finding),p_target_hash,digest,clock_timestamp());
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),actor,'coordination','referral_exception_review_'||p_decision,
                    'referral_exception_review',p_id,clock_timestamp(),digest,actor,clock_timestamp());
                RETURN p_id;
            END $$;

            CREATE FUNCTION eisc_referral_exception_review_projection(p_case text,p_actor text)
            RETURNS jsonb LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce(jsonb_agg(jsonb_build_object('Id',q.id,'ReportRevisionId',q.report_id,
                    'ReviewerId',q.reviewer_id,'FindingEvidenceId',q.blob_id,'Decision',q.decision,'Finding',q.finding,
                    'RecordedAt',q.created_at,'Version',q.version,'SourceCurrent',b.superseded_at IS NULL)
                    ORDER BY r.version,q.version),'[]'::jsonb)
                FROM public.referral_exception_review q JOIN public.referral_exception_report r
                    ON r.agency_id=q.agency_id AND r.id=q.report_id
                JOIN public."case" c ON c.agency_id=r.agency_id AND c.id=r.case_id
                JOIN public.user_account u ON u.agency_id=c.agency_id AND u.id=p_actor
                JOIN public.blob b ON b.agency_id=q.agency_id AND b.id=q.blob_id
                WHERE c.agency_id=current_setting('eisc.agency_id',true) AND c.id=p_case
                    AND c.assigned_coordinator_id=p_actor AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL
                    AND u.totp_secret IS NOT NULL AND 'coordinator'=ANY(u.roles)
                    AND NOT EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                        WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=c.agency_id AND x.case_id=c.id
                        AND x.agency_user_id=p_actor AND x.role='coordinator' AND x.scope=s.scope
                        AND x.created_at<=clock_timestamp() AND x."start"<=clock_timestamp()
                        AND (x."end" IS NULL OR x."end">clock_timestamp())))
            $$;
            REVOKE ALL ON referral_exception_review FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_referral_exception_review_target(text,text),
                eisc_referral_exception_review_source(text,text),
                eisc_referral_exception_review_decide(text,text,text,integer,text,text,bigint,text,text,text),
                eisc_referral_exception_review_projection(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Independent exception review history must be retained.");
}
