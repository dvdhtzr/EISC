using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an independent supervisor register the evidence that task and case
// closure already require. The coordinator still performs every closure.
[DbContext(typeof(EiscDbContext))]
[Migration("20261222120000_StageEvidenceReviewOperator")]
public sealed class StageEvidenceReviewOperator : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE stage_evidence_review (
                agency_id text NOT NULL, id text NOT NULL, case_id text NOT NULL,
                kind text NOT NULL CHECK(kind IN ('signed_health_evidence','verified_first_visit',
                    'written_opt_out','verified_cpse_notification','verified_ei_closure')),
                service_id text, version integer NOT NULL CHECK(version>0),
                reviewer_id text NOT NULL, blob_id text NOT NULL, stage_evidence_id text,
                decision text NOT NULL CHECK(decision IN ('verified','rejected')),
                finding text NOT NULL CHECK(length(btrim(finding)) BETWEEN 12 AND 500 AND finding=btrim(finding)),
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                target_hash text NOT NULL CHECK(target_hash ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE NULLS NOT DISTINCT (agency_id,case_id,kind,service_id,version),
                UNIQUE(agency_id,stage_evidence_id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,service_id) REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                FOREIGN KEY(agency_id,stage_evidence_id) REFERENCES case_stage_evidence(agency_id,id),
                CHECK(id ~ '^[0-9a-f]{32}$'),
                CHECK((kind='verified_first_visit')=(service_id IS NOT NULL)),
                CHECK((decision='verified')=(stage_evidence_id IS NOT NULL))
            );
            ALTER TABLE stage_evidence_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE stage_evidence_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON stage_evidence_review
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON stage_evidence_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON stage_evidence_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_stage_evidence_target(p_case text,p_kind text,p_service text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz; target jsonb; registered jsonb; version integer;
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
                PERFORM 1 FROM public.mde_packet_principal b WHERE b.login_name=session_user AND b.agency_id=m.agency_id
                    AND b.actor_id=m.actor_id AND b.revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Operator binding invalidated' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=p_case
                    AND x.agency_user_id=m.actor_id AND x.role='supervisor' AND x.scope='documents_review'
                    AND x.created_at<=v_now AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Explicit review scope required' USING ERRCODE='42501'; END IF;
                IF p_kind IS NULL OR p_kind NOT IN ('signed_health_evidence','verified_first_visit',
                        'written_opt_out','verified_cpse_notification','verified_ei_closure')
                    OR (p_kind='verified_first_visit')<>(p_service IS NOT NULL)
                THEN RAISE EXCEPTION 'Unknown evidence classification' USING ERRCODE='22023'; END IF;

                -- The registration that closure would currently use, if any.
                SELECT jsonb_build_object('evidenceId',e.id,'eventId',v.id,'occurredAt',v.bt_effective_at,
                    'endedAt',v.end_ts,'sourceHash',b.hash,'reviewerId',e.reviewer_id,
                    'consumed',EXISTS(SELECT 1 FROM public.task_close_receipt r
                            WHERE r.agency_id=e.agency_id AND r.stage_evidence_id=e.id)
                        OR EXISTS(SELECT 1 FROM public.case_completion_action r
                            WHERE r.agency_id=e.agency_id AND r.evidence_id=e.id)) INTO registered
                FROM public.case_stage_evidence e
                JOIN public.event v ON v.agency_id=e.agency_id AND v.case_id=e.case_id AND v.id=e.event_id
                JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                WHERE e.agency_id=m.agency_id AND e.case_id=p_case AND e.kind=p_kind
                  AND e.service_id IS NOT DISTINCT FROM p_service
                  AND NOT EXISTS (SELECT 1 FROM public.event successor WHERE successor.agency_id=v.agency_id
                    AND successor.case_id=v.case_id AND successor.prev_event_id=v.id)
                ORDER BY e.created_at DESC,e.id DESC LIMIT 1;

                SELECT jsonb_build_object('caseId',c.id,'childId',c.child_id,'childName',child.display_name,
                    'referralDate',c.referral_date,'coordinatorId',c.assigned_coordinator_id,'kind',p_kind,
                    'serviceId',s.id,'discipline',s.discipline,'planId',s.plan_id,'planVersion',s.plan_version,
                    'planEffectiveFrom',p.effective_from,'registered',registered,
                    'openTasks',(SELECT coalesce(jsonb_agg(jsonb_build_object('taskId',t.id,'kind',t.kind,'serviceId',t.service_id)
                        ORDER BY t.id),'[]'::jsonb) FROM public.task t
                        WHERE t.agency_id=c.agency_id AND t.case_id=c.id AND t.status='open')) INTO target
                FROM public."case" c
                JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.user_account u ON u.agency_id=c.agency_id AND u.id=m.actor_id
                JOIN public.user_account owner ON owner.agency_id=c.agency_id AND owner.id=c.assigned_coordinator_id
                LEFT JOIN public.service s ON s.agency_id=c.agency_id AND s.case_id=c.id AND s.id=p_service
                LEFT JOIN public.plan p ON p.agency_id=s.agency_id AND p.case_id=s.case_id
                    AND p.id=s.plan_id AND p.version=s.plan_version
                WHERE c.agency_id=m.agency_id AND c.id=p_case AND c.status='open'
                  AND u.id<>owner.id AND u.person_id<>owner.person_id
                  AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=c.agency_id
                    AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role='coordinator'
                    AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                  AND (p_service IS NULL OR (s.id IS NOT NULL AND s.discipline<>'service_coordination'
                    AND s.first_visit_on IS NULL))
                FOR SHARE OF c,child,owner;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current independent evidence target unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(r.version),0) INTO version FROM public.stage_evidence_review r
                    WHERE r.agency_id=m.agency_id AND r.case_id=p_case AND r.kind=p_kind
                      AND r.service_id IS NOT DISTINCT FROM p_service;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',target,
                    'targetHash',encode(sha256(convert_to(target::text,'UTF8')),'hex'),'reviewVersion',version);
            END;
            $$;

            CREATE FUNCTION eisc_stage_evidence_audit(p_agency text,p_actor text,p_action text,p_id text,p_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',p_action,
                    'stage_evidence_review',p_id,clock_timestamp(),p_hash,p_actor,clock_timestamp());
            $$;
            CREATE FUNCTION eisc_stage_evidence_source(p_case text,p_kind text,p_service text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_stage_evidence_target(p_case,p_kind,p_service);
                PERFORM public.eisc_stage_evidence_audit(v->>'agency',v->>'actor','read_stage_evidence_target',p_case,v->>'targetHash');
                RETURN v-'agency'-'actor';
            END;
            $$;
            CREATE FUNCTION eisc_stage_evidence_decide(p_case text,p_kind text,p_service text,p_id text,p_expected integer,
                p_target_hash text,p_hash text,p_length bigint,p_media text,p_decision text,p_finding text,
                p_occurred timestamptz,p_ended timestamptz)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp
                SET eisc.agency_id='' SET TimeZone='UTC' AS $$
            DECLARE v jsonb; a text; actor text; zone text; digest text; blob_key text; evidence_key text; occurred_on date;
                previous jsonb; source public.blob%ROWTYPE; retained public.stage_evidence_review%ROWTYPE; v_now timestamptz;
            BEGIN
                -- An exact retry is answered first: a verified registration changes its own target.
                v:=public.eisc_stage_evidence_target(p_case,p_kind,p_service);
                a:=v->>'agency'; actor:=v->>'actor'; previous:=nullif(v->'target'->'registered','null'::jsonb);
                v_now:=clock_timestamp();
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_decision IS NULL OR p_decision NOT IN ('verified','rejected')
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                    OR (p_decision='verified')<>(p_occurred IS NOT NULL)
                    OR (p_decision='verified' AND p_kind='verified_first_visit')<>(p_ended IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid independent evidence decision' USING ERRCODE='22023'; END IF;
                digest:=encode(sha256(convert_to(jsonb_build_object('case',p_case,'kind',p_kind,'service',p_service,
                    'actor',actor,'id',p_id,'expected',p_expected,'hash',p_hash,'length',p_length,'media',p_media,
                    'decision',p_decision,'finding',btrim(p_finding),'occurred',p_occurred,'ended',p_ended)::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.stage_evidence_review WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF retained.request_hash=digest THEN RETURN retained.id; END IF;
                    RAISE EXCEPTION 'Conflicting review request' USING ERRCODE='23505';
                END IF;
                IF p_target_hash IS DISTINCT FROM v->>'targetHash' OR (v->>'reviewVersion')::integer<>p_expected
                THEN RAISE EXCEPTION 'Review target changed' USING ERRCODE='23514'; END IF;

                IF p_decision='verified' THEN
                    SELECT g.iana_tz INTO STRICT zone FROM public.agency g WHERE g.id=a;
                    occurred_on:=(p_occurred AT TIME ZONE zone)::date;
                    IF p_occurred>v_now OR occurred_on<(v->'target'->>'referralDate')::date
                        OR (p_ended IS NOT NULL AND (p_ended<=p_occurred OR p_ended>v_now
                            OR (p_ended AT TIME ZONE zone)::date<>occurred_on
                            OR occurred_on<(v->'target'->>'planEffectiveFrom')::date))
                    THEN RAISE EXCEPTION 'Actual occurrence time required' USING ERRCODE='23514'; END IF;
                    -- An opt-out is a family decision, and used evidence is closure history.
                    IF previous IS NOT NULL AND (p_kind='written_opt_out' OR (previous->>'consumed')::boolean)
                    THEN RAISE EXCEPTION 'Evidence already registered' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.stage_evidence_review r
                        JOIN public.blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                        WHERE r.agency_id=a AND r.case_id=p_case AND r.kind=p_kind
                          AND r.service_id IS NOT DISTINCT FROM p_service AND r.decision='rejected' AND b.hash=p_hash)
                    THEN RAISE EXCEPTION 'Rejected original requires new supporting evidence' USING ERRCODE='23514'; END IF;
                    -- Evaluation needs exactly one signed health source, however it was registered.
                    IF p_kind='signed_health_evidence' AND EXISTS (SELECT 1 FROM public.case_stage_evidence e
                        JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                        WHERE e.agency_id=a AND e.case_id=p_case AND e.kind=p_kind
                          AND b.superseded_at IS NULL AND b.hash<>p_hash
                          AND NOT EXISTS (SELECT 1 FROM public.mde_packet_review r
                            JOIN public.mde_packet_intake successor ON successor.agency_id=r.agency_id
                              AND successor.previous_id=r.intake_id
                            WHERE r.agency_id=e.agency_id AND r.evidence_id=e.id))
                    THEN RAISE EXCEPTION 'Another signed health source is already verified' USING ERRCODE='23514'; END IF;
                END IF;

                SELECT * INTO source FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'Original source requires review' USING ERRCODE='23514'; END IF;
                    blob_key:=source.id;
                ELSE
                    blob_key:='stage-review-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,blob_key,'originals',p_hash,p_length,p_media,actor,v_now);
                END IF;
                IF p_decision='verified' THEN
                    evidence_key:='stage-review-'||p_id;
                    INSERT INTO public.event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                        source_blob_id,bt_effective_at,st_known_at,prev_event_id,created_by,created_at)
                    VALUES(a,evidence_key,p_case,
                        CASE p_kind WHEN 'signed_health_evidence' THEN 'signed_health_evidence_received'
                            WHEN 'verified_first_visit' THEN 'first_visit'
                            WHEN 'written_opt_out' THEN 'written_opt_out'
                            WHEN 'verified_cpse_notification' THEN 'cpse_notification_completed'
                            WHEN 'verified_ei_closure' THEN 'ei_closure_approved' END,
                        actor,'written',CASE WHEN p_ended IS NOT NULL THEN p_occurred END,p_ended,
                        jsonb_build_array(jsonb_build_object('id',
                            CASE p_kind WHEN 'verified_first_visit' THEN 'service:'||p_service
                                WHEN 'verified_cpse_notification' THEN 'recipient:cpse'
                                WHEN 'verified_ei_closure' THEN 'closure_approved'
                                ELSE p_kind END,
                            'text',btrim(p_finding),'attributedTo','reviewer')),
                        blob_key,p_occurred,v_now,previous->>'eventId',actor,v_now);
                    INSERT INTO public.case_stage_evidence(agency_id,id,case_id,kind,blob_id,event_id,service_id,
                        reviewer_id,created_by,created_at)
                    VALUES(a,evidence_key,p_case,p_kind,blob_key,evidence_key,p_service,actor,actor,v_now);
                END IF;
                INSERT INTO public.stage_evidence_review(agency_id,id,case_id,kind,service_id,version,reviewer_id,
                    blob_id,stage_evidence_id,decision,finding,request_hash,target_hash,created_at)
                VALUES(a,p_id,p_case,p_kind,p_service,p_expected+1,actor,blob_key,evidence_key,p_decision,
                    btrim(p_finding),digest,p_target_hash,v_now);
                PERFORM public.eisc_stage_evidence_audit(a,actor,'stage_evidence_'||p_decision,p_id,digest);
                RETURN p_id;
            END;
            $$;
            REVOKE ALL ON stage_evidence_review FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_stage_evidence_target(text,text,text),
                eisc_stage_evidence_audit(text,text,text,text,text),eisc_stage_evidence_source(text,text,text),
                eisc_stage_evidence_decide(text,text,text,text,integer,text,text,bigint,text,text,text,timestamptz,timestamptz)
            FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Stage evidence review history must be retained.");
}
