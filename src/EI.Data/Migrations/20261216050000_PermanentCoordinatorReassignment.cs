using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216050000_PermanentCoordinatorReassignment")]
public sealed class PermanentCoordinatorReassignment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE coordinator_permanent_reassignment (
                agency_id text NOT NULL, proposal_id text NOT NULL, case_id text NOT NULL,
                login_name name NOT NULL, previous_primary_id text NOT NULL, target_id text NOT NULL,
                activated_at timestamptz NOT NULL, transaction_id bigint NOT NULL,
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                PRIMARY KEY(agency_id,proposal_id),
                FOREIGN KEY(agency_id,proposal_id) REFERENCES coordinator_coverage_proposal(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(login_name) REFERENCES coordinator_coverage_principal(login_name)
            );
            ALTER TABLE coordinator_permanent_reassignment ENABLE ROW LEVEL SECURITY;
            ALTER TABLE coordinator_permanent_reassignment FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON coordinator_permanent_reassignment
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON coordinator_permanent_reassignment
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON coordinator_permanent_reassignment
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE OR REPLACE FUNCTION eisc_guard_task_closure()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                -- Only the exact owner-only transition described by an immutable
                -- receipt inserted in this transaction by the restricted definer.
                IF OLD.owner_id IS DISTINCT FROM NEW.owner_id THEN
                    IF current_user=session_user OR NOT pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                        OR OLD.status<>'open' OR OLD.closing_evidence_event_id IS NOT NULL
                        OR (to_jsonb(OLD)-'owner_id') IS DISTINCT FROM (to_jsonb(NEW)-'owner_id')
                        OR NOT EXISTS(SELECT 1 FROM coordinator_permanent_reassignment r
                            WHERE r.agency_id=OLD.agency_id AND r.case_id=OLD.case_id
                            AND r.login_name=session_user AND r.transaction_id=txid_current()
                            AND r.previous_primary_id=OLD.owner_id AND r.target_id=NEW.owner_id
                            AND EXISTS(SELECT 1 FROM jsonb_array_elements(r.result_json->'tasks') w
                                WHERE w->'before'=to_jsonb(OLD) AND w->'after'=to_jsonb(NEW)))
                    THEN RAISE EXCEPTION 'Exact reassignment receipt required' USING ERRCODE='23514'; END IF;
                    RETURN NEW;
                END IF;
                IF OLD.kind NOT IN (
                       'coordinator_followup',
                       'confirm_first_visit',
                       'obtain_signed_health_evidence',
                       'initial_contact','initial_appointment')
                   OR OLD.status <> 'open'
                   OR OLD.closing_evidence_event_id IS NOT NULL
                   OR NEW.status <> 'closed'
                   OR NEW.closing_evidence_event_id IS NULL
                   OR (
                       to_jsonb(OLD) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   ) IS DISTINCT FROM (
                       to_jsonb(NEW) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   )
                THEN
                    RAISE EXCEPTION
                        'Invalid task closure transition'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM task_close_receipt r
                    LEFT JOIN case_stage_evidence e
                      ON e.agency_id = r.agency_id
                     AND e.id = r.stage_evidence_id
                    LEFT JOIN event v
                      ON v.agency_id = r.agency_id
                     AND v.case_id = r.case_id
                     AND v.id = r.event_id
                    WHERE r.agency_id = OLD.agency_id
                      AND r.case_id = OLD.case_id
                      AND r.task_id = OLD.id
                      AND r.actor_id = OLD.owner_id
                      AND r.event_id =
                          NEW.closing_evidence_event_id
                      AND (
                          (
                              OLD.kind = 'coordinator_followup'
                              AND r.stage_evidence_id IS NULL
                          )
                          OR (
                              OLD.kind IN ('initial_contact','initial_appointment')
                              AND r.stage_evidence_id = eisc_intake_completion_review(
                                  OLD.id,r.event_id,r.actor_id)
                          )
                          OR (
                              e.case_id = OLD.case_id
                              AND e.event_id = r.event_id
                              AND e.blob_id = v.source_blob_id
                              AND (
                                  (
                                      OLD.kind =
                                          'confirm_first_visit'
                                      AND e.kind =
                                          'verified_first_visit'
                                      AND e.service_id =
                                          OLD.service_id
                                      AND v.kind = 'first_visit'
                                  )
                                  OR (
                                      OLD.kind =
                                          'obtain_signed_health_evidence'
                                      AND e.kind =
                                          'signed_health_evidence'
                                      AND e.service_id IS NULL
                                      AND v.kind =
                                          'signed_health_evidence_received'
                                  )
                              )
                          )
                      )
                )
                THEN
                    RAISE EXCEPTION
                        'Exact task closure evidence required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE FUNCTION eisc_activate_permanent_reassignment(p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal%ROWTYPE; p coordinator_coverage_proposal%ROWTYPE;
                c "case"%ROWTYPE; prior coordinator_permanent_reassignment%ROWTYPE;
                now_at timestamptz; sources text[]; work text[]; result jsonb;
                grants jsonb; tasks jsonb; action_name text; changed integer;
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_runtime','MEMBER')
                    OR pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                THEN RAISE EXCEPTION 'Dedicated coverage operator required' USING ERRCODE='42501'; END IF;
                SELECT * INTO m FROM coordinator_coverage_principal WHERE login_name=session_user AND revoked_at IS NULL;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active coverage binding required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',m.agency_id,true);
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||m.agency_id,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||m.agency_id,0));
                PERFORM 1 FROM coordinator_coverage_principal WHERE login_name=session_user AND revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active coverage binding required' USING ERRCODE='42501'; END IF;
                SELECT * INTO p FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case
                    AND id=p_id AND approver_id=m.actor_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact authorized proposal required' USING ERRCODE='42501'; END IF;
                SELECT * INTO c FROM "case" WHERE agency_id=m.agency_id AND id=p_case FOR UPDATE;
                PERFORM 1 FROM user_account WHERE agency_id=m.agency_id AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=m.agency_id AND case_id=p_case FOR UPDATE;
                PERFORM 1 FROM task WHERE agency_id=m.agency_id AND case_id=p_case FOR UPDATE;
                now_at:=clock_timestamp();
                IF m.created_at>p.created_at OR NOT EXISTS(SELECT 1 FROM user_account u
                    WHERE u.agency_id=m.agency_id AND u.id=m.actor_id AND u.disabled_at IS NULL
                    AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                    OR (SELECT coalesce(jsonb_agg(a.id ORDER BY a.id),'[]'::jsonb) FROM assignment a
                        WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.agency_user_id=m.actor_id
                        AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=now_at
                        AND a."start"<=now_at AND (a."end" IS NULL OR a."end">now_at))
                        IS DISTINCT FROM p.result_json->'approvalAssignmentIds'
                THEN RAISE EXCEPTION 'Current original supervisory authority required' USING ERRCODE='42501'; END IF;
                SELECT * INTO prior FROM coordinator_permanent_reassignment WHERE agency_id=m.agency_id AND proposal_id=p_id;
                IF FOUND THEN
                    IF prior.login_name<>session_user THEN RAISE EXCEPTION 'Exact original login required' USING ERRCODE='42501'; END IF;
                    result:=prior.result_json;
                    action_name:='permanent_reassignment_replay';
                ELSE
                    IF p.result_json->>'mode'<>'permanent_reassignment' OR p.created_at>now_at
                        OR c.status<>'open' OR c.assigned_coordinator_id IS DISTINCT FROM p.primary_id
                        OR c.referral_date IS DISTINCT FROM (p.result_json->>'originalReferralDate')::date
                        OR p.version<>(SELECT max(version) FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case)
                        OR NOT EXISTS(SELECT 1 FROM user_account u
                            JOIN user_account previous_account ON previous_account.agency_id=u.agency_id AND previous_account.id=p.primary_id
                            JOIN user_account supervisor ON supervisor.agency_id=u.agency_id AND supervisor.id=m.actor_id
                            WHERE u.agency_id=m.agency_id AND u.id=p.target_id AND u.disabled_at IS NULL
                            AND 'coordinator'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                            AND u.person_id<>previous_account.person_id AND u.person_id<>supervisor.person_id
                            AND previous_account.person_id<>supervisor.person_id)
                    THEN RAISE EXCEPTION 'Current exact permanent snapshot required' USING ERRCODE='23514'; END IF;
                    SELECT array_agg(s->>'priorAssignmentId' ORDER BY s->>'priorAssignmentId') INTO sources
                        FROM jsonb_array_elements(p.result_json->'scopes') s;
                    SELECT coalesce(array_agg(w->>'taskId' ORDER BY w->>'taskId'),ARRAY[]::text[]) INTO work
                        FROM jsonb_array_elements(p.result_json->'tasks') w;
                    IF sources IS NULL OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s WHERE s->>'scope'='events')
                        OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                            WHERE s->>'scope' NOT IN ('events','intake','evaluation','staffing','plans','consents','transition','review')
                            OR NOT EXISTS(SELECT 1 FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                                AND a.id=s->>'priorAssignmentId' AND a.agency_user_id=p.primary_id AND a.role='coordinator'
                                AND a.scope=s->>'scope' AND a."start"=(s->>'originalStartsAt')::timestamptz
                                AND a."end" IS NOT DISTINCT FROM (s->>'originalEndsAt')::timestamptz
                                AND a.created_at<=now_at AND a."start"<=now_at AND (a."end" IS NULL OR a."end">now_at)))
                        OR EXISTS(SELECT 1 FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case
                            AND a.role='coordinator' AND a.agency_user_id=p.primary_id AND (a."end" IS NULL OR a."end">now_at)
                            AND (a."start">now_at OR a.created_at>now_at OR NOT(a.id=ANY(sources))))
                        OR EXISTS(SELECT 1 FROM assignment a JOIN assignment b ON b.agency_id=a.agency_id AND b.case_id=a.case_id
                            AND b.id=ANY(sources) AND b.scope=a.scope
                            WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.role='coordinator' AND a.agency_user_id<>p.primary_id
                            AND (a."end" IS NULL OR a."end">now_at) AND (b."end" IS NULL OR a."start"<b."end"))
                        OR EXISTS(SELECT 1 FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.owner_id=p.primary_id
                            AND t.status='open' AND (t.created_at>now_at OR NOT(t.id=ANY(work))))
                        OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'tasks') w
                            WHERE NOT EXISTS(SELECT 1 FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case
                                AND t.id=w->>'taskId' AND t.owner_id=p.primary_id AND t.status='open'
                                AND t.closing_evidence_event_id IS NULL AND t.kind=w->>'kind'
                                AND t.due_at=(w->>'originalDueAt')::timestamptz AND t.deadline_basis=w->>'originalDeadlineBasis'
                                AND t.service_id IS NOT DISTINCT FROM w->>'serviceId' AND t.created_at=(w->>'knownAt')::timestamptz
                                AND t.created_at<=now_at AND NOT EXISTS(SELECT 1 FROM task_close_receipt r WHERE r.agency_id=t.agency_id AND r.task_id=t.id)
                                AND EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s WHERE s->>'scope'=
                                    CASE WHEN t.kind IN ('initial_contact','initial_appointment','referral_day_45','mde_packet') THEN 'intake'
                                         WHEN t.kind='obtain_signed_health_evidence' THEN 'evaluation'
                                         WHEN t.kind='coordinator_followup' THEN 'events' ELSE NULL END)))
                    THEN RAISE EXCEPTION 'Assignment or task snapshot changed' USING ERRCODE='23514'; END IF;
                    -- No silent abandonment of active delegated work, unresolved browser outcomes
                    -- or historical primary-specific reporting/review rights.
                    IF EXISTS(SELECT 1 FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal q
                        ON q.agency_id=g.agency_id AND q.id=g.proposal_id WHERE g.agency_id=m.agency_id AND q.case_id=p_case
                        AND g.ends_at>now_at AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                            WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id))
                        OR EXISTS(SELECT 1 FROM coordinator_delegated_work d WHERE d.agency_id=m.agency_id AND d.case_id=p_case)
                        OR EXISTS(SELECT 1 FROM referral_exception_report r WHERE r.agency_id=m.agency_id AND r.case_id=p_case)
                        OR EXISTS(SELECT 1 FROM browser_mutation_pending b WHERE b.agency_id=m.agency_id
                            AND b.actor_id IN(p.primary_id,p.target_id))
                    THEN RAISE EXCEPTION 'Outstanding or primary-specific evidence requires handover reconciliation' USING ERRCODE='23514'; END IF;

                    SELECT coalesce(jsonb_agg(jsonb_build_object('before',to_jsonb(a),
                        'ended',to_jsonb(a)||jsonb_build_object('end',now_at),
                        'successorId','reassign-'||p.id||'-'||a.scope) ORDER BY a.id),'[]'::jsonb) INTO grants
                        FROM assignment a WHERE a.agency_id=m.agency_id AND a.case_id=p_case AND a.id=ANY(sources);
                    SELECT coalesce(jsonb_agg(jsonb_build_object('before',to_jsonb(t),
                        'after',to_jsonb(t)||jsonb_build_object('owner_id',p.target_id)) ORDER BY t.id),'[]'::jsonb) INTO tasks
                        FROM task t WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=ANY(work);
                    result:=jsonb_build_object('status','permanent_reassignment_activated','proposalId',p.id,'caseId',p.case_id,
                        'previousPrimaryId',p.primary_id,'targetId',p.target_id,'activatedAt',now_at,
                        'originalReferralDate',p.result_json->'originalReferralDate','assignments',grants,'tasks',tasks,
                        'authority','existing_scopes_only','closureAuthority','unchanged');
                    INSERT INTO coordinator_permanent_reassignment VALUES(m.agency_id,p.id,p_case,m.login_name,
                        p.primary_id,p.target_id,now_at,txid_current(),result);
                    UPDATE assignment SET "end"=now_at WHERE agency_id=m.agency_id AND case_id=p_case AND id=ANY(sources);
                    GET DIAGNOSTICS changed=ROW_COUNT;
                    IF changed<>cardinality(sources) THEN RAISE EXCEPTION 'Assignment change mismatch'; END IF;
                    INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start","end",approver_id,created_by,created_at)
                    SELECT m.agency_id,'reassign-'||p.id||'-'||(s->>'scope'),p_case,p.target_id,'coordinator',s->>'scope',
                        now_at,(s->>'originalEndsAt')::timestamptz,m.actor_id,m.actor_id,now_at
                        FROM jsonb_array_elements(p.result_json->'scopes') s;
                    UPDATE task SET owner_id=p.target_id WHERE agency_id=m.agency_id AND case_id=p_case AND id=ANY(work);
                    GET DIAGNOSTICS changed=ROW_COUNT;
                    IF changed<>cardinality(work) THEN RAISE EXCEPTION 'Task change mismatch'; END IF;
                    UPDATE "case" SET assigned_coordinator_id=p.target_id WHERE agency_id=m.agency_id AND id=p_case;
                    action_name:='permanent_reassignment_activated';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',action_name,
                    'permanent_reassignment',p.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),m.actor_id,now_at);
                RETURN result;
            END $$;
            -- Historical task projection is limited to currently authorized,
            -- currently owned tasks; it never grants historical case access.
            CREATE FUNCTION eisc_reassignment_owners_as_of(p_case text,p_actor text,p_as_of timestamptz)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency(); now_at timestamptz:=clock_timestamp(); result jsonb;
            BEGIN
                IF p_as_of IS NULL OR p_as_of>now_at OR NOT EXISTS(
                    SELECT 1 FROM user_account u JOIN assignment s ON s.agency_id=u.agency_id AND s.agency_user_id=u.id
                    WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'coordinator'=ANY(u.roles)
                    AND s.case_id=p_case AND s.role='coordinator' AND s.scope='events'
                    AND s.created_at<=now_at AND s."start"<=now_at AND (s."end" IS NULL OR s."end">now_at))
                THEN RAISE EXCEPTION 'Live event scope required' USING ERRCODE='42501'; END IF;
                SELECT coalesce(jsonb_object_agg(task_id,owner_id),'{}'::jsonb) INTO result
                FROM (SELECT DISTINCT ON(t.id) t.id AS task_id,w->'before'->>'owner_id' AS owner_id
                    FROM task t JOIN coordinator_permanent_reassignment r ON r.agency_id=t.agency_id AND r.case_id=t.case_id
                    CROSS JOIN LATERAL jsonb_array_elements(r.result_json->'tasks') w
                    WHERE t.agency_id=a AND t.case_id=p_case AND t.owner_id=p_actor AND t.created_at<=p_as_of
                    AND r.activated_at>p_as_of AND w->'before'->>'id'=t.id
                    ORDER BY t.id,r.activated_at,r.proposal_id) h;
                RETURN result;
            END $$;
            REVOKE ALL ON FUNCTION eisc_reassignment_owners_as_of(text,text,timestamptz) FROM PUBLIC;
            REVOKE ALL ON coordinator_permanent_reassignment FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_activate_permanent_reassignment(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Permanent reassignment history must be retained.");
}
