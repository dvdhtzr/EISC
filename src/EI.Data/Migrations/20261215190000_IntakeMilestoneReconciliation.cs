using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215190000_IntakeMilestoneReconciliation")]
public sealed class IntakeMilestoneReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE intake_milestone_reconciliation (
                agency_id text NOT NULL, id text NOT NULL, case_id text NOT NULL, task_id text NOT NULL,
                event_id text NOT NULL, version integer NOT NULL CHECK(version>0),
                reviewer_id text NOT NULL, blob_id text NOT NULL, closure_receipt_id text NOT NULL,
                decision text NOT NULL CHECK(decision IN ('verified','rejected')),
                finding text NOT NULL CHECK(length(btrim(finding)) BETWEEN 12 AND 500 AND finding=btrim(finding)),
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                target_hash text NOT NULL CHECK(target_hash ~ '^[0-9a-f]{64}$'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id), UNIQUE(agency_id,task_id,event_id,version),
                FOREIGN KEY(agency_id,task_id) REFERENCES task(agency_id,id),
                FOREIGN KEY(agency_id,case_id,event_id) REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                FOREIGN KEY(agency_id,closure_receipt_id) REFERENCES task_close_receipt(agency_id,id),
                CHECK(id ~ '^[0-9a-f]{32}$')
            );
            ALTER TABLE intake_milestone_reconciliation ENABLE ROW LEVEL SECURITY;
            ALTER TABLE intake_milestone_reconciliation FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON intake_milestone_reconciliation
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON intake_milestone_reconciliation
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON intake_milestone_reconciliation
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_intake_reconciliation_target(p_case text,p_task text,p_event text)
            RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz; target jsonb; version integer;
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
                SELECT jsonb_build_object('caseId',c.id,'childId',c.child_id,'childName',child.display_name,
                    'taskId',t.id,'taskKind',t.kind,'dueAt',t.due_at,'closureReceiptId',r.id,
                    'originalEventId',original.id,'originalOccurredAt',original.bt_effective_at,
                    'originalStageEvidenceId',r.stage_evidence_id,'originalFacts',original.confirmed_facts,
                    'originalNote',original.papone_json,'eventId',v.id,'authorId',v.author_id,
                    'occurredAt',v.bt_effective_at,'knownAt',v.st_known_at,'channel',v.channel,
                    'participantId',p.id,'participantName',p.display_name,'facts',v.confirmed_facts,'note',v.papone_json,
                    'eligibleForVerification', coalesce((v.kind='service_coordination' AND v.channel IN ('live_phone','in_person')
                  AND p.kind='parent' AND p.verified_identity AND v.bt_effective_at<=v_now AND v.st_known_at<=v_now
                  AND (v.bt_effective_at AT TIME ZONE a.iana_tz)::date>=c.referral_date
                  AND (v.start_ts IS NULL OR (v.start_ts<=v_now AND
                      (v.start_ts AT TIME ZONE a.iana_tz)::date=(v.bt_effective_at AT TIME ZONE a.iana_tz)::date))
                  AND (v.end_ts IS NULL OR v.end_ts<=v_now)
                  AND (v.start_ts IS NULL OR v.end_ts IS NULL OR v.end_ts>v.start_ts)
                  AND v.papone_json->'content'->>'participantId'=v.participant_id
                  AND length(btrim(v.papone_json->'content'->>'participantResponse'))>0
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f WHERE f->>'attributedTo'='parent')
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                    WHERE f->>'id'='intake_'||t.kind AND f->>'attributedTo' IN ('osc',author.id)
                      AND length(btrim(f->>'text'))>0)
                  AND v.bt_effective_at=original.bt_effective_at AND v.participant_id=original.participant_id),false))
                    INTO target
                FROM public.task t JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.agency a ON a.id=t.agency_id
                JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.task_close_receipt r ON r.agency_id=t.agency_id AND r.case_id=t.case_id AND r.task_id=t.id
                JOIN public.event original ON original.agency_id=r.agency_id AND original.case_id=r.case_id AND original.id=r.event_id
                JOIN public.event v ON v.agency_id=t.agency_id AND v.case_id=t.case_id AND v.id=p_event
                LEFT JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.participant_id
                JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=m.actor_id
                JOIN public.user_account author ON author.agency_id=t.agency_id AND author.id=v.author_id
                WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=p_task AND t.status='closed' AND t.closing_evidence_event_id=r.event_id AND r.stage_evidence_id IS NOT NULL
                  AND t.kind IN ('initial_contact','initial_appointment') AND t.service_id IS NULL
                  AND c.status='open' AND t.owner_id=c.assigned_coordinator_id AND t.owner_id=v.author_id
                  AND author.disabled_at IS NULL AND 'coordinator'=ANY(author.roles)
                  AND u.id<>author.id AND u.person_id<>author.person_id
                  AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=u.id AND x.role='coordinator'
                    AND x.scope IN ('events','intake') AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                  AND NOT EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                    WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=author.id AND x.role='coordinator'
                    AND x.scope=s.scope AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)))
                  AND v.st_known_at<=v_now AND v.bt_effective_at<=v_now
                  AND v.id<>original.id AND EXISTS (
                    WITH RECURSIVE lineage(id,prev_event_id) AS (
                        SELECT v.id,v.prev_event_id
                        UNION
                        SELECT e.id,e.prev_event_id FROM public.event e JOIN lineage l ON e.id=l.prev_event_id
                        WHERE e.agency_id=t.agency_id AND e.case_id=t.case_id
                    ) SELECT 1 FROM lineage WHERE id=original.id)
                  AND NOT EXISTS (SELECT 1 FROM public.event successor WHERE successor.agency_id=v.agency_id
                    AND successor.case_id=v.case_id AND successor.prev_event_id=v.id)
                FOR SHARE OF t,c,r,original,v,child,author;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current independent reconciliation target unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(r.version),0) INTO version FROM public.intake_milestone_reconciliation r
                    WHERE r.agency_id=m.agency_id AND r.task_id=p_task AND r.event_id=p_event;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',target,
                    'targetHash',encode(sha256(convert_to(target::text,'UTF8')),'hex'),'reviewVersion',version);
            END;
            $$;

            CREATE FUNCTION eisc_intake_reconciliation_audit(p_agency text,p_actor text,p_action text,p_id text,p_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',p_action,
                    'intake_milestone_reconciliation',p_id,clock_timestamp(),p_hash,p_actor,clock_timestamp());
            $$;
            CREATE FUNCTION eisc_intake_reconciliation_source(p_case text,p_task text,p_event text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE v jsonb;
            BEGIN
                v:=public.eisc_intake_reconciliation_target(p_case,p_task,p_event);
                PERFORM public.eisc_intake_reconciliation_audit(v->>'agency',v->>'actor','read_intake_reconciliation_target',p_task,v->>'targetHash');
                RETURN v-'agency'-'actor';
            END;
            $$;
            CREATE FUNCTION eisc_intake_reconciliation_decide(p_case text,p_task text,p_event text,p_id text,p_expected integer,
                p_target_hash text,p_hash text,p_length bigint,p_media text,p_decision text,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE v jsonb; a text; actor text; digest text; blob_key text;
                source public.blob%ROWTYPE; retained public.intake_milestone_reconciliation%ROWTYPE;
            BEGIN
                v:=public.eisc_intake_reconciliation_target(p_case,p_task,p_event);
                a:=v->>'agency'; actor:=v->>'actor';
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_expected IS NULL OR p_expected<0
                    OR p_target_hash IS DISTINCT FROM v->>'targetHash'
                    OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR p_media IS NULL OR p_media NOT IN ('application/pdf','image/png','image/jpeg')
                    OR p_decision IS NULL OR p_decision NOT IN ('verified','rejected')
                    OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid independent intake decision' USING ERRCODE='22023'; END IF;
                digest:=encode(sha256(convert_to(jsonb_build_object('target',p_target_hash,'actor',actor,'id',p_id,
                    'expected',p_expected,'hash',p_hash,'length',p_length,'media',p_media,'decision',p_decision,'finding',btrim(p_finding))::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.intake_milestone_reconciliation WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF retained.request_hash=digest THEN RETURN retained.id; END IF;
                    RAISE EXCEPTION 'Conflicting review request' USING ERRCODE='23505';
                END IF;
                IF (v->>'reviewVersion')::integer<>p_expected OR EXISTS (
                    SELECT 1 FROM public.intake_milestone_reconciliation e WHERE e.agency_id=a AND e.task_id=p_task
                      AND e.event_id=p_event AND e.decision='verified')
                THEN RAISE EXCEPTION 'Review changed or already verified' USING ERRCODE='23514'; END IF;
                IF p_decision='verified' AND NOT (v->'target'->>'eligibleForVerification')::boolean
                THEN RAISE EXCEPTION 'Corrected milestone cannot support historical closure' USING ERRCODE='23514'; END IF;
                IF p_decision='verified' AND EXISTS (
                    SELECT 1 FROM public.intake_milestone_reconciliation r JOIN public.blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                    WHERE r.agency_id=a AND r.task_id=p_task AND r.decision='rejected' AND b.hash=p_hash)
                THEN RAISE EXCEPTION 'Rejected original requires new supporting evidence' USING ERRCODE='23514'; END IF;
                SELECT * INTO source FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'Original source requires review' USING ERRCODE='23514'; END IF;
                    blob_key:=source.id;
                ELSE
                    blob_key:='intake-reconciliation-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,blob_key,'originals',p_hash,p_length,p_media,actor,clock_timestamp());
                END IF;
                INSERT INTO public.intake_milestone_reconciliation(agency_id,id,case_id,task_id,event_id,version,reviewer_id,
                    blob_id,closure_receipt_id,decision,finding,request_hash,target_hash,created_at)
                VALUES(a,p_id,p_case,p_task,p_event,p_expected+1,actor,blob_key,v->'target'->>'closureReceiptId',
                    p_decision,btrim(p_finding),digest,p_target_hash,clock_timestamp());
                PERFORM public.eisc_intake_reconciliation_audit(a,actor,'intake_reconciliation_'||p_decision,p_id,digest);
                RETURN p_id;
            END;
            $$;
            CREATE FUNCTION eisc_intake_reconciliation_projection(p_case text,p_task text,p_actor text)
            RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT q.decision||':'||q.event_id
                FROM public.intake_milestone_reconciliation q
                JOIN public.task t ON t.agency_id=q.agency_id AND t.case_id=q.case_id AND t.id=q.task_id
                JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=p_actor
                JOIN public.task_close_receipt r ON r.agency_id=q.agency_id AND r.id=q.closure_receipt_id
                JOIN public.blob b ON b.agency_id=q.agency_id AND b.id=q.blob_id
                WHERE q.agency_id=current_setting('eisc.agency_id',true) AND q.case_id=p_case AND q.task_id=p_task
                  AND t.status='closed' AND r.task_id=t.id AND r.event_id=t.closing_evidence_event_id
                  AND t.owner_id=p_actor AND c.assigned_coordinator_id=p_actor AND u.disabled_at IS NULL AND 'coordinator'=ANY(u.roles)
                  AND NOT EXISTS (SELECT 1 FROM (VALUES ('events'),('intake')) s(scope)
                    WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id AND x.case_id=t.case_id
                      AND x.agency_user_id=p_actor AND x.role='coordinator' AND x.scope=s.scope
                      AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp())))
                  AND b.superseded_at IS NULL
                  AND NOT EXISTS (SELECT 1 FROM public.event e WHERE e.agency_id=q.agency_id AND e.case_id=q.case_id AND e.prev_event_id=q.event_id)
                ORDER BY q.version DESC LIMIT 1
            $$;
            REVOKE ALL ON intake_milestone_reconciliation FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_intake_reconciliation_target(text,text,text),
                eisc_intake_reconciliation_source(text,text,text),
                eisc_intake_reconciliation_audit(text,text,text,text,text),
                eisc_intake_reconciliation_decide(text,text,text,text,integer,text,text,bigint,text,text,text),
                eisc_intake_reconciliation_projection(text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Intake review history must be retained.");
}
