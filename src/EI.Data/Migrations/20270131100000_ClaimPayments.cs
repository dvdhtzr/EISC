using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Claim payments (design page 14), the second half of the claim steps. Evaluation and visit claims follow the same
// rules as coordination lines after their submission. The biller records the payer's decisions with their reason
// codes as received; a rejected or denied claim takes nothing more until its correction is recorded. Money comes only
// from a remittance that the biller records and that an independent supervisor with the billing review confirms.
// Confirmed remittances are matched to bank deposits with the remittances of coordination lines. The filing limit
// holds a claim that is not submitted in time, unless the biller records relief once. EISC sends nothing.
[DbContext(typeof(EiscDbContext))]
[Migration("20270131100000_ClaimPayments")]
public sealed class ClaimPayments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE claim_payer_outcome(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                claim_kind text NOT NULL CHECK (claim_kind IN ('evaluation','visit')),
                claim_id text NOT NULL,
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
                FOREIGN KEY(agency_id,corrects) REFERENCES claim_payer_outcome(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX claim_payer_outcome_claim ON claim_payer_outcome(agency_id,claim_kind,claim_id,created_at);

            -- A remittance the payer sent for a claim, as the biller posted it.
            CREATE TABLE claim_remittance(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                claim_kind text NOT NULL CHECK (claim_kind IN ('evaluation','visit')),
                claim_id text NOT NULL,
                paid_on date NOT NULL,
                amount numeric(12,2) NOT NULL CHECK (amount>=0 AND amount<=99999999),
                allowed numeric(12,2) CHECK (allowed>=amount AND allowed<=99999999),
                reference text NOT NULL CHECK (length(reference) BETWEEN 1 AND 200 AND reference=btrim(reference)),
                note text CHECK (length(note)<=1000),
                posted_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,reference),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,posted_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX claim_remittance_claim ON claim_remittance(agency_id,claim_kind,claim_id);

            -- A supervisor's confirmation of a remittance, against the remittance advice they checked.
            CREATE TABLE claim_remittance_confirmation(
                agency_id text NOT NULL,
                remittance_id text NOT NULL,
                case_id text NOT NULL,
                source_reference text NOT NULL CHECK (length(source_reference) BETWEEN 1 AND 200 AND source_reference=btrim(source_reference)),
                note text CHECK (length(note)<=1000),
                confirmed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,remittance_id),
                FOREIGN KEY(agency_id,remittance_id) REFERENCES claim_remittance(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,confirmed_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE claim_filing_relief(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                claim_kind text NOT NULL CHECK (claim_kind IN ('evaluation','visit')),
                claim_id text NOT NULL,
                documentation text NOT NULL CHECK (length(documentation) BETWEEN 1 AND 500 AND documentation=btrim(documentation)),
                notice_sent_on date NOT NULL,
                acknowledged_on date NOT NULL CHECK (acknowledged_on>=notice_sent_on),
                acknowledgment text NOT NULL CHECK (length(acknowledgment) BETWEEN 1 AND 200 AND acknowledgment=btrim(acknowledgment)),
                note text CHECK (length(note)<=1000),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,claim_kind,claim_id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            -- One row for each claim remittance in a deposit, so that it belongs to one deposit at most.
            CREATE TABLE claim_deposit_match(
                agency_id text NOT NULL,
                remittance_id text NOT NULL,
                request_id text NOT NULL CHECK (request_id ~ '^[0-9a-f]{32}$'),
                deposit_id text NOT NULL,
                case_id text NOT NULL,
                amount numeric(12,2) NOT NULL CHECK (amount>=0),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,remittance_id),
                FOREIGN KEY(agency_id,remittance_id) REFERENCES claim_remittance_confirmation(agency_id,remittance_id),
                FOREIGN KEY(agency_id,deposit_id) REFERENCES billing_deposit(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['claim_payer_outcome','claim_remittance','claim_remittance_confirmation','claim_filing_relief',
                    'claim_deposit_match'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
                    EXECUTE format('CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting(''eisc.agency_id'',true))
                        WITH CHECK (agency_id=current_setting(''eisc.agency_id'',true))',t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I
                        FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I
                        FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('REVOKE ALL ON %I FROM PUBLIC',t);
                END LOOP;
            END $$;

            -- The day of service of a claim: the one its approval fixed, else the one its records give.
            CREATE FUNCTION eisc_claim_service_day(p_agency text,p_case text,p_kind text,p_claim text)
            RETURNS date LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce((SELECT (s.facts->>'serviceOn')::date FROM public.claim_step s WHERE s.agency_id=p_agency
                        AND s.claim_kind=p_kind AND s.claim_id=p_claim AND s.step='approval' ORDER BY s.created_at DESC,s.id DESC LIMIT 1),
                    (public.eisc_claim_current_facts(p_agency,p_case,p_kind,p_claim)->>'serviceOn')::date);
            $$;

            -- The filing clock of a claim, as for a coordination line: its limit, any relief and what holds it today.
            CREATE FUNCTION eisc_claim_filing_clock(p_agency text,p_case text,p_kind text,p_claim text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('today',t.today,'dayLimit',f.day_limit,'limit',k.due,'daysLeft',k.due-t.today,
                    'reliefDays',f.relief_days,
                    'policy',CASE WHEN f.policy_id IS NOT NULL THEN jsonb_build_object('id',f.policy_id,'version',f.policy_version) END,
                    'relief',CASE WHEN x.id IS NOT NULL THEN jsonb_build_object('id',x.id,'documentation',x.documentation,
                        'noticeSentOn',x.notice_sent_on,'acknowledgedOn',x.acknowledged_on,'acknowledgment',x.acknowledgment,
                        'note',x.note,'recordedBy',x.recorded_by,'at',x.created_at) END,
                    'holds',CASE WHEN k.due IS NOT NULL AND t.today>k.due
                        THEN jsonb_build_array(CASE WHEN x.id IS NULL THEN 'filing_limit_passed' ELSE 'relief_limit_passed' END)
                        ELSE '[]'::jsonb END)
                FROM (SELECT public.eisc_claim_service_day(p_agency,p_case,p_kind,p_claim) AS day) d
                CROSS JOIN LATERAL (SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date AS today
                    FROM public.agency g WHERE g.id=p_agency) t
                LEFT JOIN LATERAL public.eisc_claim_filing_limit(p_agency,d.day) f ON true
                LEFT JOIN public.claim_filing_relief x ON x.agency_id=p_agency AND x.claim_kind=p_kind AND x.claim_id=p_claim
                CROSS JOIN LATERAL (SELECT CASE WHEN x.id IS NULL THEN f.day_limit
                    ELSE greatest(f.day_limit,x.acknowledged_on+f.relief_days) END AS due) k;
            $$;

            -- The payer's decisions, the remittances and the money of a claim.
            CREATE FUNCTION eisc_claim_payments(p_agency text,p_kind text,p_claim text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                WITH own AS (SELECT o.* FROM public.claim_payer_outcome o WHERE o.agency_id=p_agency AND o.claim_kind=p_kind AND o.claim_id=p_claim),
                latest AS (SELECT o.* FROM own o ORDER BY o.created_at DESC,o.id DESC LIMIT 1),
                money AS (SELECT r.*,c.confirmed_by,c.source_reference,c.note AS confirmation_note,c.created_at AS confirmed_at,
                        m.deposit_id,d.bank_reference,d.deposited_on
                    FROM public.claim_remittance r
                    LEFT JOIN public.claim_remittance_confirmation c ON c.agency_id=r.agency_id AND c.remittance_id=r.id
                    LEFT JOIN public.claim_deposit_match m ON m.agency_id=r.agency_id AND m.remittance_id=r.id
                    LEFT JOIN public.billing_deposit d ON d.agency_id=m.agency_id AND d.id=m.deposit_id
                    WHERE r.agency_id=p_agency AND r.claim_kind=p_kind AND r.claim_id=p_claim),
                expected AS (SELECT s.amount FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind
                    AND s.claim_id=p_claim AND s.step='approval' ORDER BY s.created_at DESC,s.id DESC LIMIT 1),
                paid AS (SELECT coalesce(sum(amount) FILTER (WHERE confirmed_by IS NOT NULL),0) AS confirmed,
                    sum(allowed) FILTER (WHERE confirmed_by IS NOT NULL) AS allowed,
                    count(*) FILTER (WHERE confirmed_by IS NULL) AS waiting FROM money)
                SELECT jsonb_build_object(
                    'latest',(SELECT outcome FROM latest),
                    'latestId',(SELECT id FROM latest),
                    'needsCorrection',coalesce((SELECT outcome IN ('rejected','denied') FROM latest),false),
                    'outcomes',coalesce((SELECT jsonb_agg(jsonb_build_object('id',o.id,'outcome',o.outcome,'decidedOn',o.decided_on,
                        'reference',o.reference,'reasons',o.reasons,'responsible',o.responsible,'missing',o.missing,
                        'corrects',o.corrects,'correction',o.correction,'note',o.note,'recordedBy',o.recorded_by,'at',o.created_at)
                        ORDER BY o.created_at,o.id) FROM own o),'[]'::jsonb),
                    'remittances',coalesce((SELECT jsonb_agg(jsonb_build_object('id',m.id,'paidOn',m.paid_on,'amount',m.amount,
                        'allowed',m.allowed,'reference',m.reference,'note',m.note,'postedBy',m.posted_by,'at',m.created_at,
                        'confirmation',CASE WHEN m.confirmed_by IS NOT NULL THEN jsonb_build_object('by',m.confirmed_by,
                            'sourceReference',m.source_reference,'note',m.confirmation_note,'at',m.confirmed_at) END,
                        'deposit',CASE WHEN m.deposit_id IS NOT NULL THEN jsonb_build_object('id',m.deposit_id,
                            'bankReference',m.bank_reference,'depositedOn',m.deposited_on) END)
                        ORDER BY m.created_at,m.id) FROM money m),'[]'::jsonb),
                    'expected',(SELECT amount FROM expected),
                    'paid',p.confirmed,
                    'allowed',p.allowed,
                    'outstanding',(SELECT greatest(amount-p.confirmed,0) FROM expected),
                    'waiting',p.waiting)
                FROM paid p;
            $$;

            -- Where a claim stands and who acts next, now up to its payment and its filing limit.
            CREATE OR REPLACE FUNCTION eisc_claim_progress(p_agency text,p_case text,p_kind text,p_claim text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE v_facts jsonb:=public.eisc_claim_current_facts(p_agency,p_case,p_kind,p_claim);
                v_approval public.claim_step%ROWTYPE; v_release public.claim_step%ROWTYPE; v_submission public.claim_step%ROWTYPE;
                v_withdrawn boolean; v_changed boolean; v_state text; v_next text; v_who text; v_pay jsonb; v_late text;
            BEGIN
                SELECT * INTO v_approval FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='approval' ORDER BY s.created_at DESC,s.id DESC LIMIT 1;
                SELECT * INTO v_release FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='release';
                SELECT * INTO v_submission FROM public.claim_step s WHERE s.agency_id=p_agency AND s.claim_kind=p_kind AND s.claim_id=p_claim
                    AND s.step='submission';
                v_withdrawn:=CASE p_kind
                    WHEN 'evaluation' THEN EXISTS (SELECT 1 FROM public.evaluation_claim_void w WHERE w.agency_id=p_agency AND w.claim_id=p_claim)
                    ELSE EXISTS (SELECT 1 FROM public.visit_claim_void w WHERE w.agency_id=p_agency AND w.claim_id=p_claim) END;
                v_changed:=v_approval.id IS NOT NULL AND (NOT public.eisc_claim_is_clear(v_facts)
                    OR public.eisc_claim_fingerprint(v_facts)<>public.eisc_claim_fingerprint(v_approval.facts));
                v_pay:=public.eisc_claim_payments(p_agency,p_kind,p_claim);
                v_late:=CASE WHEN v_submission.id IS NULL
                    THEN public.eisc_claim_filing_clock(p_agency,p_case,p_kind,p_claim)->'holds'->>0 END;
                IF v_withdrawn THEN v_state:='withdrawn'; v_next:='none';
                ELSIF v_submission.id IS NOT NULL THEN
                    IF (v_pay->>'needsCorrection')::boolean THEN v_state:='needs_correction'; v_next:='correct'; v_who:='biller';
                    ELSIF (v_pay->>'waiting')::integer>0 THEN v_state:='remittance_recorded'; v_next:='confirm_remittance'; v_who:='supervisor';
                    ELSIF (v_pay->>'paid')::numeric>0 AND (v_pay->>'outstanding')::numeric=0 THEN v_state:='paid'; v_next:='none';
                    ELSE v_state:='submitted'; v_next:='record_outcome'; v_who:='biller';
                    END IF;
                ELSIF v_late='filing_limit_passed' THEN v_state:='late'; v_next:='record_relief'; v_who:='biller';
                ELSIF v_late='relief_limit_passed' THEN v_state:='late'; v_next:='none';
                ELSIF v_release.id IS NOT NULL THEN v_state:='released'; v_next:='submit'; v_who:='biller';
                ELSIF v_approval.id IS NOT NULL AND NOT v_changed THEN v_state:='approved'; v_next:='release'; v_who:='biller';
                ELSIF NOT public.eisc_claim_is_clear(v_facts) THEN v_state:='held'; v_next:='clear_holds';
                    v_who:=coalesce(v_facts->'holds'->0->>'who','coordinator');
                ELSE v_state:=CASE WHEN v_approval.id IS NOT NULL THEN 'changed' ELSE 'ready' END; v_next:='approve'; v_who:='supervisor';
                END IF;
                RETURN jsonb_build_object('state',v_state,'next',v_next,'who',v_who,'changedSinceApproval',v_changed,
                    'approval',CASE WHEN v_approval.id IS NOT NULL THEN jsonb_build_object('by',v_approval.recorded_by,'at',v_approval.created_at,
                        'amount',v_approval.amount,'note',v_approval.note) END,
                    'release',CASE WHEN v_release.id IS NOT NULL THEN jsonb_build_object('by',v_release.recorded_by,'at',v_release.created_at) END,
                    'submission',CASE WHEN v_submission.id IS NOT NULL THEN jsonb_build_object('by',v_submission.recorded_by,
                        'at',v_submission.created_at,'submittedOn',v_submission.submitted_on,'reference',v_submission.reference) END,
                    'filing',public.eisc_claim_filing_clock(p_agency,p_case,p_kind,p_claim),
                    'payments',v_pay);
            END $$;

            -- The filing limit holds approval, release and submission once it has passed. The anchors are single lines, so
            -- that the line endings of the stored definitions do not matter.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_claims_step(text,text,jsonb)'::regprocedure);
                v_anchor text:=$a$AND x.step='release';$a$;
            BEGIN
                IF length(v_old)-length(replace(v_old,v_anchor,''))<>length(v_anchor) THEN
                    RAISE EXCEPTION 'The claim steps have an unexpected definition'; END IF;
                v_old:=replace(v_old,v_anchor,v_anchor||$sql$
                IF jsonb_typeof(v_progress->'submission') IS DISTINCT FROM 'object' THEN
                    v_zone:=public.eisc_claim_filing_clock(a,p_case,s.claim_kind,s.claim_id)->'holds'->>0;
                    IF v_zone IS NOT NULL THEN RAISE EXCEPTION '%',v_zone USING ERRCODE='23514'; END IF;
                END IF;$sql$);
                -- A submitted claim now moves on to its payment, so its state says more than "submitted".
                v_anchor:=$a$IF v_progress->>'state'='submitted' THEN RAISE EXCEPTION 'claim_submitted'$a$;
                IF length(v_old)-length(replace(v_old,v_anchor,''))<>length(v_anchor) THEN
                    RAISE EXCEPTION 'The claim steps have an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_anchor,$a$IF jsonb_typeof(v_progress->'submission')='object' THEN RAISE EXCEPTION 'claim_submitted'$a$);
            END $$;

            -- One record of what happened after the submission: the payer's decision, its correction, a remittance and
            -- its confirmation, or relief from the filing limit before the submission.
            CREATE FUNCTION eisc_claims_payment(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_kind text:=p_body->>'kind';
                v_claim_kind text:=p_body->>'claimKind'; v_claim text:=p_body->>'claimId'; v_id text:=p_body->>'id';
                v_submission public.claim_step%ROWTYPE; v_day date; v_pay jsonb; v_failure boolean; v_at timestamptz:=clock_timestamp();
                o public.claim_payer_outcome%ROWTYPE; old_o public.claim_payer_outcome%ROWTYPE; last_o public.claim_payer_outcome%ROWTYPE;
                m public.claim_remittance%ROWTYPE; old_m public.claim_remittance%ROWTYPE;
                c public.claim_remittance_confirmation%ROWTYPE; old_c public.claim_remittance_confirmation%ROWTYPE;
                f public.claim_filing_relief%ROWTYPE; old_f public.claim_filing_relief%ROWTYPE; v_row jsonb;
            BEGIN
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR coalesce(v_kind,'') NOT IN ('outcome','correction','remittance','confirmation','relief')
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['kind','id','claimKind','claimId']||CASE v_kind
                        WHEN 'outcome' THEN ARRAY['outcome','decidedOn','reference','reasons','responsible','missing','note']
                        WHEN 'correction' THEN ARRAY['corrects','correction','decidedOn','reference','note']
                        WHEN 'remittance' THEN ARRAY['paidOn','amount','allowed','reference','note']
                        WHEN 'confirmation' THEN ARRAY['remittanceId','sourceReference','note']
                        ELSE ARRAY['documentation','noticeSentOn','acknowledgedOn','acknowledgment','note'] END))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_claim_kind,'') NOT IN ('evaluation','visit')
                THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                -- A supervisor confirms remittances; the biller records the rest.
                IF v_kind='confirmation' THEN SELECT * INTO me FROM public.eisc_claim_review_access(a,p_actor,p_case);
                ELSE SELECT * INTO me FROM public.eisc_claim_access(a,p_actor,p_case); END IF;
                IF NOT EXISTS (SELECT 1 FROM public.evaluation_claim k WHERE v_claim_kind='evaluation' AND k.agency_id=a AND k.case_id=p_case AND k.id=v_claim
                    UNION ALL SELECT 1 FROM public.visit_claim k WHERE v_claim_kind='visit' AND k.agency_id=a AND k.case_id=p_case AND k.id=v_claim)
                THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc_claim_step:'||a||':'||v_claim_kind||':'||v_claim,0));
                SELECT * INTO v_submission FROM public.claim_step x WHERE x.agency_id=a AND x.claim_kind=v_claim_kind AND x.claim_id=v_claim
                    AND x.step='submission';
                v_day:=public.eisc_claim_service_day(a,p_case,v_claim_kind,v_claim);
                v_pay:=public.eisc_claim_payments(a,v_claim_kind,v_claim);

                IF v_kind IN ('outcome','correction') THEN
                    IF jsonb_typeof(coalesce(p_body->'reasons','[]'::jsonb))<>'array'
                        OR EXISTS (SELECT 1 FROM jsonb_array_elements(coalesce(p_body->'reasons','[]'::jsonb)) x
                            WHERE jsonb_typeof(x)<>'object' OR (SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(x) k) IS DISTINCT FROM ARRAY['code','text']
                                OR jsonb_typeof(x->'code')<>'string' OR jsonb_typeof(x->'text')<>'string'
                                OR length(x->>'code') NOT BETWEEN 1 AND 40 OR length(x->>'text') NOT BETWEEN 1 AND 1000
                                OR btrim(x->>'code')='' OR btrim(x->>'text')='')
                    THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                    BEGIN
                        o.agency_id:=a; o.id:=v_id; o.case_id:=p_case; o.claim_kind:=v_claim_kind; o.claim_id:=v_claim;
                        o.outcome:=CASE WHEN v_kind='correction' THEN 'corrected' ELSE p_body->>'outcome' END;
                        o.decided_on:=(p_body->>'decidedOn')::date; o.reference:=btrim(p_body->>'reference');
                        o.reasons:=coalesce(p_body->'reasons','[]'::jsonb); o.responsible:=p_body->>'responsible';
                        o.missing:=nullif(btrim(p_body->>'missing'),''); o.corrects:=p_body->>'corrects';
                        o.correction:=nullif(btrim(p_body->>'correction'),''); o.note:=nullif(btrim(p_body->>'note'),''); o.recorded_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023';
                    END;
                    v_failure:=o.outcome IN ('rejected','denied','partly_paid');
                    IF coalesce(o.outcome,'') NOT IN ('rejected','accepted','denied','partly_paid','paid','corrected')
                        OR coalesce(length(o.reference),0) NOT BETWEEN 1 AND 200 OR length(o.note)>1000
                        OR o.decided_on IS NULL OR o.decided_on>me.today OR jsonb_array_length(o.reasons)>20
                        OR v_failure<>(o.responsible IS NOT NULL AND o.missing IS NOT NULL AND jsonb_array_length(o.reasons)>0)
                        OR (NOT v_failure AND (o.responsible IS NOT NULL OR o.missing IS NOT NULL))
                        OR coalesce(o.responsible,'coordinator') NOT IN ('coordinator','supervisor','biller')
                        OR length(o.missing)>500 OR length(o.correction)>500
                        OR (o.outcome='corrected')<>(o.corrects IS NOT NULL AND o.correction IS NOT NULL)
                    THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_o FROM public.claim_payer_outcome x WHERE x.agency_id=a AND x.id=o.id;
                    IF FOUND THEN
                        IF (old_o.case_id,old_o.claim_kind,old_o.claim_id,old_o.outcome,old_o.decided_on,old_o.reference,old_o.reasons,
                                old_o.responsible,old_o.missing,old_o.corrects,old_o.correction,old_o.note,old_o.recorded_by)
                            IS DISTINCT FROM (o.case_id,o.claim_kind,o.claim_id,o.outcome,o.decided_on,o.reference,o.reasons,
                                o.responsible,o.missing,o.corrects,o.correction,o.note,o.recorded_by)
                        THEN RAISE EXCEPTION 'claim_payment_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_claims_view(a,p_actor,p_case);
                    END IF;
                ELSIF v_kind='remittance' THEN
                    BEGIN
                        m.agency_id:=a; m.id:=v_id; m.case_id:=p_case; m.claim_kind:=v_claim_kind; m.claim_id:=v_claim;
                        m.paid_on:=(p_body->>'paidOn')::date; m.amount:=(p_body->>'amount')::numeric;
                        m.allowed:=(p_body->>'allowed')::numeric; m.reference:=btrim(p_body->>'reference');
                        m.note:=nullif(btrim(p_body->>'note'),''); m.posted_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023';
                    END;
                    IF m.paid_on IS NULL OR m.paid_on>me.today OR jsonb_typeof(p_body->'amount')<>'number'
                        OR m.amount<0 OR m.amount>99999999 OR (p_body->>'amount')::numeric<>round((p_body->>'amount')::numeric,2)
                        OR (p_body->'allowed' IS NOT NULL AND jsonb_typeof(p_body->'allowed') NOT IN ('number','null'))
                        OR m.allowed<m.amount OR m.allowed>99999999 OR (p_body->>'allowed')::numeric<>round((p_body->>'allowed')::numeric,2)
                        OR coalesce(length(m.reference),0) NOT BETWEEN 1 AND 200 OR length(m.note)>1000
                    THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_m FROM public.claim_remittance x WHERE x.agency_id=a AND x.id=m.id;
                    IF FOUND THEN
                        IF (old_m.case_id,old_m.claim_kind,old_m.claim_id,old_m.paid_on,old_m.amount,old_m.allowed,old_m.reference,old_m.note,old_m.posted_by)
                            IS DISTINCT FROM (m.case_id,m.claim_kind,m.claim_id,m.paid_on,m.amount,m.allowed,m.reference,m.note,m.posted_by)
                        THEN RAISE EXCEPTION 'claim_payment_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_claims_view(a,p_actor,p_case);
                    END IF;
                ELSIF v_kind='confirmation' THEN
                    c.agency_id:=a; c.remittance_id:=p_body->>'remittanceId'; c.case_id:=p_case;
                    c.source_reference:=btrim(p_body->>'sourceReference'); c.note:=nullif(btrim(p_body->>'note'),''); c.confirmed_by:=p_actor;
                    SELECT * INTO old_m FROM public.claim_remittance x WHERE x.agency_id=a AND x.id=c.remittance_id
                        AND x.claim_kind=v_claim_kind AND x.claim_id=v_claim;
                    IF old_m.id IS NULL OR coalesce(length(c.source_reference),0) NOT BETWEEN 1 AND 200 OR length(c.note)>1000
                    THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_c FROM public.claim_remittance_confirmation x WHERE x.agency_id=a AND x.remittance_id=c.remittance_id;
                    IF FOUND THEN
                        IF (old_c.source_reference,old_c.note,old_c.confirmed_by) IS DISTINCT FROM (c.source_reference,c.note,c.confirmed_by)
                        THEN RAISE EXCEPTION 'remittance_confirmed' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_claims_view(a,p_actor,p_case);
                    END IF;
                ELSE
                    BEGIN
                        f.agency_id:=a; f.id:=v_id; f.case_id:=p_case; f.claim_kind:=v_claim_kind; f.claim_id:=v_claim;
                        f.documentation:=btrim(p_body->>'documentation'); f.acknowledgment:=btrim(p_body->>'acknowledgment');
                        f.notice_sent_on:=(p_body->>'noticeSentOn')::date; f.acknowledged_on:=(p_body->>'acknowledgedOn')::date;
                        f.note:=nullif(btrim(p_body->>'note'),''); f.recorded_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023';
                    END;
                    IF coalesce(length(f.documentation),0) NOT BETWEEN 1 AND 500 OR coalesce(length(f.acknowledgment),0) NOT BETWEEN 1 AND 200
                        OR length(f.note)>1000 OR f.notice_sent_on IS NULL OR f.acknowledged_on IS NULL OR f.acknowledged_on<f.notice_sent_on
                        OR f.acknowledged_on>me.today OR f.notice_sent_on<v_day
                    THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_f FROM public.claim_filing_relief x WHERE x.agency_id=a AND x.id=f.id;
                    IF FOUND THEN
                        IF (old_f.case_id,old_f.claim_kind,old_f.claim_id,old_f.documentation,old_f.notice_sent_on,old_f.acknowledged_on,
                                old_f.acknowledgment,old_f.note,old_f.recorded_by)
                            IS DISTINCT FROM (f.case_id,f.claim_kind,f.claim_id,f.documentation,f.notice_sent_on,f.acknowledged_on,
                                f.acknowledgment,f.note,f.recorded_by)
                        THEN RAISE EXCEPTION 'claim_payment_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_claims_view(a,p_actor,p_case);
                    END IF;
                END IF;

                IF NOT me.is_open THEN RAISE EXCEPTION 'claim_case_closed' USING ERRCODE='23514'; END IF;
                IF v_kind='relief' THEN
                    IF v_submission.id IS NOT NULL THEN RAISE EXCEPTION 'filing_relief_submitted' USING ERRCODE='23514'; END IF;
                    IF v_day IS NULL OR NOT EXISTS (SELECT 1 FROM public.eisc_claim_filing_limit(a,v_day))
                    THEN RAISE EXCEPTION 'filing_limit_unknown' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.claim_filing_relief x WHERE x.agency_id=a AND x.claim_kind=v_claim_kind AND x.claim_id=v_claim)
                    THEN RAISE EXCEPTION 'filing_relief_recorded' USING ERRCODE='23514'; END IF;
                    f.created_at:=v_at; INSERT INTO public.claim_filing_relief VALUES (f.*); v_row:=to_jsonb(f);
                ELSE
                    -- Everything else follows the submission.
                    IF v_submission.id IS NULL THEN RAISE EXCEPTION 'claim_not_submitted' USING ERRCODE='23514'; END IF;
                    IF v_kind IN ('outcome','correction') THEN
                        IF o.decided_on<v_submission.submitted_on THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                        SELECT * INTO last_o FROM public.claim_payer_outcome x WHERE x.agency_id=a AND x.claim_kind=v_claim_kind
                            AND x.claim_id=v_claim ORDER BY x.created_at DESC,x.id DESC LIMIT 1;
                        IF o.outcome='corrected' THEN
                            IF last_o.id IS DISTINCT FROM o.corrects OR last_o.outcome NOT IN ('rejected','denied')
                            THEN RAISE EXCEPTION 'payer_outcome_nothing_to_correct' USING ERRCODE='23514'; END IF;
                            IF o.decided_on<last_o.decided_on THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                        ELSIF last_o.outcome IN ('rejected','denied')
                        THEN RAISE EXCEPTION 'payer_outcome_needs_correction' USING ERRCODE='23514'; END IF;
                        o.created_at:=v_at; INSERT INTO public.claim_payer_outcome VALUES (o.*); v_row:=to_jsonb(o);
                    ELSIF v_kind='remittance' THEN
                        IF coalesce(v_pay->>'latest','') NOT IN ('accepted','paid','partly_paid')
                        THEN RAISE EXCEPTION 'claim_no_payment_decision' USING ERRCODE='23514'; END IF;
                        IF m.paid_on<v_submission.submitted_on THEN RAISE EXCEPTION 'Invalid claim payment' USING ERRCODE='22023'; END IF;
                        IF EXISTS (SELECT 1 FROM public.claim_remittance x WHERE x.agency_id=a AND x.reference=m.reference)
                        THEN RAISE EXCEPTION 'remittance_reference_used' USING ERRCODE='23514'; END IF;
                        m.created_at:=v_at; INSERT INTO public.claim_remittance VALUES (m.*); v_row:=to_jsonb(m);
                    ELSE
                        -- The supervisor did not post the remittance, under any account of theirs.
                        IF EXISTS (SELECT 1 FROM public.user_account me_u JOIN public.user_account other
                                ON other.agency_id=me_u.agency_id AND other.id=old_m.posted_by
                                WHERE me_u.agency_id=a AND me_u.id=p_actor
                                  AND (other.id=me_u.id OR (other.person_id IS NOT NULL AND other.person_id=me_u.person_id)))
                        THEN RAISE EXCEPTION 'claim_reviewer_not_independent' USING ERRCODE='23514'; END IF;
                        c.created_at:=v_at; INSERT INTO public.claim_remittance_confirmation VALUES (c.*); v_row:=to_jsonb(c);
                    END IF;
                END IF;
                PERFORM public.eisc_claim_audit(a,p_actor,'claim_'||v_kind,v_id,v_row,'claim_payment');
                RETURN public.eisc_claims_view(a,p_actor,p_case);
            END $$;

            -- Confirmed claim remittances, with the route of their day of service.
            CREATE FUNCTION eisc_billing_claim_remittances(p_agency text)
            RETURNS TABLE(remittance_id text,case_id text,claim_kind text,claim_id text,amount numeric,route text,paid_at timestamptz,reference text)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT r.id,r.case_id,r.claim_kind,r.claim_id,r.amount,
                    public.eisc_billing_route_on(p_agency,r.case_id,public.eisc_claim_service_day(p_agency,r.case_id,r.claim_kind,r.claim_id)),
                    c.created_at,r.reference
                FROM public.claim_remittance r JOIN public.claim_remittance_confirmation c ON c.agency_id=r.agency_id AND c.remittance_id=r.id
                WHERE r.agency_id=p_agency;
            $$;

            -- A deposit holds the remittances of coordination lines and of claims.
            CREATE OR REPLACE FUNCTION eisc_billing_deposit_view(p_agency text,p_deposit text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH m AS (SELECT x.evidence_id,r.remittance_id,x.case_id,x.line_id,NULL::text AS claim_kind,NULL::text AS claim_id,
                        x.amount,x.recorded_by,x.created_at FROM public.billing_deposit_match x
                    JOIN public.eisc_billing_remittances(p_agency) r ON r.evidence_id=x.evidence_id
                    WHERE x.agency_id=p_agency AND x.deposit_id=p_deposit
                    UNION ALL SELECT x.remittance_id,r.reference,x.case_id,NULL,r.claim_kind,r.claim_id,x.amount,x.recorded_by,x.created_at
                    FROM public.claim_deposit_match x JOIN public.claim_remittance r ON r.agency_id=x.agency_id AND r.id=x.remittance_id
                    WHERE x.agency_id=p_agency AND x.deposit_id=p_deposit),
                total AS (SELECT coalesce(sum(amount),0) AS s FROM m)
                SELECT jsonb_build_object('id',d.id,'depositedOn',d.deposited_on,'amount',d.amount,'route',d.route,
                    'bankReference',d.bank_reference,'note',d.note,'recordedBy',d.recorded_by,'at',d.created_at,
                    'remitted',t.s,'difference',d.amount-t.s,
                    'status',CASE WHEN d.amount=t.s THEN 'matched' ELSE 'unmatched' END,
                    'matches',coalesce((SELECT jsonb_agg(jsonb_build_object('evidenceId',m.evidence_id,
                        'remittanceId',m.remittance_id,'caseId',m.case_id,'lineId',m.line_id,'claimKind',m.claim_kind,'claimId',m.claim_id,
                        'amount',m.amount,'recordedBy',m.recorded_by,'at',m.created_at) ORDER BY m.created_at,m.evidence_id) FROM m),'[]'::jsonb))
                FROM public.billing_deposit d CROSS JOIN total t WHERE d.agency_id=p_agency AND d.id=p_deposit;
            $$;

            -- The deposits, and the confirmed remittances of the biller's cases, of lines and of claims, that no deposit holds.
            CREATE OR REPLACE FUNCTION eisc_billing_deposit_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['biller']);
                RETURN jsonb_build_object(
                    'today',(SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date FROM public.agency g WHERE g.id=a),
                    'deposits',coalesce((SELECT jsonb_agg(public.eisc_billing_deposit_view(a,d.id)
                        ORDER BY d.deposited_on DESC,d.created_at DESC) FROM public.billing_deposit d WHERE d.agency_id=a),'[]'::jsonb),
                    'remittances',coalesce((SELECT jsonb_agg(x.item ORDER BY x.paid_at,x.id) FROM (
                        SELECT r.evidence_id AS id,r.paid_at,jsonb_build_object('evidenceId',r.evidence_id,'remittanceId',r.remittance_id,
                            'caseId',r.case_id,'lineId',r.line_id,'claimKind',NULL,'claimId',NULL,'amount',r.amount,
                            'route',r.route,'paidAt',r.paid_at,'reference',r.reference) AS item
                        FROM public.eisc_billing_remittances(a) r
                        WHERE NOT EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.evidence_id=r.evidence_id)
                          AND EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a AND s.case_id=r.case_id
                            AND s.agency_user_id=p_actor AND s.role='biller' AND s.scope='billing'
                            AND s."start"<=clock_timestamp() AND (s."end" IS NULL OR s."end">clock_timestamp()))
                        UNION ALL
                        SELECT r.remittance_id,r.paid_at,jsonb_build_object('evidenceId',r.remittance_id,'remittanceId',r.reference,
                            'caseId',r.case_id,'lineId',NULL,'claimKind',r.claim_kind,'claimId',r.claim_id,'amount',r.amount,
                            'route',r.route,'paidAt',r.paid_at,'reference',r.reference)
                        FROM public.eisc_billing_claim_remittances(a) r
                        WHERE NOT EXISTS (SELECT 1 FROM public.claim_deposit_match x WHERE x.agency_id=a AND x.remittance_id=r.remittance_id)
                          AND EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a AND s.case_id=r.case_id
                            AND s.agency_user_id=p_actor AND s.role='biller' AND s.scope='billing'
                            AND s."start"<=clock_timestamp() AND (s."end" IS NULL OR s."end">clock_timestamp()))) x),'[]'::jsonb));
            END $$;

            -- The biller records a deposit, or matches remittances of lines and of claims to one. Each change is placed at
            -- a single line of the stored definition.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_billing_deposit_record(text,jsonb)'::regprocedure); v_new text:=v_old; v_pair text[];
            BEGIN
                FOREACH v_pair SLICE 1 IN ARRAY ARRAY[
                    ARRAY[$a$r record; v_total numeric;$a$,$a$r record; v_total numeric; v_claim record;$a$],
                    -- A repeated match that holds remittances of claims is compared with both tables.
                    ARRAY[$a$IF EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request) THEN$a$,
                    $a$IF EXISTS (SELECT 1 FROM public.claim_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request) THEN
                    IF (SELECT array_agg(y.i ORDER BY y.i) FROM (SELECT x.evidence_id AS i FROM public.billing_deposit_match x
                            WHERE x.agency_id=a AND x.request_id=v_request UNION ALL SELECT x.remittance_id FROM public.claim_deposit_match x
                            WHERE x.agency_id=a AND x.request_id=v_request) y) IS DISTINCT FROM v_ids
                        OR EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request
                            AND (x.deposit_id<>d.id OR x.recorded_by<>p_actor))
                        OR EXISTS (SELECT 1 FROM public.claim_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request
                            AND (x.deposit_id<>d.id OR x.recorded_by<>p_actor))
                    THEN RAISE EXCEPTION 'deposit_match_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_deposit_view(a,d.id);
                END IF;
                IF EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request) THEN$a$],
                    -- The total counts the remittances of claims too.
                    ARRAY[$a$SELECT coalesce(sum(x.amount),0) INTO v_total FROM public.billing_deposit_match x$a$,
                    $a$SELECT (SELECT coalesce(sum(y.amount),0) FROM public.claim_deposit_match y WHERE y.agency_id=a AND y.deposit_id=d.id)
                    +coalesce(sum(x.amount),0) INTO v_total FROM public.billing_deposit_match x$a$],
                    -- A claim remittance is matched in its own table.
                    ARRAY[$a$FOR r IN SELECT i AS id,m.* FROM unnest(v_ids) i LEFT JOIN public.eisc_billing_remittances(a) m ON m.evidence_id=i LOOP$a$,
                    $a$FOR r IN SELECT i AS id,m.* FROM unnest(v_ids) i LEFT JOIN public.eisc_billing_remittances(a) m ON m.evidence_id=i LOOP
                    IF r.evidence_id IS NULL AND EXISTS (SELECT 1 FROM public.eisc_billing_claim_remittances(a) k WHERE k.remittance_id=r.id) THEN
                        SELECT k.* INTO v_claim FROM public.eisc_billing_claim_remittances(a) k WHERE k.remittance_id=r.id;
                        IF NOT EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a
                            AND s.case_id=v_claim.case_id AND s.agency_user_id=p_actor AND s.role='biller' AND s.scope='billing'
                            AND s."start"<=clock_timestamp() AND (s."end" IS NULL OR s."end">clock_timestamp()))
                        THEN RAISE EXCEPTION 'Billing assignment required' USING ERRCODE='42501'; END IF;
                        IF v_claim.route IS DISTINCT FROM d.route THEN RAISE EXCEPTION 'deposit_route_differs' USING ERRCODE='23514'; END IF;
                        IF EXISTS (SELECT 1 FROM public.claim_deposit_match x WHERE x.agency_id=a AND x.remittance_id=r.id)
                        THEN RAISE EXCEPTION 'deposit_remittance_matched' USING ERRCODE='23514'; END IF;
                        INSERT INTO public.claim_deposit_match VALUES (a,r.id,v_request,d.id,v_claim.case_id,v_claim.amount,p_actor,v_at);
                        CONTINUE;
                    END IF;$a$]] LOOP
                    IF length(v_new)-length(replace(v_new,v_pair[1],''))<>length(v_pair[1]) THEN
                        RAISE EXCEPTION 'The deposits have an unexpected definition: %',left(v_pair[1],60); END IF;
                    v_new:=replace(v_new,v_pair[1],v_pair[2]);
                END LOOP;
                EXECUTE v_new;
            END $$;

            -- The reviewer export holds every payment record of the case's claims.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'claim_payer_outcome',x.id,to_jsonb(x) FROM public.claim_payer_outcome x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'claim_remittance',x.id,to_jsonb(x) FROM public.claim_remittance x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'claim_remittance_confirmation',x.remittance_id,to_jsonb(x) FROM public.claim_remittance_confirmation x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'claim_filing_relief',x.id,to_jsonb(x) FROM public.claim_filing_relief x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'claim_deposit_match',x.remittance_id,to_jsonb(x)||jsonb_build_object('deposit',to_jsonb(d))
                    FROM public.claim_deposit_match x JOIN public.billing_deposit d ON d.agency_id=x.agency_id AND d.id=x.deposit_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_claims\_%' OR p.proname LIKE 'eisc\_claim\_%'
                        OR p.proname IN ('eisc_billing_claim_remittances','eisc_billing_deposit_view','eisc_billing_deposit_list',
                            'eisc_billing_deposit_record')) LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
