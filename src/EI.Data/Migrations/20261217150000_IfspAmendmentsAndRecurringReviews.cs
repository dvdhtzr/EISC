using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261217150000_IfspAmendmentsAndRecurringReviews")]
public sealed class IfspAmendmentsAndRecurringReviews : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ifsp_amendment (
                agency_id text NOT NULL, id text NOT NULL, case_id text NOT NULL,
                current_plan_id text NOT NULL, current_plan_version integer NOT NULL,
                request_kind text NOT NULL CHECK (request_kind IN ('parent_request','consent_withdrawal','provider_replacement','frequency_change','supplemental_evaluation')),
                disposition text NOT NULL CHECK (disposition IN ('pending','returned','denied','approved')),
                reason text NOT NULL, rights_follow_up text NOT NULL,
                external_receipt_reference text, evidence_hash text,
                successor_plan_id text, successor_plan_version integer,
                request_hash text NOT NULL, created_by text NOT NULL, created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,case_id,current_plan_id,current_plan_version) REFERENCES plan(agency_id,case_id,id,version),
                FOREIGN KEY (agency_id,created_by) REFERENCES user_account(agency_id,id),
                CHECK (current_plan_version >= 1),
                CHECK (successor_plan_id IS NULL = (successor_plan_version IS NULL)),
                CHECK (evidence_hash IS NULL OR evidence_hash ~ '^[0-9a-f]{64}$'),
                CHECK (btrim(reason)=reason AND length(reason) BETWEEN 1 AND 500),
                CHECK (btrim(rights_follow_up)=rights_follow_up AND length(rights_follow_up) BETWEEN 1 AND 500),
                CHECK (external_receipt_reference IS NULL OR (btrim(external_receipt_reference)=external_receipt_reference AND length(external_receipt_reference) BETWEEN 1 AND 200))
            );
            CREATE UNIQUE INDEX ifsp_amendment_replay_identity ON ifsp_amendment(agency_id,request_hash);
            ALTER TABLE ifsp_amendment ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ifsp_amendment FORCE ROW LEVEL SECURITY;
            CREATE POLICY ifsp_amendment_scope ON ifsp_amendment
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER ifsp_amendment_no_mutation BEFORE UPDATE OR DELETE ON ifsp_amendment
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER ifsp_amendment_no_truncate BEFORE TRUNCATE ON ifsp_amendment
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE TABLE recurring_review (
                agency_id text NOT NULL, id text NOT NULL, case_id text NOT NULL,
                plan_id text NOT NULL, plan_version integer NOT NULL,
                review_kind text NOT NULL CHECK (review_kind IN ('six_month','annual')),
                due_on date NOT NULL,
                state text NOT NULL CHECK (state IN ('scheduled','held','completed')),
                hold_reason text, evidence_hash text, completed_by text, completed_at timestamptz,
                request_hash text NOT NULL, created_by text NOT NULL, created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,case_id,plan_id,plan_version) REFERENCES plan(agency_id,case_id,id,version),
                FOREIGN KEY (agency_id,created_by) REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,completed_by) REFERENCES user_account(agency_id,id),
                CHECK (plan_version >= 1),
                CHECK (state <> 'held' OR (hold_reason IS NOT NULL AND length(btrim(hold_reason)) > 0)),
                CHECK (state <> 'completed' OR completed_by IS NOT NULL),
                CHECK (evidence_hash IS NULL OR evidence_hash ~ '^[0-9a-f]{64}$')
            );
            CREATE UNIQUE INDEX recurring_review_replay_identity ON recurring_review(agency_id,request_hash);
            ALTER TABLE recurring_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE recurring_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY recurring_review_scope ON recurring_review
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER recurring_review_no_mutation BEFORE UPDATE OR DELETE ON recurring_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER recurring_review_no_truncate BEFORE TRUNCATE ON recurring_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            CREATE FUNCTION eisc_record_ifsp_amendment(
                p_actor text,p_case text,p_id text,p_plan text,p_plan_version integer,
                p_request_kind text,p_disposition text,p_reason text,p_rights_follow_up text,
                p_external_receipt text,p_evidence_hash text,p_successor_plan text,
                p_successor_version integer,p_request_hash text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE a text; saved public.ifsp_amendment%ROWTYPE;
            BEGIN
                IF NOT pg_has_role(current_user,'eisc_packet_operator','member')
                THEN RAISE EXCEPTION 'IFSP amendment operator role required' USING ERRCODE='42501'; END IF;
                SELECT agency_id INTO a FROM public.user_account
                WHERE id=p_actor AND disabled_at IS NULL LIMIT 1;
                IF a IS NULL THEN RAISE EXCEPTION 'Active amendment actor required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',a,true);
                SELECT * INTO saved FROM public.ifsp_amendment
                WHERE agency_id=a AND request_hash=p_request_hash;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.id=p_id AND saved.current_plan_id=p_plan
                       AND saved.current_plan_version=p_plan_version AND saved.request_kind=p_request_kind
                       AND saved.disposition=p_disposition AND saved.reason=p_reason
                       AND saved.rights_follow_up=p_rights_follow_up
                       AND saved.external_receipt_reference IS NOT DISTINCT FROM p_external_receipt
                       AND saved.evidence_hash IS NOT DISTINCT FROM p_evidence_hash
                       AND saved.successor_plan_id IS NOT DISTINCT FROM p_successor_plan
                       AND saved.successor_plan_version IS NOT DISTINCT FROM p_successor_version
                    THEN RETURN saved.id; END IF;
                    RAISE EXCEPTION 'Conflicting IFSP amendment replay' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM public.plan p
                    WHERE p.agency_id=a AND p.case_id=p_case AND p.id=p_plan
                      AND p.version=p_plan_version
                      AND p.version=(SELECT max(x.version) FROM public.plan x
                                     WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_plan))
                THEN RAISE EXCEPTION 'Exact current plan binding required' USING ERRCODE='23514'; END IF;
                INSERT INTO public.ifsp_amendment
                    (agency_id,id,case_id,current_plan_id,current_plan_version,request_kind,
                     disposition,reason,rights_follow_up,external_receipt_reference,evidence_hash,
                     successor_plan_id,successor_plan_version,request_hash,created_by,created_at)
                VALUES (a,p_id,p_case,p_plan,p_plan_version,p_request_kind,p_disposition,
                        btrim(p_reason),btrim(p_rights_follow_up),p_external_receipt,p_evidence_hash,
                        p_successor_plan,p_successor_version,p_request_hash,p_actor,clock_timestamp());
                RETURN p_id;
            END; $$;

            CREATE FUNCTION eisc_record_recurring_review(
                p_actor text,p_case text,p_id text,p_plan text,p_plan_version integer,
                p_review_kind text,p_due_on date,p_state text,p_hold_reason text,
                p_evidence_hash text,p_completed_by text,p_completed_at timestamptz,
                p_request_hash text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text; saved public.recurring_review%ROWTYPE;
            BEGIN
                IF NOT pg_has_role(current_user,'eisc_packet_operator','member')
                THEN RAISE EXCEPTION 'Recurring review operator role required' USING ERRCODE='42501'; END IF;
                SELECT agency_id INTO a FROM public.user_account
                WHERE id=p_actor AND disabled_at IS NULL LIMIT 1;
                IF a IS NULL THEN RAISE EXCEPTION 'Active review actor required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',a,true);
                SELECT * INTO saved FROM public.recurring_review
                WHERE agency_id=a AND request_hash=p_request_hash;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.id=p_id AND saved.plan_id=p_plan
                       AND saved.plan_version=p_plan_version AND saved.review_kind=p_review_kind
                       AND saved.due_on=p_due_on AND saved.state=p_state
                       AND saved.hold_reason IS NOT DISTINCT FROM p_hold_reason
                       AND saved.evidence_hash IS NOT DISTINCT FROM p_evidence_hash
                       AND saved.completed_by IS NOT DISTINCT FROM p_completed_by
                       AND saved.completed_at IS NOT DISTINCT FROM p_completed_at
                    THEN RETURN saved.id; END IF;
                    RAISE EXCEPTION 'Conflicting recurring review replay' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM public.plan p
                    WHERE p.agency_id=a AND p.case_id=p_case AND p.id=p_plan AND p.version=p_plan_version)
                THEN RAISE EXCEPTION 'Exact review plan binding required' USING ERRCODE='23514'; END IF;
                INSERT INTO public.recurring_review
                    (agency_id,id,case_id,plan_id,plan_version,review_kind,due_on,state,
                     hold_reason,evidence_hash,completed_by,completed_at,request_hash,created_by,created_at)
                VALUES (a,p_id,p_case,p_plan,p_plan_version,p_review_kind,p_due_on,p_state,
                        p_hold_reason,p_evidence_hash,p_completed_by,p_completed_at,p_request_hash,
                        p_actor,clock_timestamp());
                RETURN p_id;
            END; $$;
            REVOKE ALL ON ifsp_amendment,recurring_review FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_ifsp_amendment(text,text,text,text,integer,text,text,text,text,text,text,text,integer,text) FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_recurring_review(text,text,text,text,integer,text,date,text,text,text,text,timestamptz,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("IFSP amendment and review history cannot be downgraded.");
}
