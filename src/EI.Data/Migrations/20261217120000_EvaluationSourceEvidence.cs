using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261217120000_EvaluationSourceEvidence")]
public sealed class EvaluationSourceEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_source_evidence (
                agency_id text NOT NULL, case_id text NOT NULL,
                report_document_id text NOT NULL, reviewer_id text NOT NULL,
                report_hash text NOT NULL,
                source_kind text NOT NULL CHECK (source_kind IN
                    ('family_report','direct_observation','measurement','qualified_interpretation')),
                disposition text NOT NULL CHECK (disposition IN
                    ('verified','insufficient','conflicting','not_assessed')),
                finding text NOT NULL,
                detail jsonb NOT NULL DEFAULT '{}'::jsonb,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,report_document_id,source_kind),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,report_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE evaluation_source_evidence ENABLE ROW LEVEL SECURITY;
            ALTER TABLE evaluation_source_evidence FORCE ROW LEVEL SECURITY;
            CREATE POLICY evaluation_source_evidence_scope ON evaluation_source_evidence
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER evaluation_source_evidence_no_mutation BEFORE UPDATE OR DELETE
                ON evaluation_source_evidence FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER evaluation_source_evidence_no_truncate BEFORE TRUNCATE
                ON evaluation_source_evidence FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            CREATE FUNCTION eisc_record_evaluation_source_evidence(
                p_case text,p_report text,p_hash text,p_source_kind text,
                p_disposition text,p_finding text,p_detail jsonb)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE;
                saved public.evaluation_source_evidence%ROWTYPE; checked_at timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(p_case,'mde_report',true); checked_at:=clock_timestamp();
                IF p_source_kind NOT IN ('family_report','direct_observation','measurement','qualified_interpretation')
                   OR p_disposition NOT IN ('verified','insufficient','conflicting','not_assessed')
                   OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                   OR p_detail IS NULL OR jsonb_typeof(p_detail)<>'object'
                THEN RAISE EXCEPTION 'Invalid evaluation source evidence' USING ERRCODE='22023'; END IF;
                IF p_source_kind='measurement' AND (
                    coalesce(nullif(btrim(p_detail->>'instrument'),''),'')='' OR
                    coalesce(nullif(btrim(p_detail->>'unit'),''),'')='')
                THEN RAISE EXCEPTION 'Measurement instrument and unit required' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_source_evidence
                WHERE agency_id=m.agency_id AND report_document_id=p_report AND source_kind=p_source_kind;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.reviewer_id=m.actor_id AND saved.report_hash=p_hash
                       AND saved.disposition=p_disposition AND saved.finding=btrim(p_finding)
                       AND saved.detail=p_detail
                    THEN RETURN saved.report_document_id; END IF;
                    RAISE EXCEPTION 'Immutable evaluation source evidence differs' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.user_account submitter ON submitter.agency_id=p.agency_id AND submitter.id=p.submitted_by
                    WHERE p.agency_id=m.agency_id AND p.case_id=p_case AND p.id=p_report
                      AND p.kind='mde_report' AND r.decision='verified' AND r.reviewer_id=m.actor_id
                      AND r.reviewed_hash=p_hash AND submitter.person_id<>(SELECT person_id FROM public.user_account WHERE agency_id=m.agency_id AND id=m.actor_id)
                      AND b.hash=p_hash AND b.bucket='originals' AND b.superseded_at IS NULL
                      AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                      AND p.created_at<=checked_at AND r.created_at<=checked_at)
                THEN RAISE EXCEPTION 'Current independently reviewed MDE report required' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_source_evidence VALUES
                    (m.agency_id,p_case,p_report,m.actor_id,p_hash,p_source_kind,p_disposition,
                     btrim(p_finding),p_detail,checked_at);
                PERFORM public.eisc_mde_packet_audit(m.agency_id,m.actor_id,'evaluation_source_evidence_recorded',p_report,
                    jsonb_build_object('caseId',p_case,'reportHash',p_hash,'sourceKind',p_source_kind,
                    'disposition',p_disposition,'finding',btrim(p_finding),'detail',p_detail));
                RETURN p_report;
            END; $$;
            REVOKE ALL ON evaluation_source_evidence FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_evaluation_source_evidence(text,text,text,text,text,text,jsonb) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Evaluation source evidence cannot be downgraded.");
}
