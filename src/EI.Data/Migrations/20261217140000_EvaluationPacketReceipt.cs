using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261217140000_EvaluationPacketReceipt")]
public sealed class EvaluationPacketReceipt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_packet_receipt (
                agency_id text NOT NULL, case_id text NOT NULL,
                report_document_id text NOT NULL, team_document_id text NOT NULL,
                receipt_kind text NOT NULL CHECK (receipt_kind IN ('transfer','return')),
                report_hash text NOT NULL,
                external_receipt_reference text NOT NULL,
                external_receipt_hash text NOT NULL,
                reviewer_id text NOT NULL, finding text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,report_document_id,receipt_kind),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,report_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,team_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                CHECK (report_hash ~ '^[0-9a-f]{64}$'),
                CHECK (external_receipt_hash ~ '^[0-9a-f]{64}$'),
                CHECK (external_receipt_reference=btrim(external_receipt_reference)
                    AND length(external_receipt_reference) BETWEEN 1 AND 200),
                CHECK (finding=btrim(finding) AND length(finding) BETWEEN 12 AND 500)
            );
            ALTER TABLE evaluation_packet_receipt ENABLE ROW LEVEL SECURITY;
            ALTER TABLE evaluation_packet_receipt FORCE ROW LEVEL SECURITY;
            CREATE POLICY evaluation_packet_receipt_scope ON evaluation_packet_receipt
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER evaluation_packet_receipt_no_mutation BEFORE UPDATE OR DELETE
                ON evaluation_packet_receipt FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER evaluation_packet_receipt_no_truncate BEFORE TRUNCATE
                ON evaluation_packet_receipt FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_record_evaluation_packet_receipt(
                p_case text,p_report text,p_team text,p_kind text,
                p_report_hash text,p_external_reference text,
                p_external_hash text,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE;
                saved public.evaluation_packet_receipt%ROWTYPE; checked_at timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(p_case,'mde_report',true); checked_at:=clock_timestamp();
                IF p_kind NOT IN ('transfer','return') OR p_report_hash !~ '^[0-9a-f]{64}$'
                   OR p_external_hash !~ '^[0-9a-f]{64}$'
                   OR p_external_reference IS NULL OR length(btrim(p_external_reference)) NOT BETWEEN 1 AND 200
                   OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid evaluation packet receipt' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_packet_receipt
                WHERE agency_id=m.agency_id AND report_document_id=p_report AND receipt_kind=p_kind;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.team_document_id=p_team AND saved.reviewer_id=m.actor_id
                       AND saved.report_hash=p_report_hash AND saved.external_receipt_reference=btrim(p_external_reference)
                       AND saved.external_receipt_hash=p_external_hash AND saved.finding=btrim(p_finding)
                    THEN RETURN saved.report_document_id; END IF;
                    RAISE EXCEPTION 'Immutable evaluation packet receipt differs' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    WHERE p.agency_id=m.agency_id AND p.case_id=p_case AND p.id=p_report
                      AND p.kind='mde_report' AND r.decision='verified' AND r.reviewer_id=m.actor_id
                      AND r.reviewed_hash=p_report_hash AND b.hash=p_report_hash AND b.superseded_at IS NULL
                      AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                      AND EXISTS (SELECT 1 FROM public.evaluation_team_conclusion c
                        WHERE c.agency_id=m.agency_id AND c.case_id=p_case AND c.report_document_id=p_report
                          AND c.created_at<=checked_at)
                ) THEN RAISE EXCEPTION 'Current reviewed report and human team conclusion required' USING ERRCODE='23514'; END IF;
                IF p_kind='return' AND NOT EXISTS (
                    SELECT 1 FROM public.evaluation_packet_receipt t
                    WHERE t.agency_id=m.agency_id AND t.case_id=p_case
                      AND t.report_document_id=p_report AND t.receipt_kind='transfer')
                THEN RAISE EXCEPTION 'Packet return requires a recorded transfer' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_packet_receipt VALUES
                    (m.agency_id,p_case,p_report,p_team,p_kind,p_report_hash,btrim(p_external_reference),
                     p_external_hash,m.actor_id,btrim(p_finding),checked_at);
                PERFORM public.eisc_mde_packet_audit(m.agency_id,m.actor_id,'evaluation_packet_receipt_recorded',p_report,
                    jsonb_build_object('caseId',p_case,'reportHash',p_report_hash,'teamDocumentId',p_team,
                    'receiptKind',p_kind,'externalReceiptReference',btrim(p_external_reference),
                    'externalReceiptHash',p_external_hash,'finding',btrim(p_finding),
                    'submissionAuthorized',false));
                RETURN p_report;
            END; $$;
            REVOKE ALL ON evaluation_packet_receipt FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_evaluation_packet_receipt(text,text,text,text,text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Evaluation packet receipts cannot be downgraded.");
}
