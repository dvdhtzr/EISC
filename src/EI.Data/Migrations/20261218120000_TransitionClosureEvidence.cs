using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261218120000_TransitionClosureEvidence")]
public sealed class TransitionClosureEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE transition_closure_evidence (
                agency_id text NOT NULL, id text NOT NULL, case_id text NOT NULL,
                transition_id text NOT NULL, kind text NOT NULL, status text NOT NULL,
                evidence jsonb NOT NULL, request_hash text NOT NULL,
                created_by text NOT NULL, created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,created_by) REFERENCES user_account(agency_id,id),
                CHECK (btrim(transition_id)=transition_id AND length(transition_id) BETWEEN 1 AND 120),
                CHECK (kind IN ('eligibility_calculation','notification_window','conference_window',
                    'written_objection','packet_transfer_authority','packet_transfer_receipt',
                    'district_response','district_eligibility','district_election','district_placement',
                    'preschool_start','ei_exit','responsibility','closure_readiness')),
                CHECK (status IN ('recorded','held','unknown','reconciled','completed','objected')),
                CHECK (jsonb_typeof(evidence)='object'),
                CHECK (btrim(request_hash)=request_hash AND length(request_hash) BETWEEN 1 AND 200)
            );
            CREATE UNIQUE INDEX transition_closure_replay_identity
                ON transition_closure_evidence(agency_id,request_hash);
            ALTER TABLE transition_closure_evidence ENABLE ROW LEVEL SECURITY;
            ALTER TABLE transition_closure_evidence FORCE ROW LEVEL SECURITY;
            CREATE POLICY transition_closure_evidence_scope ON transition_closure_evidence
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER transition_closure_evidence_no_mutation
                BEFORE UPDATE OR DELETE ON transition_closure_evidence
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER transition_closure_evidence_no_truncate
                BEFORE TRUNCATE ON transition_closure_evidence
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_record_transition_closure_evidence(
                p_actor text,p_case text,p_id text,p_transition text,p_kind text,
                p_status text,p_evidence jsonb,p_request_hash text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text; saved public.transition_closure_evidence%ROWTYPE;
            BEGIN
                IF NOT pg_has_role(current_user,'eisc_packet_operator','member')
                THEN RAISE EXCEPTION 'Transition operator role required' USING ERRCODE='42501'; END IF;
                SELECT agency_id INTO a FROM public.user_account
                WHERE id=p_actor AND disabled_at IS NULL LIMIT 1;
                IF a IS NULL THEN RAISE EXCEPTION 'Active transition actor required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',a,true);
                SELECT * INTO saved FROM public.transition_closure_evidence
                WHERE agency_id=a AND request_hash=p_request_hash;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.id=p_id AND saved.transition_id=p_transition
                       AND saved.kind=p_kind AND saved.status=p_status
                       AND saved.evidence IS NOT DISTINCT FROM p_evidence
                    THEN RETURN saved.id; END IF;
                    RAISE EXCEPTION 'Conflicting transition evidence replay' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM public."case" c
                    WHERE c.agency_id=a AND c.id=p_case)
                THEN RAISE EXCEPTION 'Exact transition case required' USING ERRCODE='23514'; END IF;
                IF p_kind='packet_transfer_authority' AND
                   (p_evidence->>'authorizedBy' IS NULL OR p_evidence->>'packetId' IS NULL
                    OR p_evidence->>'packetVersion' IS NULL)
                THEN RAISE EXCEPTION 'Transfer authority requires actor, packet and exact version' USING ERRCODE='23514'; END IF;
                IF p_kind='packet_transfer_receipt' AND
                   (p_evidence->>'transferId' IS NULL OR p_evidence->>'packetId' IS NULL
                    OR p_evidence->>'packetVersion' IS NULL OR p_evidence->>'receiptHash' IS NULL)
                THEN RAISE EXCEPTION 'Transfer receipt requires transfer, packet version and receipt hash' USING ERRCODE='23514'; END IF;
                IF p_kind='closure_readiness' AND p_status='completed' AND
                   ((p_evidence->>'clinicalResponsibility') IS NULL OR (p_evidence->>'financialResponsibility') IS NULL)
                THEN RAISE EXCEPTION 'Closure readiness requires explicit clinical and financial responsibilities' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_closure_evidence
                    (agency_id,id,case_id,transition_id,kind,status,evidence,request_hash,created_by,created_at)
                VALUES (a,p_id,p_case,p_transition,p_kind,p_status,p_evidence,p_request_hash,p_actor,clock_timestamp());
                INSERT INTO public.audit_event(
                    agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",
                    request_hash,created_by,created_at)
                VALUES (a,replace(gen_random_uuid()::text,'-',''),p_actor,'transition',
                    'transition_closure_evidence_recorded','transition_closure_evidence',p_id,
                    clock_timestamp(),
                    encode(sha256(convert_to(jsonb_build_object(
                        'requestHash',p_request_hash,'caseId',p_case,
                        'transitionId',p_transition,'evidenceId',p_id,
                        'kind',p_kind,'status',p_status,'evidence',p_evidence
                    )::text,'UTF8')),'hex'),
                    p_actor,clock_timestamp());
                RETURN p_id;
            END; $$;
            REVOKE ALL ON transition_closure_evidence FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_transition_closure_evidence(text,text,text,text,text,text,jsonb,text) FROM PUBLIC;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Transition and closure evidence cannot be downgraded.");
}
