using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261217130000_EvaluationTeamConclusion")]
public sealed class EvaluationTeamConclusion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE evaluation_team_conclusion (
                agency_id text NOT NULL, case_id text NOT NULL,
                report_document_id text NOT NULL, team_document_id text NOT NULL,
                reviewer_id text NOT NULL, report_hash text NOT NULL,
                disposition text NOT NULL CHECK (disposition IN
                    ('verified','insufficient','conflicting','not_concluded')),
                finding text NOT NULL, created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,report_document_id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY (agency_id,report_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,team_document_id) REFERENCES mde_packet_intake(agency_id,id),
                FOREIGN KEY (agency_id,reviewer_id) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE evaluation_team_conclusion ENABLE ROW LEVEL SECURITY;
            ALTER TABLE evaluation_team_conclusion FORCE ROW LEVEL SECURITY;
            CREATE POLICY evaluation_team_conclusion_scope ON evaluation_team_conclusion
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER evaluation_team_conclusion_no_mutation BEFORE UPDATE OR DELETE
                ON evaluation_team_conclusion FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER evaluation_team_conclusion_no_truncate BEFORE TRUNCATE
                ON evaluation_team_conclusion FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            CREATE FUNCTION eisc_record_evaluation_team_conclusion(
                p_case text,p_report text,p_team text,p_hash text,
                p_disposition text,p_finding text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET eisc.agency_id='' AS $$
            DECLARE m public.mde_packet_principal%ROWTYPE;
                saved public.evaluation_team_conclusion%ROWTYPE; checked_at timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(p_case,'mde_report',true); checked_at:=clock_timestamp();
                IF p_disposition NOT IN ('verified','insufficient','conflicting','not_concluded')
                   OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_finding IS NULL OR length(btrim(p_finding)) NOT BETWEEN 12 AND 500
                THEN RAISE EXCEPTION 'Invalid evaluation team conclusion' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.evaluation_team_conclusion
                WHERE agency_id=m.agency_id AND report_document_id=p_report;
                IF FOUND THEN
                    IF saved.case_id=p_case AND saved.team_document_id=p_team AND saved.reviewer_id=m.actor_id
                       AND saved.report_hash=p_hash AND saved.disposition=p_disposition
                       AND saved.finding=btrim(p_finding)
                    THEN RETURN saved.report_document_id; END IF;
                    RAISE EXCEPTION 'Immutable evaluation team conclusion differs' USING ERRCODE='23505';
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    JOIN public.mde_packet_review r ON r.agency_id=p.agency_id AND r.intake_id=p.id
                    JOIN public.blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
                    WHERE p.agency_id=m.agency_id AND p.case_id=p_case AND p.id=p_report
                      AND p.kind='mde_report' AND r.decision='verified' AND r.reviewer_id=m.actor_id
                      AND r.reviewed_hash=p_hash AND b.hash=p_hash AND b.superseded_at IS NULL
                      AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake s WHERE s.agency_id=p.agency_id AND s.previous_id=p.id)
                      AND EXISTS (SELECT 1 FROM public.evaluation_team_record t
                        JOIN public.mde_packet_intake tp ON tp.agency_id=t.agency_id AND tp.id=t.document_id
                        WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.document_id=p_team
                          AND tp.kind='evaluation_team_plan' AND t.created_at<=checked_at
                          AND NOT EXISTS (SELECT 1 FROM public.mde_packet_intake ts WHERE ts.agency_id=tp.agency_id AND ts.previous_id=tp.id))
                ) THEN RAISE EXCEPTION 'Current reviewed report and team plan required' USING ERRCODE='23514'; END IF;
                INSERT INTO public.evaluation_team_conclusion VALUES
                    (m.agency_id,p_case,p_report,p_team,m.actor_id,p_hash,p_disposition,btrim(p_finding),checked_at);
                PERFORM public.eisc_mde_packet_audit(m.agency_id,m.actor_id,'evaluation_team_conclusion_recorded',p_report,
                    jsonb_build_object('caseId',p_case,'reportHash',p_hash,'teamDocumentId',p_team,
                    'disposition',p_disposition,'finding',btrim(p_finding)));
                RETURN p_report;
            END; $$;
            REVOKE ALL ON evaluation_team_conclusion FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_record_evaluation_team_conclusion(text,text,text,text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Evaluation team conclusions cannot be downgraded.");
}
