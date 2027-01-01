using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Deposits (design page 14). The biller records each bank deposit, with its day, amount, route and bank reference,
// and matches it to remittances that a supervisor confirmed. A remittance belongs to one deposit at most. A deposit
// is matched only when its remittances add up to its amount. Otherwise it stays open as unmatched, with the
// difference, for someone to investigate. EISC moves no money and records no payroll.
[DbContext(typeof(EiscDbContext))]
[Migration("20270125100000_Deposits")]
public sealed class Deposits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE billing_deposit(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                deposited_on date NOT NULL,
                amount numeric(12,2) NOT NULL CHECK (amount>0 AND amount<=99999999),
                route text NOT NULL CHECK (route IN ('medicaid','municipal_escrow')),
                bank_reference text NOT NULL CHECK (length(bank_reference) BETWEEN 1 AND 200 AND bank_reference=btrim(bank_reference)),
                note text CHECK (length(note)<=1000),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,bank_reference),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            -- One row for each remittance, so that it belongs to one deposit at most.
            CREATE TABLE billing_deposit_match(
                agency_id text NOT NULL,
                evidence_id text NOT NULL,
                request_id text NOT NULL CHECK (request_id ~ '^[0-9a-f]{32}$'),
                deposit_id text NOT NULL,
                case_id text NOT NULL,
                line_id text NOT NULL,
                amount numeric(12,2) NOT NULL CHECK (amount>=0),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,evidence_id),
                FOREIGN KEY(agency_id,evidence_id) REFERENCES revenue_evidence(agency_id,id),
                FOREIGN KEY(agency_id,deposit_id) REFERENCES billing_deposit(agency_id,id),
                FOREIGN KEY(agency_id,line_id) REFERENCES revenue_line(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['billing_deposit','billing_deposit_match'] LOOP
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

            -- A confirmed remittance with the route its line was submitted with.
            CREATE FUNCTION eisc_billing_remittances(p_agency text)
            RETURNS TABLE(evidence_id text,remittance_id text,case_id text,line_id text,amount numeric,route text,
                paid_at timestamptz,reference text)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT e.id,e.payload->>'remittanceId',e.case_id,e.payload->>'lineId',(e.payload->>'amount')::numeric,
                    (SELECT a.authority->>'route' FROM public.billing_submission_authority a
                        WHERE a.agency_id=e.agency_id AND a.line_id=e.payload->>'lineId' ORDER BY a.revision DESC LIMIT 1),
                    e.effective_at,e.source_reference
                FROM public.revenue_evidence e WHERE e.agency_id=p_agency AND e.kind='payment';
            $$;

            CREATE FUNCTION eisc_billing_deposit_view(p_agency text,p_deposit text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH m AS (SELECT x.*,r.remittance_id FROM public.billing_deposit_match x
                    JOIN public.eisc_billing_remittances(p_agency) r ON r.evidence_id=x.evidence_id
                    WHERE x.agency_id=p_agency AND x.deposit_id=p_deposit),
                total AS (SELECT coalesce(sum(amount),0) AS s FROM m)
                SELECT jsonb_build_object('id',d.id,'depositedOn',d.deposited_on,'amount',d.amount,'route',d.route,
                    'bankReference',d.bank_reference,'note',d.note,'recordedBy',d.recorded_by,'at',d.created_at,
                    'remitted',t.s,'difference',d.amount-t.s,
                    'status',CASE WHEN d.amount=t.s THEN 'matched' ELSE 'unmatched' END,
                    'matches',coalesce((SELECT jsonb_agg(jsonb_build_object('evidenceId',m.evidence_id,
                        'remittanceId',m.remittance_id,'caseId',m.case_id,'lineId',m.line_id,'amount',m.amount,
                        'recordedBy',m.recorded_by,'at',m.created_at) ORDER BY m.created_at,m.evidence_id) FROM m),'[]'::jsonb))
                FROM public.billing_deposit d CROSS JOIN total t WHERE d.agency_id=p_agency AND d.id=p_deposit;
            $$;

            -- The deposits, and the confirmed remittances of the biller's cases that no deposit holds yet.
            CREATE FUNCTION eisc_billing_deposit_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['biller']);
                RETURN jsonb_build_object(
                    'today',(SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date FROM public.agency g WHERE g.id=a),
                    'deposits',coalesce((SELECT jsonb_agg(public.eisc_billing_deposit_view(a,d.id)
                        ORDER BY d.deposited_on DESC,d.created_at DESC) FROM public.billing_deposit d WHERE d.agency_id=a),'[]'::jsonb),
                    'remittances',coalesce((SELECT jsonb_agg(jsonb_build_object('evidenceId',r.evidence_id,
                        'remittanceId',r.remittance_id,'caseId',r.case_id,'lineId',r.line_id,'amount',r.amount,
                        'route',r.route,'paidAt',r.paid_at,'reference',r.reference) ORDER BY r.paid_at,r.evidence_id)
                        FROM public.eisc_billing_remittances(a) r
                        WHERE NOT EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.evidence_id=r.evidence_id)
                          AND EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a AND s.case_id=r.case_id
                            AND s.agency_user_id=p_actor AND s.role='biller' AND s.scope='billing'
                            AND s."start"<=clock_timestamp() AND (s."end" IS NULL OR s."end">clock_timestamp()))),'[]'::jsonb));
            END $$;

            -- The biller records a deposit, or matches remittances to one.
            CREATE FUNCTION eisc_billing_deposit_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); d public.billing_deposit%ROWTYPE;
                old public.billing_deposit%ROWTYPE; today date; v_ids text[]; v_request text; v_at timestamptz;
                r record; v_total numeric;
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['biller']);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR p_body->>'kind' IS NULL
                    OR p_body->>'kind' NOT IN ('deposit','match') OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k <> ALL(CASE WHEN p_body->>'kind'='deposit'
                        THEN ARRAY['kind','id','depositedOn','amount','route','bankReference','note']
                        ELSE ARRAY['kind','id','depositId','evidenceIds'] END))
                THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023'; END IF;
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO today FROM public.agency g WHERE g.id=a;

                IF p_body->>'kind'='deposit' THEN
                    BEGIN
                        d.agency_id:=a; d.id:=p_body->>'id'; d.deposited_on:=(p_body->>'depositedOn')::date;
                        d.amount:=(p_body->>'amount')::numeric; d.route:=p_body->>'route';
                        d.bank_reference:=btrim(p_body->>'bankReference'); d.note:=nullif(btrim(p_body->>'note'),'');
                        d.recorded_by:=p_actor;
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023';
                    END;
                    IF coalesce(d.id,'') !~ '^[0-9a-f]{32}$' OR d.deposited_on IS NULL OR d.deposited_on>today
                        OR jsonb_typeof(p_body->'amount')<>'number' OR d.amount IS NULL OR d.amount<=0 OR d.amount>99999999
                        OR (p_body->>'amount')::numeric<>round((p_body->>'amount')::numeric,2) OR coalesce(d.route,'') NOT IN ('medicaid','municipal_escrow')
                        OR coalesce(length(d.bank_reference),0) NOT BETWEEN 1 AND 200 OR length(d.note)>1000
                    THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old FROM public.billing_deposit x WHERE x.agency_id=a AND x.id=d.id;
                    IF FOUND THEN
                        IF (old.deposited_on,old.amount,old.route,old.bank_reference,old.note,old.recorded_by)
                            IS DISTINCT FROM (d.deposited_on,d.amount,d.route,d.bank_reference,d.note,d.recorded_by)
                        THEN RAISE EXCEPTION 'deposit_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_billing_deposit_view(a,d.id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM public.billing_deposit x WHERE x.agency_id=a AND x.bank_reference=d.bank_reference)
                    THEN RAISE EXCEPTION 'deposit_reference_used' USING ERRCODE='23514'; END IF;
                    d.created_at:=clock_timestamp();
                    INSERT INTO public.billing_deposit VALUES (d.*);
                    INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                    VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'billing','billing_deposit','billing_deposit',
                        d.id,d.created_at,encode(sha256(convert_to(to_jsonb(d)::text,'UTF8')),'hex'),p_actor,d.created_at);
                    RETURN public.eisc_billing_deposit_view(a,d.id);
                END IF;

                v_request:=p_body->>'id';
                IF coalesce(v_request,'') !~ '^[0-9a-f]{32}$' OR jsonb_typeof(p_body->'evidenceIds')<>'array'
                    OR jsonb_array_length(p_body->'evidenceIds') NOT BETWEEN 1 AND 50
                    OR EXISTS (SELECT 1 FROM jsonb_array_elements(p_body->'evidenceIds') x WHERE jsonb_typeof(x)<>'string')
                THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023'; END IF;
                SELECT array_agg(DISTINCT x ORDER BY x) INTO v_ids FROM jsonb_array_elements_text(p_body->'evidenceIds') x;
                IF cardinality(v_ids)<>jsonb_array_length(p_body->'evidenceIds') THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023'; END IF;
                SELECT * INTO d FROM public.billing_deposit x WHERE x.agency_id=a AND x.id=p_body->>'depositId' FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid deposit' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the deposit. The same ID with other remittances is refused.
                IF EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request) THEN
                    IF (SELECT array_agg(x.evidence_id ORDER BY x.evidence_id) FROM public.billing_deposit_match x
                            WHERE x.agency_id=a AND x.request_id=v_request) IS DISTINCT FROM v_ids
                        OR EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.request_id=v_request
                            AND (x.deposit_id<>d.id OR x.recorded_by<>p_actor))
                    THEN RAISE EXCEPTION 'deposit_match_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_deposit_view(a,d.id);
                END IF;

                SELECT coalesce(sum(x.amount),0) INTO v_total FROM public.billing_deposit_match x
                    WHERE x.agency_id=a AND x.deposit_id=d.id;
                IF v_total=d.amount THEN RAISE EXCEPTION 'deposit_matched' USING ERRCODE='23514'; END IF;
                v_at:=clock_timestamp();
                FOR r IN SELECT i AS id,m.* FROM unnest(v_ids) i LEFT JOIN public.eisc_billing_remittances(a) m ON m.evidence_id=i LOOP
                    IF r.evidence_id IS NULL OR NOT EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a
                        AND s.case_id=r.case_id AND s.agency_user_id=p_actor AND s.role='biller' AND s.scope='billing'
                        AND s."start"<=clock_timestamp() AND (s."end" IS NULL OR s."end">clock_timestamp()))
                    THEN RAISE EXCEPTION 'Billing assignment required' USING ERRCODE='42501'; END IF;
                    IF r.route IS DISTINCT FROM d.route THEN RAISE EXCEPTION 'deposit_route_differs' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.billing_deposit_match x WHERE x.agency_id=a AND x.evidence_id=r.evidence_id)
                    THEN RAISE EXCEPTION 'deposit_remittance_matched' USING ERRCODE='23514'; END IF;
                    INSERT INTO public.billing_deposit_match VALUES (a,r.evidence_id,v_request,d.id,r.case_id,r.line_id,
                        r.amount,p_actor,v_at);
                END LOOP;
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'billing','billing_deposit_match','billing_deposit',
                    d.id,v_at,encode(sha256(convert_to(jsonb_build_object('request',v_request,'evidence',v_ids)::text,'UTF8')),'hex'),
                    p_actor,v_at);
                RETURN public.eisc_billing_deposit_view(a,d.id);
            END $$;

            -- Called by the billing service, which has set the agency: the deposits that hold the line's remittances.
            CREATE FUNCTION eisc_billing_line_deposits(p_line text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.revenue_line l WHERE l.agency_id=a AND l.id=p_line)
                THEN RAISE EXCEPTION 'Billing line required' USING ERRCODE='42501'; END IF;
                RETURN coalesce((SELECT jsonb_agg(jsonb_build_object('evidenceId',x.evidence_id,'amount',x.amount,
                        'depositId',d.id,'bankReference',d.bank_reference,'depositedOn',d.deposited_on,
                        'status',public.eisc_billing_deposit_view(a,d.id)->>'status') ORDER BY x.created_at,x.evidence_id)
                    FROM public.billing_deposit_match x JOIN public.billing_deposit d ON d.agency_id=x.agency_id AND d.id=x.deposit_id
                    WHERE x.agency_id=a AND x.line_id=p_line),'[]'::jsonb);
            END $$;

            -- A reviewer export holds the deposits that hold the remittances of the case.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'billing_deposit_match',x.evidence_id,to_jsonb(x)||jsonb_build_object('deposit',to_jsonb(d))
                    FROM public.billing_deposit_match x JOIN public.billing_deposit d ON d.agency_id=x.agency_id AND d.id=x.deposit_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_billing_remittances(text),eisc_billing_deposit_view(text,text),
                eisc_billing_deposit_list(text),eisc_billing_deposit_record(text,jsonb),eisc_billing_line_deposits(text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
