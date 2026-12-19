using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216010000_DelegatedCoverageWork")]
public sealed class DelegatedCoverageWork : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- An actual reported nonclinical activity is distinct from an
            -- approved milestone, ordinary event, task closure or charge.
            CREATE TABLE coordinator_delegated_work (
                agency_id text NOT NULL, id text NOT NULL CHECK(id ~ '^[0-9a-f]{32}$'),
                proposal_id text NOT NULL, case_id text NOT NULL, task_id text NOT NULL,
                actor_id text NOT NULL, request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                occurred_at timestamptz NOT NULL, created_at timestamptz NOT NULL,
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,proposal_id,task_id,actor_id,occurred_at),
                FOREIGN KEY(agency_id,proposal_id) REFERENCES coordinator_temporary_coverage(agency_id,proposal_id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id),
                CHECK(isfinite(occurred_at) AND occurred_at<=created_at)
            );
            CREATE TABLE coordinator_delegated_work_handoff (
                agency_id text NOT NULL, report_id text NOT NULL, reviewer_id text NOT NULL,
                decision text NOT NULL CHECK(decision IN ('received_for_followup','needs_correction')),
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,report_id),
                FOREIGN KEY(agency_id,report_id) REFERENCES coordinator_delegated_work(agency_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['coordinator_delegated_work','coordinator_delegated_work_handoff'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
                    EXECUTE format('CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting(''eisc.agency_id'',true)) WITH CHECK (agency_id=current_setting(''eisc.agency_id'',true))',t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()',t);
                END LOOP;
            END $$;

            -- Private entry guard shared by the three runtime functions.
            CREATE FUNCTION eisc_delegated_work_runtime_agency()
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
            BEGIN
                IF coalesce(a,'')='' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_runtime','MEMBER')
                    OR pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                THEN RAISE EXCEPTION 'Restricted runtime required' USING ERRCODE='42501'; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||a,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||a,0));
                RETURN a;
            END $$;

            CREATE FUNCTION eisc_record_delegated_work(p_case text,p_actor text,p_grant text,p_task text,
                p_request text,p_activity text,p_occurred timestamptz,p_summary text,p_next text,p_retry timestamptz,p_participant text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency(); p coordinator_coverage_proposal%ROWTYPE;
                g coordinator_temporary_coverage%ROWTYPE; old coordinator_delegated_work%ROWTYPE;
                selected jsonb; now_at timestamptz; payload jsonb; digest text; result jsonb; audit_action text;
            BEGIN
                SELECT * INTO p FROM coordinator_coverage_proposal q
                    WHERE q.agency_id=a AND q.id=p_grant AND q.case_id=p_case AND q.target_id=p_actor;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact recipient coverage required' USING ERRCODE='42501'; END IF;
                SELECT * INTO g FROM coordinator_temporary_coverage x WHERE x.agency_id=a AND x.proposal_id=p.id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Activated coverage required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM coordinator_coverage_principal WHERE login_name=g.login_name FOR SHARE;
                PERFORM 1 FROM "case" WHERE agency_id=a AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=a AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM task WHERE agency_id=a AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF g.starts_at>now_at OR g.ends_at<=now_at
                    OR NOT eisc_temporary_coverage_snapshot_current(p,g.login_name,now_at)
                    OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                        WHERE r.agency_id=a AND r.proposal_id=p.id)
                THEN RAISE EXCEPTION 'Current delegated authority required' USING ERRCODE='42501'; END IF;
                SELECT w INTO selected FROM jsonb_array_elements(p.result_json->'tasks') w WHERE w->>'taskId'=p_task;
                IF selected IS NULL THEN RAISE EXCEPTION 'Exact delegated task required' USING ERRCODE='42501'; END IF;
                IF p_request IS NULL OR p_request !~ '^[0-9a-f]{32}$'
                    OR p_activity IS NULL OR p_activity NOT IN ('contact_attempt','voicemail','written_update','reported_live_contact')
                    OR p_occurred IS NULL OR NOT isfinite(p_occurred)
                    OR p_occurred<g.starts_at OR p_occurred>=g.ends_at OR p_occurred>now_at
                    OR p_summary IS NULL OR length(btrim(p_summary)) NOT BETWEEN 1 AND 4000
                    OR p_next IS NULL OR length(btrim(p_next)) NOT BETWEEN 1 AND 1000
                    OR (p_activity IN ('contact_attempt','voicemail') AND p_retry IS NULL)
                    OR (p_retry IS NOT NULL AND (NOT isfinite(p_retry) OR p_retry<=p_occurred))
                    OR (p_activity='reported_live_contact' AND p_participant IS NULL)
                    OR (p_activity<>'reported_live_contact' AND p_participant IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid explicit nonclinical activity or retry commitment' USING ERRCODE='22023'; END IF;
                -- A live contact is a self-report, not proof of a milestone or
                -- consent. No conversation is inferred from an attempt or message.
                IF p_participant IS NOT NULL AND NOT EXISTS(SELECT 1 FROM person pp
                    WHERE pp.agency_id=a AND pp.id=p_participant AND pp.kind='parent' AND pp.verified_identity
                    AND EXISTS(SELECT 1 FROM event e WHERE e.agency_id=a AND e.case_id=p_case
                        AND e.participant_id=pp.id AND e.st_known_at<=now_at AND e.bt_effective_at<=now_at
                        AND NOT EXISTS(SELECT 1 FROM event s WHERE s.agency_id=e.agency_id
                            AND s.case_id=e.case_id AND s.prev_event_id=e.id)))
                THEN RAISE EXCEPTION 'Verified case-linked family required' USING ERRCODE='42501'; END IF;
                payload:=jsonb_build_object('reportId',p_request,'proposalId',p_grant,'caseId',p_case,'taskId',p_task,
                    'actorId',p_actor,'activity',p_activity,'occurredAt',p_occurred,'summary',btrim(p_summary),
                    'nextAction',btrim(p_next),'retryAt',p_retry,'participantId',p_participant);
                digest:=encode(sha256(convert_to(payload::text,'UTF8')),'hex');
                SELECT * INTO old FROM coordinator_delegated_work WHERE agency_id=a AND id=p_request;
                IF FOUND THEN
                    IF old.request_hash<>digest THEN RAISE EXCEPTION 'Conflicting delegated report request' USING ERRCODE='23505'; END IF;
                    result:=old.result_json; audit_action:='delegated_work_replay';
                ELSE
                    result:=payload||jsonb_build_object('status','reported_for_primary_review',
                        'originalOwnerId',p.primary_id,'originalDueAt',selected->'originalDueAt',
                        'originalDeadlineBasis',selected->'originalDeadlineBasis','recordedAt',now_at);
                    INSERT INTO coordinator_delegated_work VALUES(a,p_request,p_grant,p_case,p_task,p_actor,digest,p_occurred,now_at,result);
                    audit_action:='delegated_work_reported';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',audit_action,
                    'delegated_work',p_request,now_at,digest,p_actor,now_at);
                RETURN result;
            END $$;

            -- Historical handoff remains available to the original/current primary
            -- with current ordinary scope even after the delegated grant expires.
            CREATE FUNCTION eisc_authorize_delegated_handoff(r coordinator_delegated_work,p_actor text,p_now timestamptz)
            RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS(
                    SELECT 1 FROM coordinator_coverage_proposal q JOIN "case" c
                      ON c.agency_id=q.agency_id AND c.id=q.case_id
                    JOIN user_account u ON u.agency_id=c.agency_id AND u.id=c.assigned_coordinator_id
                    WHERE q.agency_id=r.agency_id AND q.id=r.proposal_id AND q.case_id=r.case_id
                      AND q.primary_id=p_actor AND c.assigned_coordinator_id=p_actor AND c.status='open'
                      AND p_actor<>r.actor_id AND u.disabled_at IS NULL AND 'coordinator'=ANY(u.roles)
                      AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                      AND NOT EXISTS(SELECT 1 FROM (VALUES ('events'),('intake')) needed(scope)
                        WHERE (needed.scope='events' OR EXISTS(
                            SELECT 1 FROM jsonb_array_elements(q.result_json->'tasks') w
                            WHERE w->>'taskId'=r.task_id AND w->>'kind'<>'coordinator_followup'))
                        AND NOT EXISTS(SELECT 1 FROM assignment s WHERE s.agency_id=r.agency_id
                            AND s.case_id=r.case_id AND s.agency_user_id=p_actor AND s.role='coordinator'
                            AND s.scope=needed.scope AND s.created_at<=p_now AND s."start"<=p_now
                            AND (s."end" IS NULL OR s."end">p_now))))
            $$;

            CREATE FUNCTION eisc_delegated_work_handoff(p_case text,p_actor text,p_report text,p_decision text,p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency(); r coordinator_delegated_work%ROWTYPE;
                h coordinator_delegated_work_handoff%ROWTYPE; now_at timestamptz; result jsonb;
                digest text; audit_action text;
            BEGIN
                SELECT * INTO r FROM coordinator_delegated_work d WHERE d.agency_id=a AND d.id=p_report AND d.case_id=p_case;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact delegated report required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM "case" WHERE agency_id=a AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=a AND id=p_actor FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF NOT eisc_authorize_delegated_handoff(r,p_actor,now_at)
                THEN RAISE EXCEPTION 'Current primary coordinator scope required' USING ERRCODE='42501'; END IF;
                SELECT * INTO h FROM coordinator_delegated_work_handoff x WHERE x.agency_id=a AND x.report_id=r.id;
                IF p_decision IS NULL THEN
                    IF p_finding IS NOT NULL THEN RAISE EXCEPTION 'Unexpected handoff finding' USING ERRCODE='22023'; END IF;
                    result:=jsonb_build_object('report',r.result_json,'handoff',h.result_json,
                        'status',CASE WHEN h.report_id IS NULL THEN 'awaiting_primary_review' ELSE h.decision END);
                    digest:=encode(sha256(convert_to(result::text,'UTF8')),'hex');
                    audit_action:='delegated_work_handoff_read';
                ELSE
                    IF p_decision NOT IN ('received_for_followup','needs_correction')
                        OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 1 AND 4000
                    THEN RAISE EXCEPTION 'Explicit nonclinical handoff disposition required' USING ERRCODE='22023'; END IF;
                    result:=jsonb_build_object('reportId',r.id,'caseId',r.case_id,'reviewerId',p_actor,
                        'decision',p_decision,'finding',btrim(p_finding),'status','handoff_only');
                    digest:=encode(sha256(convert_to(result::text,'UTF8')),'hex');
                    IF h.report_id IS NOT NULL THEN
                        IF h.request_hash<>digest THEN RAISE EXCEPTION 'Conflicting handoff decision' USING ERRCODE='23505'; END IF;
                        result:=h.result_json; audit_action:='delegated_work_handoff_replay';
                    ELSE
                        result:=result||jsonb_build_object('recordedAt',now_at);
                        INSERT INTO coordinator_delegated_work_handoff VALUES(a,r.id,p_actor,p_decision,digest,result,now_at);
                        audit_action:='delegated_work_handoff_recorded';
                    END IF;
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',audit_action,
                    'delegated_work',r.id,now_at,digest,p_actor,now_at);
                RETURN result;
            END $$;

            REVOKE ALL ON coordinator_delegated_work,coordinator_delegated_work_handoff FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_delegated_work_runtime_agency(),
                eisc_authorize_delegated_handoff(coordinator_delegated_work,text,timestamptz),
                eisc_record_delegated_work(text,text,text,text,text,text,timestamptz,text,text,timestamptz,text),
                eisc_delegated_work_handoff(text,text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Delegated work and handoff history must be retained.");
}
