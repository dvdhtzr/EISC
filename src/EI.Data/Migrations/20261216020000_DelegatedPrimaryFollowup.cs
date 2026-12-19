using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216020000_DelegatedPrimaryFollowup")]
public sealed class DelegatedPrimaryFollowup : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE coordinator_delegated_followup (
                agency_id text NOT NULL, report_id text NOT NULL, case_id text NOT NULL,
                event_id text NOT NULL, actor_id text NOT NULL, created_at timestamptz NOT NULL,
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                PRIMARY KEY(agency_id,report_id), UNIQUE(agency_id,event_id),
                FOREIGN KEY(agency_id,report_id) REFERENCES coordinator_delegated_work_handoff(agency_id,report_id),
                FOREIGN KEY(agency_id,case_id,event_id) REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE coordinator_delegated_followup ENABLE ROW LEVEL SECURITY;
            ALTER TABLE coordinator_delegated_followup FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON coordinator_delegated_followup
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON coordinator_delegated_followup
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON coordinator_delegated_followup
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            -- Link an already independently authored ordinary primary activity.
            -- This operation never creates an event, review, task closure or charge.
            CREATE FUNCTION eisc_delegated_primary_followup(p_case text,p_actor text,p_report text,p_event text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency(); r coordinator_delegated_work%ROWTYPE;
                h coordinator_delegated_work_handoff%ROWTYPE; f coordinator_delegated_followup%ROWTYPE;
                v event%ROWTYPE; t task%ROWTYPE; now_at timestamptz; result jsonb; audit_action text;
                current_event boolean;
            BEGIN
                SELECT * INTO r FROM coordinator_delegated_work WHERE agency_id=a AND id=p_report AND case_id=p_case;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact delegated report required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM "case" WHERE agency_id=a AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=a AND id=p_actor FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                PERFORM 1 FROM task WHERE agency_id=a AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF NOT eisc_authorize_delegated_handoff(r,p_actor,now_at)
                THEN RAISE EXCEPTION 'Current primary coordinator required' USING ERRCODE='42501'; END IF;
                SELECT * INTO h FROM coordinator_delegated_work_handoff WHERE agency_id=a AND report_id=r.id;
                SELECT * INTO f FROM coordinator_delegated_followup WHERE agency_id=a AND report_id=r.id;
                IF p_event IS NULL THEN
                    current_event:=f.report_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM event e
                        WHERE e.agency_id=a AND e.case_id=p_case AND e.prev_event_id=f.event_id);
                    result:=jsonb_build_object('reportId',r.id,'handoffDecision',h.decision,'link',f.result_json,
                        'status',CASE WHEN f.report_id IS NOT NULL AND NOT current_event THEN 'superseded_evidence_hold'
                            WHEN f.report_id IS NOT NULL THEN 'primary_followup_documented'
                            WHEN h.decision='needs_correction' THEN 'correction_hold'
                            WHEN h.decision='received_for_followup' THEN 'awaiting_primary_followup'
                            ELSE 'awaiting_handoff' END);
                    audit_action:='delegated_followup_read';
                ELSE
                    IF h.decision IS DISTINCT FROM 'received_for_followup' OR h.reviewer_id<>p_actor
                    THEN RAISE EXCEPTION 'Accepted handoff required' USING ERRCODE='23514'; END IF;
                    IF f.report_id IS NOT NULL AND f.event_id<>p_event
                    THEN RAISE EXCEPTION 'Conflicting followup link' USING ERRCODE='23505'; END IF;
                    SELECT * INTO v FROM event WHERE agency_id=a AND case_id=p_case AND id=p_event FOR SHARE;
                    IF NOT FOUND OR v.author_id<>p_actor OR v.bt_effective_at<r.occurred_at OR v.bt_effective_at<h.created_at
                        OR v.st_known_at<h.created_at OR v.bt_effective_at>now_at OR v.st_known_at>now_at
                        OR v.start_ts>now_at OR v.end_ts>now_at
                        OR (v.start_ts IS NOT NULL AND v.end_ts IS NOT NULL AND v.end_ts<=v.start_ts)
                        OR v.kind<>'service_coordination' OR v.channel NOT IN ('live_phone','in_person')
                        OR v.papone_json->'content'->>'participantId' IS DISTINCT FROM v.participant_id
                        OR coalesce(length(btrim(v.papone_json->'content'->>'participantResponse')),0)=0
                        OR NOT EXISTS(SELECT 1 FROM person p WHERE p.agency_id=a AND p.id=v.participant_id
                            AND p.kind='parent' AND p.verified_identity)
                        OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) x WHERE x->>'attributedTo'='parent')
                        OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) x
                            WHERE x->>'id'='delegated_followup:'||r.id AND x->>'attributedTo' IN ('osc',p_actor)
                              AND length(btrim(x->>'text'))>0)
                        OR EXISTS(SELECT 1 FROM event s WHERE s.agency_id=a AND s.case_id=p_case AND s.prev_event_id=v.id)
                    THEN RAISE EXCEPTION 'Current explicit primary followup evidence required' USING ERRCODE='23514'; END IF;
                    IF f.report_id IS NOT NULL THEN
                        result:=f.result_json; audit_action:='delegated_followup_replay';
                    ELSE
                        SELECT * INTO t FROM task WHERE agency_id=a AND case_id=p_case AND id=r.task_id;
                        IF NOT FOUND OR t.owner_id<>p_actor OR t.status<>'open'
                            OR t.due_at IS DISTINCT FROM (r.result_json->>'originalDueAt')::timestamptz
                            OR t.deadline_basis IS DISTINCT FROM r.result_json->>'originalDeadlineBasis'
                        THEN RAISE EXCEPTION 'Original open task required' USING ERRCODE='23514'; END IF;
                        result:=jsonb_build_object('reportId',r.id,'caseId',p_case,'taskId',r.task_id,'eventId',v.id,
                            'actorId',p_actor,'occurredAt',v.bt_effective_at,'recordedAt',now_at,
                            'originalDueAt',t.due_at,'originalDeadlineBasis',t.deadline_basis,
                            'status','primary_followup_documented','closureAuthority','unchanged');
                        INSERT INTO coordinator_delegated_followup VALUES(a,r.id,p_case,v.id,p_actor,now_at,result);
                        audit_action:='delegated_followup_linked';
                    END IF;
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',audit_action,
                    'delegated_work',r.id,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),p_actor,now_at);
                RETURN result;
            END $$;
            REVOKE ALL ON coordinator_delegated_followup FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_delegated_primary_followup(text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Delegated followup history must be retained.");
}
