using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Release checks and the filing clock (design page 13). The single eligibility approval no longer stands for the
// credentials of the person who did the work: a supervisor records four separate checks (credentials, the order,
// the signatures on the counted notes and complete notes), each with its source, and a line is released only when
// all four passed. The filing limit of a service day comes from an approved policy value, such as day 90 after the
// service. After it, a line is held unless the biller records relief: the documentation, the notice to the fiscal
// agent and its written acknowledgment. Relief gives a new limit after the acknowledgment. The original limit stays.
[DbContext(typeof(EiscDbContext))]
[Migration("20270123100000_ReleaseChecks")]
public sealed class ReleaseChecks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE revenue_evidence
                DROP CONSTRAINT revenue_evidence_kind_check,
                ADD CONSTRAINT revenue_evidence_kind_check CHECK (kind IN (
                    'interval','allocation','duplicate_resolution','eligibility','submission',
                    'payment','correction','opening_balance','reversal','adjustment','release_check'));

            -- A release check is a decision about one line, like eligibility.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_billing_review_record(text,text,text,text,text,jsonb,text,text)'::regprocedure);
                v_part text:='''submission'',''payment'',''correction'',''reversal'',''adjustment'')';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The billing review has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'''submission'',''payment'',''correction'',''reversal'',''adjustment'',''release_check'')');
            END $$;

            -- The filing limit can be proposed and approved like the other values.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb)'::regprocedure);
                v_part text:='NOT IN (''assignment_check'',';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The policy proposal has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'NOT IN (''claim_filing_limit'',''assignment_check'',');
            END $$;

            CREATE TABLE billing_filing_relief(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                line_id text NOT NULL,
                documentation text NOT NULL CHECK (length(documentation) BETWEEN 1 AND 500 AND documentation=btrim(documentation)),
                notice_sent_on date NOT NULL,
                acknowledged_on date NOT NULL CHECK (acknowledged_on>=notice_sent_on),
                acknowledgment text NOT NULL CHECK (length(acknowledgment) BETWEEN 1 AND 200 AND acknowledgment=btrim(acknowledgment)),
                note text CHECK (length(note)<=1000),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,line_id),
                FOREIGN KEY(agency_id,line_id) REFERENCES revenue_line(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            ALTER TABLE billing_filing_relief ENABLE ROW LEVEL SECURITY;
            ALTER TABLE billing_filing_relief FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON billing_filing_relief USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON billing_filing_relief
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON billing_filing_relief
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON billing_filing_relief FROM PUBLIC;

            -- The limit of a service day under the approved value. No row when there is not exactly one value.
            CREATE FUNCTION eisc_claim_filing_limit(p_agency text,p_day date,
                OUT day_limit date,OUT relief_days integer,OUT policy_id text,OUT policy_version integer)
            RETURNS SETOF record LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH value AS (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r WHERE r.agency_id=p_agency
                    AND r.activity='claim_filing_limit'
                    AND p_day BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity') ORDER BY r.id,r.version DESC)
                SELECT p_day+(v.rule_json->>'calendar_days')::integer,(v.rule_json->>'relief_days')::integer,v.id,v.version
                FROM value v WHERE (SELECT count(*) FROM value)=1;
            $$;

            -- The filing clock of a line: its limit, any relief, the limit in force and what holds the line today.
            CREATE FUNCTION eisc_billing_filing_clock(p_agency text,p_line text)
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
                FROM public.revenue_line l
                CROSS JOIN LATERAL (SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date AS today
                    FROM public.agency g WHERE g.id=p_agency) t
                LEFT JOIN LATERAL public.eisc_claim_filing_limit(p_agency,l.service_date) f ON true
                LEFT JOIN public.billing_filing_relief x ON x.agency_id=l.agency_id AND x.line_id=l.id
                CROSS JOIN LATERAL (SELECT CASE WHEN x.id IS NULL THEN f.day_limit
                    ELSE greatest(f.day_limit,x.acknowledged_on+f.relief_days) END AS due) k
                WHERE l.agency_id=p_agency AND l.id=p_line;
            $$;

            -- Called by the billing service, which has set the agency.
            CREATE FUNCTION eisc_billing_line_filing(p_line text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true); v jsonb;
            BEGIN
                v:=public.eisc_billing_filing_clock(a,p_line);
                IF v IS NULL THEN RAISE EXCEPTION 'Billing line required' USING ERRCODE='42501'; END IF;
                RETURN v;
            END $$;

            -- The biller records relief for one line that is not submitted yet.
            CREATE FUNCTION eisc_billing_filing_relief_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); r public.billing_filing_relief%ROWTYPE;
                old public.billing_filing_relief%ROWTYPE; l public.revenue_line%ROWTYPE; today date; v_state text;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor
                    AND u.disabled_at IS NULL AND 'biller'=ANY(u.roles))
                THEN RAISE EXCEPTION 'Current biller required' USING ERRCODE='42501'; END IF;
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k NOT IN ('id','lineId','documentation','noticeSentOn','acknowledgedOn','acknowledgment','note'))
                THEN RAISE EXCEPTION 'Invalid filing relief' USING ERRCODE='22023'; END IF;
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO today FROM public.agency g WHERE g.id=a;
                BEGIN
                    r.agency_id:=a; r.id:=p_body->>'id'; r.line_id:=p_body->>'lineId';
                    r.documentation:=btrim(p_body->>'documentation'); r.acknowledgment:=btrim(p_body->>'acknowledgment');
                    r.notice_sent_on:=(p_body->>'noticeSentOn')::date; r.acknowledged_on:=(p_body->>'acknowledgedOn')::date;
                    r.note:=nullif(btrim(p_body->>'note'),''); r.recorded_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid filing relief' USING ERRCODE='22023';
                END;
                IF coalesce(r.id,'') !~ '^[0-9a-f]{32}$' OR r.line_id IS NULL
                    OR coalesce(length(r.documentation),0) NOT BETWEEN 1 AND 500
                    OR coalesce(length(r.acknowledgment),0) NOT BETWEEN 1 AND 200 OR length(r.note)>1000
                    OR r.notice_sent_on IS NULL OR r.acknowledged_on IS NULL OR r.acknowledged_on<r.notice_sent_on
                    OR r.acknowledged_on>today
                THEN RAISE EXCEPTION 'Invalid filing relief' USING ERRCODE='22023'; END IF;

                SELECT * INTO l FROM public.revenue_line x WHERE x.agency_id=a AND x.id=r.line_id FOR SHARE;
                IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=l.case_id
                    AND x.agency_user_id=p_actor AND x.role='biller' AND x.scope='billing'
                    AND x."start"<=clock_timestamp() AND (x."end" IS NULL OR x."end">clock_timestamp()))
                THEN RAISE EXCEPTION 'Billing assignment required' USING ERRCODE='42501'; END IF;
                r.case_id:=l.case_id;
                IF r.notice_sent_on<l.service_date THEN RAISE EXCEPTION 'Invalid filing relief' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the clock. The same ID with other content is refused.
                SELECT * INTO old FROM public.billing_filing_relief x WHERE x.agency_id=a AND x.id=r.id;
                IF FOUND THEN
                    IF (old.line_id,old.documentation,old.notice_sent_on,old.acknowledged_on,old.acknowledgment,old.note,old.recorded_by)
                        IS DISTINCT FROM (r.line_id,r.documentation,r.notice_sent_on,r.acknowledged_on,r.acknowledgment,r.note,r.recorded_by)
                    THEN RAISE EXCEPTION 'filing_relief_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_filing_clock(a,r.line_id);
                END IF;

                SELECT x.state INTO v_state FROM public.revenue_revision x WHERE x.agency_id=a AND x.line_id=l.id
                    ORDER BY x.revision DESC LIMIT 1;
                IF v_state NOT IN ('Calculated','Held','Validated','Released')
                THEN RAISE EXCEPTION 'filing_relief_submitted' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.eisc_claim_filing_limit(a,l.service_date))
                THEN RAISE EXCEPTION 'filing_limit_unknown' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.billing_filing_relief x WHERE x.agency_id=a AND x.line_id=l.id)
                THEN RAISE EXCEPTION 'filing_relief_recorded' USING ERRCODE='23514'; END IF;

                r.created_at:=clock_timestamp();
                INSERT INTO public.billing_filing_relief VALUES (r.*);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'billing','billing_filing_relief','revenue_line',
                    l.id,r.created_at,encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex'),p_actor,r.created_at);
                RETURN public.eisc_billing_filing_clock(a,l.id);
            END $$;

            -- A reviewer export holds the relief recorded for the lines of the case.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'billing_filing_relief',x.id,to_jsonb(x) FROM public.billing_filing_relief x
                    WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_claim_filing_limit(text,date),eisc_billing_filing_clock(text,text),
                eisc_billing_line_filing(text),eisc_billing_filing_relief_record(text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
