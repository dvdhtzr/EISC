using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216000000_TemporaryCoordinatorCoverage")]
public sealed class TemporaryCoordinatorCoverage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- A bounded operational assignment ledger, distinct from ordinary
            -- coordinator event/clinical authority and emergency access.
            CREATE TABLE coordinator_temporary_coverage (
                agency_id text NOT NULL, proposal_id text NOT NULL,
                login_name name NOT NULL, starts_at timestamptz NOT NULL,
                ends_at timestamptz NOT NULL CHECK(isfinite(ends_at) AND ends_at>starts_at),
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                PRIMARY KEY(agency_id,proposal_id),
                FOREIGN KEY(agency_id,proposal_id) REFERENCES coordinator_coverage_proposal(agency_id,id),
                FOREIGN KEY(login_name) REFERENCES coordinator_coverage_principal(login_name)
            );
            CREATE TABLE coordinator_temporary_coverage_revocation (
                agency_id text NOT NULL, proposal_id text NOT NULL,
                revoked_at timestamptz NOT NULL, reason text NOT NULL,
                PRIMARY KEY(agency_id,proposal_id),
                FOREIGN KEY(agency_id,proposal_id) REFERENCES coordinator_temporary_coverage(agency_id,proposal_id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['coordinator_temporary_coverage','coordinator_temporary_coverage_revocation'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
                    EXECUTE format('CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting(''eisc.agency_id'',true)) WITH CHECK (agency_id=current_setting(''eisc.agency_id'',true))',t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()',t);
                END LOOP;
            END $$;

            CREATE FUNCTION eisc_invalidate_temporary_coverage()
            RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF ROW(OLD.disabled_at,OLD.roles,OLD.argon2_hash,OLD.totp_secret,OLD.username,OLD.person_id)
                    IS DISTINCT FROM ROW(NEW.disabled_at,NEW.roles,NEW.argon2_hash,NEW.totp_secret,NEW.username,NEW.person_id)
                THEN
                    INSERT INTO coordinator_temporary_coverage_revocation(agency_id,proposal_id,revoked_at,reason)
                    SELECT g.agency_id,g.proposal_id,clock_timestamp(),'account_lifecycle_changed'
                    FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal p
                      ON p.agency_id=g.agency_id AND p.id=g.proposal_id
                    WHERE g.agency_id=OLD.agency_id AND OLD.id IN (p.approver_id,p.target_id,p.primary_id)
                      AND g.ends_at>clock_timestamp()
                    ON CONFLICT DO NOTHING;
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER temporary_coverage_account_invalidation AFTER UPDATE ON user_account
                FOR EACH ROW EXECUTE FUNCTION eisc_invalidate_temporary_coverage();

            CREATE FUNCTION eisc_invalidate_temporary_coverage_assignment()
            RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF TG_OP='UPDATE' THEN
                    IF to_jsonb(OLD)=to_jsonb(NEW) THEN RETURN NEW; END IF;
                END IF;
                INSERT INTO coordinator_temporary_coverage_revocation(agency_id,proposal_id,revoked_at,reason)
                SELECT g.agency_id,g.proposal_id,clock_timestamp(),'source_or_approval_assignment_changed'
                FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal p
                  ON p.agency_id=g.agency_id AND p.id=g.proposal_id
                WHERE g.agency_id=OLD.agency_id AND p.case_id=OLD.case_id
                    AND g.ends_at>clock_timestamp()
                    AND ((p.result_json->'approvalAssignmentIds') ? OLD.id OR EXISTS(
                        SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                        WHERE s->>'priorAssignmentId'=OLD.id))
                ON CONFLICT DO NOTHING;
                IF TG_OP='DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER temporary_coverage_assignment_invalidation AFTER UPDATE OR DELETE ON assignment
                FOR EACH ROW EXECUTE FUNCTION eisc_invalidate_temporary_coverage_assignment();

            -- Private helper: authenticated entry points lock the authoritative rows.
            CREATE FUNCTION eisc_temporary_coverage_snapshot_current(
                p coordinator_coverage_proposal,p_login name,p_now timestamptz)
            RETURNS boolean LANGUAGE plpgsql STABLE SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE ending timestamptz:=(p.result_json->>'endsAt')::timestamptz;
            BEGIN
                IF p.result_json->>'mode'<>'temporary_coverage' OR ending IS NULL
                    OR NOT isfinite(ending) OR ending<=p_now OR p.created_at>p_now
                    OR NOT EXISTS(
                        SELECT 1 FROM coordinator_coverage_principal m JOIN user_account u
                          ON u.agency_id=m.agency_id AND u.id=m.actor_id
                        JOIN user_account target ON target.agency_id=m.agency_id AND target.id=p.target_id
                        JOIN user_account primary_account ON primary_account.agency_id=m.agency_id AND primary_account.id=p.primary_id
                        WHERE m.login_name=p_login AND m.agency_id=p.agency_id AND m.actor_id=p.approver_id
                          AND m.revoked_at IS NULL AND m.created_at<=p.created_at
                          AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                          AND target.disabled_at IS NULL AND 'coordinator'=ANY(target.roles)
                          AND target.argon2_hash IS NOT NULL AND target.totp_secret IS NOT NULL
                          AND u.person_id<>target.person_id AND primary_account.person_id<>target.person_id
                          AND u.person_id<>primary_account.person_id)
                    OR NOT EXISTS(SELECT 1 FROM "case" c WHERE c.agency_id=p.agency_id AND c.id=p.case_id
                        AND c.status='open' AND c.assigned_coordinator_id=p.primary_id
                        AND c.referral_date=(p.result_json->>'originalReferralDate')::date)
                    OR (SELECT coalesce(jsonb_agg(a.id ORDER BY a.id),'[]'::jsonb) FROM assignment a
                        WHERE a.agency_id=p.agency_id AND a.case_id=p.case_id AND a.agency_user_id=p.approver_id
                        AND a.role='supervisor' AND a.scope='coordination_assignment' AND a.created_at<=p_now
                        AND a."start"<=p_now AND (a."end" IS NULL OR a."end">p_now))
                        IS DISTINCT FROM p.result_json->'approvalAssignmentIds'
                THEN RETURN false; END IF;
                -- Withhold all clinical, document and consent authority. The
                -- selected nonclinical worklist never grants ordinary event access.
                IF jsonb_array_length(p.result_json->'scopes') NOT BETWEEN 1 AND 2
                    OR jsonb_array_length(p.result_json->'tasks')<1
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                        WHERE s->>'scope' NOT IN ('events','intake') OR NOT EXISTS(
                            SELECT 1 FROM assignment a WHERE a.agency_id=p.agency_id AND a.case_id=p.case_id
                              AND a.id=s->>'priorAssignmentId' AND a.agency_user_id=p.primary_id
                              AND a.role='coordinator' AND a.scope=s->>'scope'
                              AND a."start"=(s->>'originalStartsAt')::timestamptz
                              AND a."end" IS NOT DISTINCT FROM (s->>'originalEndsAt')::timestamptz
                              AND a.created_at<=p_now AND a."start"<=p_now AND (a."end" IS NULL OR a."end">=ending)))
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'scopes') s
                        JOIN assignment a ON a.agency_id=p.agency_id AND a.case_id=p.case_id AND a.scope=s->>'scope'
                        WHERE a.role='coordinator' AND a.agency_user_id<>p.primary_id
                          AND a."start"<ending AND (a."end" IS NULL OR a."end">p_now))
                    OR EXISTS(SELECT 1 FROM jsonb_array_elements(p.result_json->'tasks') w
                        WHERE w->>'kind' NOT IN ('initial_contact','initial_appointment','referral_day_45','coordinator_followup')
                          OR NOT EXISTS(SELECT 1 FROM task t WHERE t.agency_id=p.agency_id AND t.case_id=p.case_id
                              AND t.id=w->>'taskId' AND t.owner_id=p.primary_id AND t.kind=w->>'kind'
                              AND t.status='open' AND t.closing_evidence_event_id IS NULL
                              AND t.due_at=(w->>'originalDueAt')::timestamptz
                              AND t.deadline_basis=w->>'originalDeadlineBasis'
                              AND t.service_id IS NOT DISTINCT FROM w->>'serviceId'
                              AND t.created_at=(w->>'knownAt')::timestamptz AND t.created_at<=p_now
                              AND NOT EXISTS(SELECT 1 FROM task_close_receipt r WHERE r.agency_id=t.agency_id AND r.task_id=t.id)))
                THEN RETURN false; END IF;
                RETURN true;
            END $$;

            CREATE FUNCTION eisc_activate_temporary_coverage(p_case text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE m coordinator_coverage_principal%ROWTYPE; p coordinator_coverage_proposal%ROWTYPE;
                g coordinator_temporary_coverage%ROWTYPE; now_at timestamptz; ending timestamptz;
                result jsonb; event_action text;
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
                SELECT * INTO p FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id
                    AND case_id=p_case AND id=p_id AND approver_id=m.actor_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact proposal required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM "case" WHERE agency_id=m.agency_id AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=m.agency_id AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM task WHERE agency_id=m.agency_id AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF NOT eisc_temporary_coverage_snapshot_current(p,m.login_name,now_at)
                THEN RAISE EXCEPTION 'Temporary coverage snapshot or authority no longer eligible' USING ERRCODE='23514'; END IF;
                SELECT * INTO g FROM coordinator_temporary_coverage WHERE agency_id=m.agency_id AND proposal_id=p_id;
                IF FOUND THEN
                    IF g.login_name<>m.login_name OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                        WHERE r.agency_id=g.agency_id AND r.proposal_id=g.proposal_id)
                    THEN RAISE EXCEPTION 'Coverage activation revoked' USING ERRCODE='42501'; END IF;
                    result:=g.result_json;
                    event_action:='temporary_coverage_replay';
                ELSE
                    IF p.version<>(SELECT max(version) FROM coordinator_coverage_proposal WHERE agency_id=m.agency_id AND case_id=p_case)
                        OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage x JOIN coordinator_coverage_proposal q
                            ON q.agency_id=x.agency_id AND q.id=x.proposal_id
                            WHERE x.agency_id=m.agency_id AND q.case_id=p_case AND x.ends_at>now_at
                            AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                                WHERE r.agency_id=x.agency_id AND r.proposal_id=x.proposal_id))
                    THEN RAISE EXCEPTION 'Stale proposal or overlapping temporary coverage' USING ERRCODE='23514'; END IF;
                    ending:=(p.result_json->>'endsAt')::timestamptz;
                    result:=jsonb_build_object('status','temporary_coverage_activated','proposalId',p.id,'caseId',p.case_id,
                        'primaryId',p.primary_id,'targetId',p.target_id,'startsAt',now_at,'endsAt',ending,
                        'originalReferralDate',p.result_json->'originalReferralDate',
                        'tasks',p.result_json->'tasks','scopes',p.result_json->'scopes','access','selected_task_metadata_only');
                    INSERT INTO coordinator_temporary_coverage VALUES(m.agency_id,p.id,m.login_name,now_at,ending,result);
                    event_action:='temporary_coverage_activated';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(m.agency_id,replace(gen_random_uuid()::text,'-',''),m.actor_id,'coordination',event_action,
                    'temporary_coverage',p.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),m.actor_id,now_at);
                RETURN result;
            END $$;

            -- The trusted runtime supplies the already-authenticated actor.
            CREATE FUNCTION eisc_read_temporary_coverage(p_case text,p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE agency text:=current_setting('eisc.agency_id',true); p coordinator_coverage_proposal%ROWTYPE;
                g coordinator_temporary_coverage%ROWTYPE; now_at timestamptz; result jsonb;
            BEGIN
                IF coalesce(agency,'')='' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_runtime','MEMBER')
                    OR pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                THEN RAISE EXCEPTION 'Restricted runtime required' USING ERRCODE='42501'; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||agency,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||agency,0));
                SELECT x.* INTO g FROM coordinator_temporary_coverage x JOIN coordinator_coverage_proposal q
                    ON q.agency_id=x.agency_id AND q.id=x.proposal_id
                    WHERE x.agency_id=agency AND q.case_id=p_case AND q.target_id=p_actor
                    AND x.starts_at<=clock_timestamp() AND x.ends_at>clock_timestamp()
                    AND NOT EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r
                        WHERE r.agency_id=x.agency_id AND r.proposal_id=x.proposal_id);
                IF NOT FOUND THEN RAISE EXCEPTION 'No active delegated coverage' USING ERRCODE='42501'; END IF;
                SELECT * INTO p FROM coordinator_coverage_proposal WHERE agency_id=agency AND id=g.proposal_id;
                PERFORM 1 FROM coordinator_coverage_principal WHERE login_name=g.login_name FOR SHARE;
                PERFORM 1 FROM "case" WHERE agency_id=agency AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=agency AND id IN(p.primary_id,p.target_id,p.approver_id) FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=agency AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM task WHERE agency_id=agency AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF g.ends_at<=now_at OR NOT eisc_temporary_coverage_snapshot_current(p,g.login_name,now_at)
                    OR EXISTS(SELECT 1 FROM coordinator_temporary_coverage_revocation r WHERE r.agency_id=agency AND r.proposal_id=p.id)
                THEN RAISE EXCEPTION 'No current delegated coverage' USING ERRCODE='42501'; END IF;
                result:=jsonb_build_object('status','active_task_coverage','caseId',p_case,'proposalId',p.id,
                    'startsAt',g.starts_at,'endsAt',g.ends_at,'tasks',(
                        SELECT jsonb_agg(jsonb_build_object('taskId',w->'taskId','kind',w->'kind',
                            'originalDueAt',w->'originalDueAt','originalDeadlineBasis',w->'originalDeadlineBasis',
                            'priorOwnerId',w->'priorOwnerId') ORDER BY w->>'taskId')
                        FROM jsonb_array_elements(p.result_json->'tasks') w));
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(agency,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination','temporary_coverage_read',
                    'temporary_coverage',p.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),p_actor,now_at);
                RETURN result;
            END $$;
            REVOKE ALL ON coordinator_temporary_coverage,coordinator_temporary_coverage_revocation FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_invalidate_temporary_coverage(),eisc_invalidate_temporary_coverage_assignment(),
                eisc_temporary_coverage_snapshot_current(coordinator_coverage_proposal,name,timestamptz),
                eisc_activate_temporary_coverage(text,text),eisc_read_temporary_coverage(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Temporary coordinator coverage and revocation history must be retained.");
}
