using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The transition from the conference to the preschool start, each event its own fact with its own date and source:
// the invitation and the conference, the parent's referral or its refusal (guide case EI-17), the district's response,
// updates on the preschool evaluations (EI-18), the committee's decision, the IEP, the family's choice, the placement
// and the actual start. EISC records these from the district's papers and decides none of them.
[DbContext(typeof(EiscDbContext))]
[Migration("20270119100000_TransitionSteps")]
public sealed class TransitionSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE transition_step(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('conference_invited','conference_held','referral_signed','referral_declined',
                    'district_response','evaluation_update','committee_decision','iep','family_choice','placement','preschool_start')),
                occurred_on date NOT NULL,
                source text NOT NULL CHECK (length(source) BETWEEN 2 AND 200),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                eligible boolean,
                choice text CHECK (choice IN ('preschool','stay_in_ei','other_supports')),
                assessments_done boolean,
                missing text CHECK (missing IS NULL OR length(missing) BETWEEN 2 AND 200),
                parent_joined boolean,
                place text CHECK (place IS NULL OR length(place) BETWEEN 2 AND 200),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                CHECK ((kind='committee_decision')=(eligible IS NOT NULL)),
                CHECK ((kind='family_choice')=(choice IS NOT NULL)),
                CHECK ((kind='evaluation_update')=(assessments_done IS NOT NULL AND parent_joined IS NOT NULL)),
                CHECK (kind='evaluation_update' OR missing IS NULL),
                CHECK ((kind='placement')=(place IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE transition_step ENABLE ROW LEVEL SECURITY;
            ALTER TABLE transition_step FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON transition_step USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON transition_step
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON transition_step
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON transition_step FROM PUBLIC;

            -- The page of part 1, with the steps added.
            ALTER FUNCTION eisc_transition_view(text,text,text) RENAME TO eisc_transition_view_notice;

            CREATE FUNCTION eisc_transition_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH s AS (SELECT * FROM public.transition_step x WHERE x.agency_id=p_agency AND x.case_id=p_case),
                d AS (SELECT * FROM s WHERE s.kind='committee_decision' ORDER BY s.occurred_on DESC,s.created_at DESC LIMIT 1)
                SELECT public.eisc_transition_view_notice(p_agency,p_actor,p_case)||jsonb_build_object(
                    'steps',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',s.id,'kind',s.kind,'occurredOn',s.occurred_on,'source',s.source,
                        'note',s.note,'eligible',s.eligible,'choice',s.choice,'assessmentsDone',s.assessments_done,'missing',s.missing,
                        'parentJoined',s.parent_joined,'place',s.place) ORDER BY s.occurred_on,s.created_at),'[]'::jsonb) FROM s),
                    'summary',jsonb_build_object(
                        'conferenceInvited',EXISTS (SELECT 1 FROM s WHERE s.kind='conference_invited'),
                        'conferenceHeld',EXISTS (SELECT 1 FROM s WHERE s.kind='conference_held'),
                        'referralSigned',EXISTS (SELECT 1 FROM s WHERE s.kind='referral_signed'),
                        'referralDeclined',EXISTS (SELECT 1 FROM s WHERE s.kind='referral_declined')
                            AND NOT EXISTS (SELECT 1 FROM s WHERE s.kind='referral_signed'),
                        'decision',(SELECT jsonb_build_object('eligible',d.eligible,'on',d.occurred_on) FROM d),
                        'preschoolStartOn',(SELECT max(s.occurred_on) FROM s WHERE s.kind='preschool_start')));
            $$;

            -- One step of the transition, on a day that has passed.
            CREATE FUNCTION eisc_transition_step(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_step%ROWTYPE;
                v_id text:=p_body->>'id'; v_kind text:=p_body->>'kind'; v_on date; v_eligible boolean; v_done boolean; v_joined boolean;
                v_source text:=btrim(coalesce(p_body->>'source','')); v_note text:=btrim(coalesce(p_body->>'note',''));
                v_choice text:=nullif(p_body->>'choice',''); v_missing text:=nullif(btrim(coalesce(p_body->>'missing','')),'');
                v_place text:=nullif(btrim(coalesce(p_body->>'place','')),'');
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN
                    v_on:=(p_body->>'occurredOn')::date; v_eligible:=(p_body->>'eligible')::boolean;
                    v_done:=(p_body->>'assessmentsDone')::boolean; v_joined:=(p_body->>'parentJoined')::boolean;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid transition step' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_kind,'') NOT IN ('conference_invited','conference_held','referral_signed',
                        'referral_declined','district_response','evaluation_update','committee_decision','iep','family_choice','placement','preschool_start')
                    OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_source) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                    OR (v_kind='committee_decision')<>(v_eligible IS NOT NULL)
                    OR (v_kind='family_choice')<>(v_choice IS NOT NULL) OR v_choice NOT IN ('preschool','stay_in_ei','other_supports')
                    OR (v_kind='evaluation_update')<>(v_done IS NOT NULL AND v_joined IS NOT NULL)
                    OR (v_kind<>'evaluation_update' AND v_missing IS NOT NULL) OR length(v_missing) NOT BETWEEN 2 AND 200
                    OR (v_kind='placement')<>(v_place IS NOT NULL) OR length(v_place) NOT BETWEEN 2 AND 200
                THEN RAISE EXCEPTION 'Invalid transition step' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_step x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.kind,saved.occurred_on,saved.source,saved.note,saved.eligible,saved.choice,saved.assessments_done,
                            saved.missing,saved.parent_joined,saved.place,saved.entered_by)
                        IS DISTINCT FROM (p_case,v_kind,v_on,v_source,v_note,v_eligible,v_choice,v_done,v_missing,v_joined,v_place,p_actor)
                    THEN RAISE EXCEPTION 'transition_step_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                -- An IEP and a placement follow a committee decision of eligibility; a start follows a placement.
                IF v_kind IN ('iep','placement') AND NOT EXISTS (SELECT 1 FROM public.transition_step x WHERE x.agency_id=a AND x.case_id=p_case
                    AND x.kind='committee_decision' AND x.eligible AND x.occurred_on<=v_on)
                THEN RAISE EXCEPTION 'transition_needs_eligibility' USING ERRCODE='23514'; END IF;
                IF v_kind='preschool_start' AND NOT EXISTS (SELECT 1 FROM public.transition_step x WHERE x.agency_id=a AND x.case_id=p_case
                    AND x.kind='placement' AND x.occurred_on<=v_on)
                THEN RAISE EXCEPTION 'transition_needs_placement' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_step(agency_id,id,case_id,kind,occurred_on,source,note,eligible,choice,assessments_done,missing,
                    parent_joined,place,entered_by,created_at)
                VALUES(a,v_id,p_case,v_kind,v_on,v_source,v_note,v_eligible,v_choice,v_done,v_missing,v_joined,v_place,p_actor,clock_timestamp())
                RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_step','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'transition_step',x.id,to_jsonb(x) FROM public.transition_step x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_transition_view(text,text,text),eisc_transition_view_notice(text,text,text),
                eisc_transition_step(text,text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
