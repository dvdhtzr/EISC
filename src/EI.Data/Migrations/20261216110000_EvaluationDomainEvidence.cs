using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216110000_EvaluationDomainEvidence")]
public sealed class EvaluationDomainEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_domain_evidence (
                agency_id text NOT NULL, case_id text NOT NULL,
                report_document_id text NOT NULL, reviewer_id text NOT NULL,
                report_hash text NOT NULL,
                domain text NOT NULL CHECK (domain IN ('physical','cognitive','communication','social-emotional','adaptive')),
                disposition text NOT NULL CHECK (disposition IN ('verified','insufficient','conflicting','not_assessed')),
                finding text NOT NULL, created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,report_document_id,domain),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,report_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE evaluation_domain_evidence ENABLE ROW LEVEL SECURITY;
            ALTER TABLE evaluation_domain_evidence FORCE ROW LEVEL SECURITY;
            CREATE POLICY evaluation_domain_evidence_scope ON evaluation_domain_evidence
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER evaluation_domain_evidence_no_mutation BEFORE UPDATE OR DELETE
                ON evaluation_domain_evidence FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER evaluation_domain_evidence_no_truncate BEFORE TRUNCATE
                ON evaluation_domain_evidence FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            CREATE FUNCTION eisc_record_evaluation_domain_evidence(
                p_case text,p_report text,p_hash text,p_domain text,p_disposition text,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE;
                saved public.evaluation_domain_evidence%ROWTYPE; checked_at timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(p_case,'mde_report',true); checked_at:=clock_timestamp();
                IF p_domain NOT IN ('physical','cognitive','communication','social-emotional','adaptive')
                   OR p_disposition NOT IN ('verified','insufficient','conflicting','not_assessed')
                   OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid evaluation domain evidence' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_domain_evidence
                WHERE agency_id=m.agency_id AND report_document_id=p_report AND domain=p_domain;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.reviewer_id=m.actor_id AND saved.report_hash=p_hash
                       AND saved.disposition=p_disposition AND saved.finding=btrim(p_finding)
                    THEN RETURN saved.report_document_id; END IF;
                    RAISE EXCEPTION 'Immutable evaluation domain evidence differs' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    JOIN public.user_account submitter ON submitter.agency_id=p.agency_id AND submitter.id=p.submitted_by
                    WHERE p.agency_id=m.agency_id AND p.case_id=p_case AND p.id=p_report
                      AND p.kind='mde_report' AND r.decision='verified' AND r.reviewer_id=m.actor_id
                      AND r.reviewed_hash=p_hash
                      AND submitter.person_id<>(SELECT person_id FROM public.user_account WHERE agency_id=m.agency_id AND id=m.actor_id)
                      AND b.hash=p_hash AND b.bucket='originals' AND b.superseded_at IS NULL
                      AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                      AND p.created_at<=checked_at AND r.created_at<=checked_at)
                THEN RAISE EXCEPTION 'Current independently reviewed MDE report required' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_domain_evidence VALUES
                    (m.agency_id,p_case,p_report,m.actor_id,p_hash,p_domain,p_disposition,btrim(p_finding),checked_at);
                PERFORM public.eisc_mde_packet_audit(m.agency_id,m.actor_id,'evaluation_domain_evidence_recorded',p_report,
                    jsonb_build_object('caseId',p_case,'reportHash',p_hash,'domain',p_domain,'disposition',p_disposition,'finding',btrim(p_finding)));
                RETURN p_report;
            END; $$;
            REVOKE ALL ON evaluation_domain_evidence FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_evaluation_domain_evidence(text,text,text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Evaluation domain evidence cannot be downgraded.");
}
