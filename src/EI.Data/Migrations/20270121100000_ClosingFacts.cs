using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The facts of closing a case, each on its own: the closing reason with the requested date, the signed closure form,
// its transmission, and the official exit as the state record shows it (guide cases EI-19 and EI-20). Signing and
// sending the form set no exit date. The page also works out when EI ends: the day before the third birthday, or
// August 31 or December 31 when the committee found the child eligible before that birthday and the family chose to
// stay in EI.
[DbContext(typeof(EiscDbContext))]
[Migration("20270121100000_ClosingFacts")]
public sealed class ClosingFacts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE case_closing_fact(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('reason','form_signed','form_sent','official_exit')),
                occurred_on date NOT NULL,
                source text NOT NULL CHECK (length(source) BETWEEN 2 AND 200),
                reason text CHECK (reason IN ('transition_to_preschool','age_three','withdrawal','moved_away','not_eligible','unable_to_contact')),
                requested_on date,
                reference text CHECK (reference IS NULL OR length(reference) BETWEEN 2 AND 200),
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                CHECK ((kind='reason')=(reason IS NOT NULL) AND (kind='reason')=(requested_on IS NOT NULL)),
                CHECK ((kind IN ('form_sent','official_exit'))=(reference IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE case_closing_fact ENABLE ROW LEVEL SECURITY;
            ALTER TABLE case_closing_fact FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON case_closing_fact USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON case_closing_fact
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON case_closing_fact
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON case_closing_fact FROM PUBLIC;

            -- Whether the team's newest conclusion found the child not eligible for EI.
            CREATE FUNCTION eisc_closing_found_ineligible(p_agency text,p_case text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce((SELECT t.outcome='not_eligible' FROM public.evaluation_team_conclusion t
                    WHERE t.agency_id=p_agency AND t.case_id=p_case AND t.outcome IS NOT NULL
                    ORDER BY t.created_at DESC LIMIT 1),false);
            $$;

            -- What still stops the close on the closing page: the reason, a signed form for a withdrawal, and the exit.
            CREATE FUNCTION eisc_closing_gate_on(p_agency text,p_case text)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH r AS (SELECT f.reason FROM public.case_closing_fact f WHERE f.agency_id=p_agency AND f.case_id=p_case AND f.kind='reason'
                    ORDER BY f.occurred_on DESC,f.created_at DESC LIMIT 1)
                SELECT CASE
                    WHEN NOT EXISTS (SELECT 1 FROM r) THEN 'closing_reason_required'
                    WHEN (SELECT reason FROM r)='withdrawal' AND NOT EXISTS (SELECT 1 FROM public.case_closing_fact f
                        WHERE f.agency_id=p_agency AND f.case_id=p_case AND f.kind='form_signed') THEN 'closure_form_signature_required'
                    WHEN NOT EXISTS (SELECT 1 FROM public.case_closing_fact f WHERE f.agency_id=p_agency AND f.case_id=p_case
                        AND f.kind='official_exit') THEN 'official_exit_required'
                END;
            $$;

            CREATE FUNCTION eisc_closing_gate(p_case text)
            RETURNS text LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case)
                THEN RAISE EXCEPTION 'Case required' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_closing_gate_on(a,p_case);
            END $$;

            -- The page of parts 1 to 3, with the closing facts and the end of EI added.
            ALTER FUNCTION eisc_transition_view(text,text,text) RENAME TO eisc_transition_view_transfer;

            CREATE FUNCTION eisc_transition_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH f AS (SELECT * FROM public.case_closing_fact x WHERE x.agency_id=p_agency AND x.case_id=p_case),
                r AS (SELECT * FROM f WHERE f.kind='reason' ORDER BY f.occurred_on DESC,f.created_at DESC LIMIT 1),
                x AS (SELECT * FROM f WHERE f.kind='official_exit' ORDER BY f.occurred_on DESC,f.created_at DESC LIMIT 1),
                b AS (SELECT (child.birth_date+interval '3 years')::date AS third FROM public."case" c
                    JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id WHERE c.agency_id=p_agency AND c.id=p_case),
                stay AS (SELECT b.third IS NOT NULL
                    AND EXISTS (SELECT 1 FROM public.transition_step s WHERE s.agency_id=p_agency AND s.case_id=p_case
                        AND s.kind='committee_decision' AND s.eligible AND s.occurred_on<b.third
                        AND NOT EXISTS (SELECT 1 FROM public.transition_step n WHERE n.agency_id=p_agency AND n.case_id=p_case
                            AND n.kind='committee_decision' AND (n.occurred_on,n.created_at)>(s.occurred_on,s.created_at)))
                    AND (SELECT s.choice FROM public.transition_step s WHERE s.agency_id=p_agency AND s.case_id=p_case AND s.kind='family_choice'
                        ORDER BY s.occurred_on DESC,s.created_at DESC LIMIT 1) IS NOT DISTINCT FROM 'stay_in_ei' AS yes, b.third FROM b)
                SELECT public.eisc_transition_view_transfer(p_agency,p_actor,p_case)||jsonb_build_object('closing',jsonb_build_object(
                    'facts',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',f.id,'kind',f.kind,'occurredOn',f.occurred_on,'source',f.source,
                        'reason',f.reason,'requestedOn',f.requested_on,'reference',f.reference,'note',f.note) ORDER BY f.occurred_on,f.created_at),'[]'::jsonb) FROM f),
                    'reason',(SELECT r.reason FROM r),'requestedOn',(SELECT r.requested_on FROM r),
                    'officialExit',(SELECT jsonb_build_object('on',x.occurred_on,'reference',x.reference) FROM x),
                    'foundIneligible',public.eisc_closing_found_ineligible(p_agency,p_case),
                    'gate',public.eisc_closing_gate_on(p_agency,p_case),
                    'continues',stay.yes,
                    'eiEndsOn',CASE WHEN stay.third IS NULL THEN NULL
                        WHEN stay.yes THEN make_date(extract(year FROM stay.third)::int,CASE WHEN extract(month FROM stay.third)<=8 THEN 8 ELSE 12 END,31)
                        ELSE stay.third-1 END))
                FROM stay;
            $$;

            -- One closing fact. A reason follows the team's finding; the form is sent after it is signed, except when the
            -- child was found not eligible, where no signature is asked for; the official exit follows a reason.
            CREATE FUNCTION eisc_closing_fact(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.case_closing_fact%ROWTYPE; v_reason_now text;
                v_id text:=p_body->>'id'; v_kind text:=p_body->>'kind'; v_source text:=btrim(coalesce(p_body->>'source',''));
                v_reason text:=nullif(p_body->>'reason',''); v_ref text:=nullif(btrim(coalesce(p_body->>'reference','')),'');
                v_note text:=nullif(btrim(coalesce(p_body->>'note','')),''); v_on date; v_requested date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'occurredOn')::date; v_requested:=(p_body->>'requestedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid closing fact' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_kind,'') NOT IN ('reason','form_signed','form_sent','official_exit')
                    OR v_on IS NULL OR v_on>me.today OR v_on<me.referral OR length(v_source) NOT BETWEEN 2 AND 200
                    OR (v_kind='reason')<>(v_reason IS NOT NULL) OR (v_kind='reason')<>(v_requested IS NOT NULL)
                    OR v_reason NOT IN ('transition_to_preschool','age_three','withdrawal','moved_away','not_eligible','unable_to_contact')
                    OR v_requested<me.referral OR v_requested>me.today+366
                    OR (v_kind IN ('form_sent','official_exit'))<>(v_ref IS NOT NULL) OR length(v_ref) NOT BETWEEN 2 AND 200
                    OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid closing fact' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.case_closing_fact x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.kind,saved.occurred_on,saved.source,saved.reason,saved.requested_on,saved.reference,saved.note,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_kind,v_on,v_source,v_reason,v_requested,v_ref,v_note,p_actor)
                    THEN RAISE EXCEPTION 'closing_fact_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF v_kind='reason' AND public.eisc_closing_found_ineligible(a,p_case)<>(v_reason='not_eligible')
                THEN RAISE EXCEPTION '%',CASE WHEN v_reason='not_eligible' THEN 'closing_needs_ineligible_finding' ELSE 'closing_reason_ineligible' END
                    USING ERRCODE='23514'; END IF;
                SELECT f.reason INTO v_reason_now FROM public.case_closing_fact f WHERE f.agency_id=a AND f.case_id=p_case AND f.kind='reason'
                ORDER BY f.occurred_on DESC,f.created_at DESC LIMIT 1;
                IF v_kind IN ('form_sent','official_exit') AND v_reason_now IS NULL
                THEN RAISE EXCEPTION 'closing_needs_reason' USING ERRCODE='23514'; END IF;
                IF v_kind='form_sent' AND v_reason_now<>'not_eligible' AND NOT EXISTS (SELECT 1 FROM public.case_closing_fact f
                    WHERE f.agency_id=a AND f.case_id=p_case AND f.kind='form_signed' AND f.occurred_on<=v_on)
                THEN RAISE EXCEPTION 'closing_needs_signed_form' USING ERRCODE='23514'; END IF;
                INSERT INTO public.case_closing_fact(agency_id,id,case_id,kind,occurred_on,source,reason,requested_on,reference,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_kind,v_on,v_source,v_reason,v_requested,v_ref,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'closing_fact','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'case_closing_fact',x.id,to_jsonb(x) FROM public.case_closing_fact x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_transition_view(text,text,text),eisc_transition_view_transfer(text,text,text),
                eisc_closing_found_ineligible(text,text),eisc_closing_gate_on(text,text),eisc_closing_gate(text),
                eisc_closing_fact(text,text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
