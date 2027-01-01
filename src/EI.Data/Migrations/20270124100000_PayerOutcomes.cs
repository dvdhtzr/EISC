using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Payer outcomes (design page 14). Once the payer has received a delivery, the biller records the payer's decision:
// rejected, accepted, denied, partly paid or paid. A rejection, denial or partial payment keeps the payer's reason
// codes and wording as received, and names who must supply what is missing. A rejected or denied delivery is not
// sent again until the biller records the correction. A Medicaid denial moves the day to municipal escrow only
// through a route review that a supervisor records and that names the denial.
[DbContext(typeof(EiscDbContext))]
[Migration("20270124100000_PayerOutcomes")]
public sealed class PayerOutcomes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE revenue_evidence
                DROP CONSTRAINT revenue_evidence_kind_check,
                ADD CONSTRAINT revenue_evidence_kind_check CHECK (kind IN (
                    'interval','allocation','duplicate_resolution','eligibility','submission',
                    'payment','correction','opening_balance','reversal','adjustment','release_check','route_review'));

            -- A route review is a supervisor's decision about one line.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_billing_review_record(text,text,text,text,text,jsonb,text,text)'::regprocedure);
                v_part text:='''adjustment'',''release_check'')';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The billing review has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'''adjustment'',''release_check'',''route_review'')');
            END $$;

            CREATE TABLE billing_payer_outcome(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                line_id text NOT NULL,
                attempt_id text NOT NULL CHECK (length(attempt_id) BETWEEN 1 AND 200),
                outcome text NOT NULL CHECK (outcome IN ('rejected','accepted','denied','partly_paid','paid','corrected')),
                decided_on date NOT NULL,
                reference text NOT NULL CHECK (length(reference) BETWEEN 1 AND 200 AND reference=btrim(reference)),
                -- The payer's codes and wording, as received.
                reasons jsonb NOT NULL CHECK (jsonb_typeof(reasons)='array' AND jsonb_array_length(reasons)<=20),
                responsible text CHECK (responsible IN ('coordinator','supervisor','biller')),
                missing text CHECK (length(missing) BETWEEN 1 AND 500 AND missing=btrim(missing)),
                corrects text,
                correction text CHECK (length(correction) BETWEEN 1 AND 500 AND correction=btrim(correction)),
                note text CHECK (length(note)<=1000),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,corrects),
                CHECK ((outcome IN ('rejected','denied','partly_paid'))=(responsible IS NOT NULL AND missing IS NOT NULL
                    AND jsonb_array_length(reasons)>0)),
                CHECK (outcome IN ('rejected','denied','partly_paid') OR (responsible IS NULL AND missing IS NULL)),
                CHECK ((outcome='corrected')=(corrects IS NOT NULL AND correction IS NOT NULL)),
                CHECK (outcome<>'corrected' OR jsonb_array_length(reasons)=0),
                FOREIGN KEY(agency_id,corrects) REFERENCES billing_payer_outcome(agency_id,id),
                FOREIGN KEY(agency_id,line_id) REFERENCES revenue_line(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE billing_payer_outcome ENABLE ROW LEVEL SECURITY;
            ALTER TABLE billing_payer_outcome FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON billing_payer_outcome USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON billing_payer_outcome
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON billing_payer_outcome
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON billing_payer_outcome FROM PUBLIC;

            -- A route review of a Medicaid denial moves the day to municipal escrow.
            CREATE OR REPLACE FUNCTION eisc_billing_route_on(p_agency text,p_case text,p_day date)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH latest AS (SELECT DISTINCT ON (f.subject) f.change,f.details FROM public.eisc_family_entries(p_agency,p_case) f
                    WHERE f.kind='insurance' AND f.valid_from<=p_day ORDER BY f.subject,f.valid_from DESC,f.created_at DESC,f.id),
                live AS (SELECT details->>'coverage' AS coverage FROM latest WHERE change<>'end')
                SELECT CASE WHEN EXISTS (SELECT 1 FROM public.revenue_evidence e WHERE e.agency_id=p_agency
                        AND e.case_id=p_case AND e.kind='route_review' AND e.payload->>'day'=p_day::text) THEN 'municipal_escrow'
                    WHEN EXISTS (SELECT 1 FROM live WHERE coverage='medicaid') THEN 'medicaid'
                    WHEN EXISTS (SELECT 1 FROM live) THEN 'municipal_escrow' END;
            $$;

            -- The payer's decisions on a line, and what they allow next. Only the latest delivery can have a new
            -- decision, once the payer received it. It is sent again only after a correction of a rejection or denial.
            CREATE FUNCTION eisc_billing_outcome_view(p_agency text,p_line text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH delivery AS (SELECT r.input_json->'transfer'->>'attemptId' AS attempt,
                        (r.input_json->'transfer'->>'action')::integer AS action
                    FROM public.revenue_revision r WHERE r.agency_id=p_agency AND r.line_id=p_line AND r.operation='transfer'
                    ORDER BY r.revision DESC LIMIT 1),
                own AS (SELECT o.* FROM public.billing_payer_outcome o WHERE o.agency_id=p_agency AND o.line_id=p_line),
                latest AS (SELECT o.* FROM own o,delivery d WHERE o.attempt_id=d.attempt ORDER BY o.created_at DESC,o.id LIMIT 1),
                submitted AS (SELECT a.authority->>'route' AS route FROM public.billing_submission_authority a
                    WHERE a.agency_id=p_agency AND a.line_id=p_line ORDER BY a.revision DESC LIMIT 1),
                denial AS (SELECT o.id FROM own o WHERE o.outcome='denied' ORDER BY o.created_at DESC,o.id LIMIT 1),
                review AS (SELECT e.id,e.payload,e.source_reference,e.review_note,e.created_by,e.created_at
                    FROM public.revenue_evidence e WHERE e.agency_id=p_agency AND e.kind='route_review'
                      AND e.payload->>'lineId'=p_line ORDER BY e.created_at DESC,e.id LIMIT 1)
                SELECT jsonb_build_object(
                    'attemptId',(SELECT attempt FROM delivery),
                    'received',coalesce((SELECT action=1 FROM delivery),false),
                    'latest',(SELECT outcome FROM latest),
                    'resend',(SELECT CASE WHEN l.outcome IN ('rejected','denied') THEN 'blocked'
                        WHEN l.outcome='corrected' THEN 'corrected' END FROM latest l,delivery d WHERE d.action=1),
                    'outcomes',coalesce((SELECT jsonb_agg(jsonb_build_object('id',o.id,'attemptId',o.attempt_id,
                        'outcome',o.outcome,'decidedOn',o.decided_on,'reference',o.reference,'reasons',o.reasons,
                        'responsible',o.responsible,'missing',o.missing,'corrects',o.corrects,'correction',o.correction,
                        'note',o.note,'recordedBy',o.recorded_by,'at',o.created_at) ORDER BY o.created_at,o.id) FROM own o),'[]'::jsonb),
                    'denialId',(SELECT id FROM denial),
                    'routeReviewable',(EXISTS (SELECT 1 FROM denial) AND (SELECT route FROM submitted)='medicaid'
                        AND NOT EXISTS (SELECT 1 FROM review)),
                    'routeReview',(SELECT jsonb_build_object('id',v.id,'outcomeId',v.payload->>'outcomeId',
                        'route',v.payload->>'route','reference',v.source_reference,'note',v.review_note,
                        'reviewerId',v.created_by,'at',v.created_at) FROM review v))
                FROM public.revenue_line l WHERE l.agency_id=p_agency AND l.id=p_line;
            $$;

            -- Called by the billing service, which has set the agency.
            CREATE FUNCTION eisc_billing_line_outcomes(p_line text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true); v jsonb;
            BEGIN
                v:=public.eisc_billing_outcome_view(a,p_line);
                IF v IS NULL THEN RAISE EXCEPTION 'Billing line required' USING ERRCODE='42501'; END IF;
                RETURN v;
            END $$;

            -- The biller records the payer's decision on the latest received delivery, or the correction of a
            -- rejection or denial.
            CREATE FUNCTION eisc_billing_payer_outcome_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); r public.billing_payer_outcome%ROWTYPE;
                old public.billing_payer_outcome%ROWTYPE; l public.revenue_line%ROWTYPE; today date; v jsonb;
                failure boolean; last public.billing_payer_outcome%ROWTYPE;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor
                    AND u.disabled_at IS NULL AND 'biller'=ANY(u.roles))
                THEN RAISE EXCEPTION 'Current biller required' USING ERRCODE='42501'; END IF;
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k NOT IN ('id','lineId','attemptId','outcome','decidedOn','reference','reasons','responsible',
                        'missing','corrects','correction','note'))
                    OR jsonb_typeof(coalesce(p_body->'reasons','[]'::jsonb))<>'array'
                    OR EXISTS (SELECT 1 FROM jsonb_array_elements(coalesce(p_body->'reasons','[]'::jsonb)) x
                        WHERE jsonb_typeof(x)<>'object' OR (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(x) k) IS DISTINCT FROM ARRAY['code','text']
                            OR jsonb_typeof(x->'code')<>'string' OR jsonb_typeof(x->'text')<>'string'
                            OR length(x->>'code') NOT BETWEEN 1 AND 40 OR length(x->>'text') NOT BETWEEN 1 AND 1000
                            OR btrim(x->>'code')='' OR btrim(x->>'text')='')
                THEN RAISE EXCEPTION 'Invalid payer outcome' USING ERRCODE='22023'; END IF;
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO today FROM public.agency g WHERE g.id=a;
                BEGIN
                    r.agency_id:=a; r.id:=p_body->>'id'; r.line_id:=p_body->>'lineId'; r.attempt_id:=p_body->>'attemptId';
                    r.outcome:=p_body->>'outcome'; r.decided_on:=(p_body->>'decidedOn')::date;
                    r.reference:=btrim(p_body->>'reference'); r.reasons:=coalesce(p_body->'reasons','[]'::jsonb);
                    r.responsible:=p_body->>'responsible'; r.missing:=nullif(btrim(p_body->>'missing'),'');
                    r.corrects:=p_body->>'corrects'; r.correction:=nullif(btrim(p_body->>'correction'),'');
                    r.note:=nullif(btrim(p_body->>'note'),''); r.recorded_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid payer outcome' USING ERRCODE='22023';
                END;
                failure:=r.outcome IN ('rejected','denied','partly_paid');
                IF coalesce(r.id,'') !~ '^[0-9a-f]{32}$' OR r.line_id IS NULL
                    OR coalesce(r.outcome,'') NOT IN ('rejected','accepted','denied','partly_paid','paid','corrected')
                    OR coalesce(length(r.attempt_id),0) NOT BETWEEN 1 AND 200
                    OR coalesce(length(r.reference),0) NOT BETWEEN 1 AND 200 OR length(r.note)>1000
                    OR r.decided_on IS NULL OR r.decided_on>today OR jsonb_array_length(r.reasons)>20
                    OR failure<>(r.responsible IS NOT NULL AND r.missing IS NOT NULL AND jsonb_array_length(r.reasons)>0)
                    OR (NOT failure AND (r.responsible IS NOT NULL OR r.missing IS NOT NULL))
                    OR coalesce(r.responsible,'coordinator') NOT IN ('coordinator','supervisor','biller')
                    OR length(r.missing)>500 OR length(r.correction)>500
                    OR (r.outcome='corrected')<>(r.corrects IS NOT NULL AND r.correction IS NOT NULL)
                    OR (r.outcome='corrected' AND jsonb_array_length(r.reasons)>0)
                    OR (r.outcome<>'corrected' AND (r.corrects IS NOT NULL OR r.correction IS NOT NULL))
                THEN RAISE EXCEPTION 'Invalid payer outcome' USING ERRCODE='22023'; END IF;

                SELECT * INTO l FROM public.revenue_line x WHERE x.agency_id=a AND x.id=r.line_id FOR UPDATE;
                IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=l.case_id
                    AND x.agency_user_id=p_actor AND x.role='biller' AND x.scope='billing'
                    AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                THEN RAISE EXCEPTION 'Billing assignment required' USING ERRCODE='42501'; END IF;
                r.case_id:=l.case_id;
                IF r.decided_on<l.service_date THEN RAISE EXCEPTION 'Invalid payer outcome' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the outcomes. The same ID with other content is refused.
                SELECT * INTO old FROM public.billing_payer_outcome x WHERE x.agency_id=a AND x.id=r.id;
                IF FOUND THEN
                    IF (old.line_id,old.attempt_id,old.outcome,old.decided_on,old.reference,old.reasons,old.responsible,
                            old.missing,old.corrects,old.correction,old.note,old.recorded_by)
                        IS DISTINCT FROM (r.line_id,r.attempt_id,r.outcome,r.decided_on,r.reference,r.reasons,r.responsible,
                            r.missing,r.corrects,r.correction,r.note,r.recorded_by)
                    THEN RAISE EXCEPTION 'payer_outcome_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_outcome_view(a,r.line_id);
                END IF;

                v:=public.eisc_billing_outcome_view(a,l.id);
                IF NOT (v->>'received')::boolean OR v->>'attemptId' IS DISTINCT FROM r.attempt_id
                THEN RAISE EXCEPTION 'payer_outcome_not_received' USING ERRCODE='23514'; END IF;
                SELECT * INTO last FROM public.billing_payer_outcome x WHERE x.agency_id=a AND x.line_id=l.id
                    AND x.attempt_id=r.attempt_id ORDER BY x.created_at DESC,x.id LIMIT 1;
                IF last.outcome='corrected' THEN RAISE EXCEPTION 'payer_outcome_corrected' USING ERRCODE='23514'; END IF;
                IF r.outcome='corrected' THEN
                    IF last.id IS DISTINCT FROM r.corrects OR last.outcome NOT IN ('rejected','denied')
                    THEN RAISE EXCEPTION 'payer_outcome_nothing_to_correct' USING ERRCODE='23514'; END IF;
                    IF r.decided_on<last.decided_on THEN RAISE EXCEPTION 'Invalid payer outcome' USING ERRCODE='22023'; END IF;
                ELSIF last.outcome IN ('rejected','denied')
                THEN RAISE EXCEPTION 'payer_outcome_needs_correction' USING ERRCODE='23514'; END IF;

                r.created_at:=clock_timestamp();
                INSERT INTO public.billing_payer_outcome VALUES (r.*);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'billing','billing_payer_outcome','revenue_line',
                    l.id,r.created_at,encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex'),p_actor,r.created_at);
                RETURN public.eisc_billing_outcome_view(a,l.id);
            END $$;

            -- A reviewer export holds the payer's decisions on the lines of the case.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'billing_payer_outcome',x.id,to_jsonb(x) FROM public.billing_payer_outcome x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_billing_route_on(text,text,date),eisc_billing_outcome_view(text,text),
                eisc_billing_line_outcomes(text),eisc_billing_payer_outcome_record(text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
