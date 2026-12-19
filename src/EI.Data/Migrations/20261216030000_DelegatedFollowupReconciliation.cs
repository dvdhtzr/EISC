using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216030000_DelegatedFollowupReconciliation")]
public sealed class DelegatedFollowupReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE coordinator_delegated_followup_reconciliation (
                agency_id text NOT NULL, report_id text NOT NULL, case_id text NOT NULL,
                event_id text NOT NULL, review_id text NOT NULL, actor_id text NOT NULL,
                created_at timestamptz NOT NULL, result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                PRIMARY KEY(agency_id,report_id,event_id), UNIQUE(agency_id,event_id), UNIQUE(agency_id,review_id),
                FOREIGN KEY(agency_id,report_id) REFERENCES coordinator_delegated_followup(agency_id,report_id),
                FOREIGN KEY(agency_id,case_id,event_id) REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY(agency_id,review_id) REFERENCES intake_milestone_reconciliation(agency_id,id),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE coordinator_delegated_followup_reconciliation ENABLE ROW LEVEL SECURITY;
            ALTER TABLE coordinator_delegated_followup_reconciliation FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON coordinator_delegated_followup_reconciliation
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON coordinator_delegated_followup_reconciliation
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON coordinator_delegated_followup_reconciliation
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_delegated_followup_reconciliation(p_case text,p_actor text,p_report text,p_event text,p_review text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency();
                base jsonb; result jsonb; q intake_milestone_reconciliation%ROWTYPE;
                retained coordinator_delegated_followup_reconciliation%ROWTYPE;
                audit_action text; now_at timestamptz;
            BEGIN
                IF (p_event IS NULL)<>(p_review IS NULL) OR p_event='' OR p_review=''
                THEN RAISE EXCEPTION 'Exact event and independent receipt required' USING ERRCODE='23514'; END IF;
                -- Reuse exact report/current primary authorization and the existing locks.
                -- The immutable original link is never rewritten.
                base:=eisc_delegated_primary_followup(p_case,p_actor,p_report,NULL);
                IF base->>'status'<>'superseded_evidence_hold' THEN
                    IF p_event IS NULL THEN RETURN base; END IF;
                    RAISE EXCEPTION 'Superseded linked evidence required' USING ERRCODE='23514';
                END IF;
                now_at:=clock_timestamp();
                SELECT review.* INTO q
                FROM coordinator_delegated_followup f
                JOIN coordinator_delegated_work d ON d.agency_id=f.agency_id AND d.id=f.report_id AND d.case_id=f.case_id
                JOIN event original ON original.agency_id=f.agency_id AND original.case_id=f.case_id AND original.id=f.event_id
                JOIN task t ON t.agency_id=d.agency_id AND t.case_id=d.case_id AND t.id=d.task_id
                JOIN task_close_receipt c ON c.agency_id=t.agency_id AND c.case_id=t.case_id AND c.task_id=t.id
                    AND c.event_id=t.closing_evidence_event_id AND c.actor_id=p_actor
                JOIN event closed_event ON closed_event.agency_id=c.agency_id AND closed_event.case_id=c.case_id AND closed_event.id=c.event_id
                JOIN intake_milestone_reconciliation review ON review.agency_id=c.agency_id AND review.case_id=c.case_id
                    AND review.task_id=c.task_id AND review.closure_receipt_id=c.id
                JOIN event v ON v.agency_id=review.agency_id AND v.case_id=review.case_id AND v.id=review.event_id
                JOIN blob b ON b.agency_id=review.agency_id AND b.id=review.blob_id
                JOIN person participant ON participant.agency_id=v.agency_id AND participant.id=v.participant_id
                JOIN user_account reviewer ON reviewer.agency_id=review.agency_id AND reviewer.id=review.reviewer_id
                JOIN user_account primary_user ON primary_user.agency_id=f.agency_id AND primary_user.id=p_actor
                JOIN user_account delegate_user ON delegate_user.agency_id=d.agency_id AND delegate_user.id=d.actor_id
                WHERE f.agency_id=a AND f.case_id=p_case AND f.report_id=p_report AND f.actor_id=p_actor
                  AND t.owner_id=p_actor AND t.status='closed' AND t.kind IN ('initial_contact','initial_appointment')
                  AND t.service_id IS NULL AND c.stage_evidence_id IS NOT NULL
                  AND t.due_at IS NOT DISTINCT FROM (d.result_json->>'originalDueAt')::timestamptz
                  AND t.deadline_basis IS NOT DISTINCT FROM d.result_json->>'originalDeadlineBasis'
                  AND review.decision='verified' AND b.superseded_at IS NULL
                  AND review.created_at<=now_at AND review.created_at>=v.st_known_at AND review.created_at>=c.created_at
                  AND reviewer.person_id<>primary_user.person_id AND reviewer.person_id<>delegate_user.person_id
                  AND v.author_id=p_actor AND v.id<>original.id AND v.bt_effective_at=original.bt_effective_at
                  AND v.st_known_at<=now_at AND v.bt_effective_at<=now_at
                  AND v.kind=original.kind AND v.channel=original.channel
                  AND v.start_ts IS NOT DISTINCT FROM original.start_ts AND v.end_ts IS NOT DISTINCT FROM original.end_ts
                  AND v.participant_id=original.participant_id AND v.source_blob_id IS NOT DISTINCT FROM original.source_blob_id
                  AND v.confirmed_facts=original.confirmed_facts
                  AND participant.kind='parent' AND participant.verified_identity
                  AND v.papone_json->'content'->>'participantId'=v.participant_id
                  AND coalesce(length(btrim(v.papone_json->'content'->>'participantResponse')),0)>0
                  AND EXISTS(SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) x WHERE x->>'id'='delegated_followup:'||d.id
                    AND x->>'attributedTo' IN ('osc',p_actor) AND length(btrim(x->>'text'))>0)
                  AND NOT EXISTS(SELECT 1 FROM event s WHERE s.agency_id=a AND s.case_id=p_case AND s.prev_event_id=v.id)
                  AND NOT EXISTS(SELECT 1 FROM intake_milestone_reconciliation newer
                    WHERE newer.agency_id=a AND newer.task_id=t.id AND newer.event_id=v.id AND newer.version>review.version)
                  AND EXISTS(WITH RECURSIVE lineage(id,prev_event_id) AS (
                    SELECT v.id,v.prev_event_id UNION SELECT e.id,e.prev_event_id FROM event e JOIN lineage l ON e.id=l.prev_event_id
                    WHERE e.agency_id=a AND e.case_id=p_case)
                    SELECT 1 FROM lineage WHERE id=original.id)
                  AND EXISTS(WITH RECURSIVE lineage(id,prev_event_id) AS (
                    SELECT v.id,v.prev_event_id UNION SELECT e.id,e.prev_event_id FROM event e JOIN lineage l ON e.id=l.prev_event_id
                    WHERE e.agency_id=a AND e.case_id=p_case)
                    SELECT 1 FROM lineage WHERE id=closed_event.id)
                  AND EXISTS(WITH RECURSIVE lineage(id,prev_event_id) AS (
                    SELECT closed_event.id,closed_event.prev_event_id UNION
                    SELECT e.id,e.prev_event_id FROM event e JOIN lineage l ON e.id=l.prev_event_id
                    WHERE e.agency_id=a AND e.case_id=p_case)
                    SELECT 1 FROM lineage WHERE id=original.id)
                  AND (p_event IS NULL OR review.event_id=p_event)
                  AND (p_review IS NULL OR review.id=p_review)
                  AND (p_event IS NOT NULL OR EXISTS(SELECT 1 FROM coordinator_delegated_followup_reconciliation x
                    WHERE x.agency_id=a AND x.report_id=f.report_id AND x.event_id=v.id AND x.review_id=review.id))
                FOR SHARE OF t,c,v,b,participant;
                IF NOT FOUND THEN
                    IF p_event IS NULL THEN RETURN base; END IF;
                    RAISE EXCEPTION 'Current independent historical reconciliation required' USING ERRCODE='23514';
                END IF;
                SELECT * INTO retained FROM coordinator_delegated_followup_reconciliation
                    WHERE agency_id=a AND report_id=p_report AND event_id=q.event_id;
                IF FOUND THEN
                    IF retained.review_id<>q.id THEN RAISE EXCEPTION 'Conflicting provenance reconciliation' USING ERRCODE='23505'; END IF;
                    result:=retained.result_json;
                    audit_action:=CASE WHEN p_event IS NULL THEN 'delegated_provenance_read' ELSE 'delegated_provenance_replay' END;
                ELSE
                    IF p_event IS NULL THEN RETURN base; END IF;
                    result:=jsonb_build_object('reportId',p_report,'caseId',p_case,'taskId',q.task_id,
                        'originalEventId',base->'link'->>'eventId','eventId',q.event_id,'reviewId',q.id,
                        'reviewerId',q.reviewer_id,'closureReceiptId',q.closure_receipt_id,'actorId',p_actor,
                        'recordedAt',now_at,'status','primary_followup_reconciled','closureAuthority','unchanged');
                    INSERT INTO coordinator_delegated_followup_reconciliation
                        VALUES(a,p_report,p_case,q.event_id,q.id,p_actor,now_at,result);
                    audit_action:='delegated_provenance_reconciled';
                END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination',audit_action,
                    'delegated_work',p_report,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),p_actor,now_at);
                IF p_event IS NOT NULL THEN RETURN result; END IF;
                RETURN base||jsonb_build_object('status','primary_followup_reconciled','reconciliation',result);
            END $$;

            REVOKE ALL ON coordinator_delegated_followup_reconciliation FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_delegated_followup_reconciliation(text,text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Delegated provenance reconciliation history must be retained.");
}
