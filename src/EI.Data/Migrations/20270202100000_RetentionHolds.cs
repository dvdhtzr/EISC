using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Retention and legal holds (design page 17, "Records need a lifecycle"; 10 NYCRR 69-4.26). The approved policy value
// "record_retention" gives the years a case record and its billing records are kept after the last service day, and
// who keeps them. Without an approved value, six years apply, the New York minimum. Each case shows the day until which
// its records are kept. A supervisor with the case's reviewer export places and lifts a legal hold, with its reason.
// A held case cannot be disposed of (part 3). Nothing is removed here.
[DbContext(typeof(EiscDbContext))]
[Migration("20270202100000_RetentionHolds")]
public sealed class RetentionHolds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- The retention value can be proposed and approved like the other values. It is a New York State rule.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb)'::regprocedure);
                v_part text:='NOT IN (''evaluation_rate'',';
                v_state text:='WHEN ''state_service_start'' THEN ''NYS''';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part)
                    OR length(v_old)-length(replace(v_old,v_state,''))<>length(v_state)
                THEN RAISE EXCEPTION 'The policy proposal has an unexpected definition'; END IF;
                EXECUTE replace(replace(v_old,v_part,'NOT IN (''record_retention'',''evaluation_rate'','),
                    v_state,v_state||' WHEN ''record_retention'' THEN ''NYS''');
            END $$;

            CREATE TABLE legal_hold(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500 AND reason=btrim(reason)),
                placed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,placed_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE legal_hold_release(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                hold_id text NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500 AND reason=btrim(reason)),
                released_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,hold_id),
                FOREIGN KEY(agency_id,hold_id) REFERENCES legal_hold(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,released_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['legal_hold','legal_hold_release'] LOOP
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

            -- Whether the case has a hold that is not lifted.
            CREATE FUNCTION eisc_case_held(p_agency text,p_case text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM public.legal_hold h WHERE h.agency_id=p_agency AND h.case_id=p_case
                    AND NOT EXISTS (SELECT 1 FROM public.legal_hold_release r WHERE r.agency_id=h.agency_id AND r.hold_id=h.id));
            $$;

            -- The retention terms in force on a day: the one approved value, or six years when there is not exactly one.
            CREATE FUNCTION eisc_retention_terms(p_agency text,p_day date,
                OUT case_years integer,OUT billing_years integer,OUT custodian text,OUT policy_id text,OUT policy_version integer)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH value AS (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r WHERE r.agency_id=p_agency
                    AND r.activity='record_retention'
                    AND p_day BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity') ORDER BY r.id,r.version DESC),
                one AS (SELECT * FROM value WHERE (SELECT count(*) FROM value)=1)
                SELECT coalesce((SELECT (o.rule_json->>'case_record_years')::integer FROM one o),6),
                    coalesce((SELECT (o.rule_json->>'billing_record_years')::integer FROM one o),6),
                    (SELECT o.rule_json->>'custodian' FROM one o),(SELECT o.id FROM one o),(SELECT o.version FROM one o);
            $$;

            -- The last day a service was given on the case: a coordination contact, an evaluation visit that took place,
            -- or a delivered visit that was not withdrawn. Days in the agency's time zone.
            CREATE FUNCTION eisc_case_last_service_day(p_agency text,p_case text)
            RETURNS date LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT max(d) FROM (
                    SELECT (e.start_ts AT TIME ZONE g.iana_tz)::date AS d FROM public.event e JOIN public.agency g ON g.id=e.agency_id
                        WHERE e.agency_id=p_agency AND e.case_id=p_case
                    UNION ALL SELECT (v.starts_at AT TIME ZONE g.iana_tz)::date FROM public.evaluation_visit v
                        JOIN public.agency g ON g.id=v.agency_id
                        JOIN public.evaluation_visit_outcome o ON o.agency_id=v.agency_id AND o.visit_id=v.id AND o.outcome='completed'
                        WHERE v.agency_id=p_agency AND v.case_id=p_case
                    UNION ALL SELECT s.visited_on FROM public.service_visit_delivery s WHERE s.agency_id=p_agency AND s.case_id=p_case
                        AND NOT EXISTS (SELECT 1 FROM public.service_visit_delivery_void x WHERE x.agency_id=s.agency_id AND x.visit_id=s.id)
                ) days;
            $$;

            -- The last service day that was billed: a coordination line or a claim.
            CREATE FUNCTION eisc_case_last_billed_day(p_agency text,p_case text)
            RETURNS date LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT max(d) FROM (
                    SELECT l.service_date AS d FROM public.revenue_line l WHERE l.agency_id=p_agency AND l.case_id=p_case
                    UNION ALL SELECT public.eisc_claim_service_day(p_agency,p_case,'visit',c.id) FROM public.visit_claim c
                        WHERE c.agency_id=p_agency AND c.case_id=p_case
                    UNION ALL SELECT public.eisc_claim_service_day(p_agency,p_case,'evaluation',c.id) FROM public.evaluation_claim c
                        WHERE c.agency_id=p_agency AND c.case_id=p_case
                ) days;
            $$;

            CREATE FUNCTION eisc_records_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_inspection_access(p_agency,p_actor,p_case)),
                t AS (SELECT * FROM public.eisc_retention_terms(p_agency,(SELECT today FROM me))),
                served AS (SELECT public.eisc_case_last_service_day(p_agency,p_case) AS d),
                billed AS (SELECT public.eisc_case_last_billed_day(p_agency,p_case) AS d)
                SELECT jsonb_build_object('caseId',c.id,'childName',child.display_name,'isOpen',c.status='open','today',me.today,
                    'actingAs',me.acting_as,'holds',me.acting_as='supervisor',
                    'held',public.eisc_case_held(p_agency,p_case),
                    'policy',jsonb_build_object('id',t.policy_id,'version',t.policy_version,'custodian',t.custodian),
                    -- The referral starts the record, so a case without any service is kept from its referral date.
                    'retention',jsonb_build_array(
                        jsonb_build_object('recordClass','case_record','years',t.case_years,
                            'from',coalesce(served.d,c.referral_date),'fromReferral',served.d IS NULL,
                            'keepUntil',(coalesce(served.d,c.referral_date)+make_interval(years=>t.case_years))::date),
                        jsonb_build_object('recordClass','billing_record','years',t.billing_years,'from',billed.d,'fromReferral',false,
                            'keepUntil',(billed.d+make_interval(years=>t.billing_years))::date)),
                    'holdHistory',coalesce((SELECT jsonb_agg(jsonb_build_object('id',h.id,'reason',h.reason,'placedBy',h.placed_by,'at',h.created_at,
                        'release',CASE WHEN r.id IS NOT NULL THEN jsonb_build_object('id',r.id,'reason',r.reason,'releasedBy',r.released_by,
                            'at',r.created_at) END) ORDER BY h.created_at DESC,h.id)
                        FROM public.legal_hold h LEFT JOIN public.legal_hold_release r ON r.agency_id=h.agency_id AND r.hold_id=h.id
                        WHERE h.agency_id=p_agency AND h.case_id=p_case),'[]'::jsonb))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                CROSS JOIN me CROSS JOIN t CROSS JOIN served CROSS JOIN billed
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_records_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_inspection_access(a,p_actor,p_case);
                RETURN public.eisc_records_view(a,p_actor,p_case);
            END $$;

            -- A supervisor with the reviewer export of the case places a hold, or lifts one, with its reason.
            CREATE FUNCTION eisc_records_hold(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_kind text:=p_body->>'kind';
                v_id text:=p_body->>'id'; v_reason text:=btrim(coalesce(p_body->>'reason',''));
                h public.legal_hold%ROWTYPE; r public.legal_hold_release%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_inspection_access(a,p_actor,p_case);
                IF me.acting_as<>'supervisor' THEN RAISE EXCEPTION 'Supervisor with the audit export required' USING ERRCODE='42501'; END IF;
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR coalesce(v_kind,'') NOT IN ('place','lift')
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                        WHERE k <> ALL(CASE v_kind WHEN 'place' THEN ARRAY['kind','id','reason'] ELSE ARRAY['kind','id','reason','holdId'] END))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR length(v_reason) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid hold' USING ERRCODE='22023'; END IF;

                IF v_kind='place' THEN
                    SELECT * INTO h FROM public.legal_hold x WHERE x.agency_id=a AND x.id=v_id;
                    IF FOUND THEN
                        IF (h.case_id,h.reason,h.placed_by) IS DISTINCT FROM (p_case,v_reason,p_actor)
                        THEN RAISE EXCEPTION 'legal_hold_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_records_view(a,p_actor,p_case);
                    END IF;
                    IF public.eisc_case_held(a,p_case) THEN RAISE EXCEPTION 'legal_hold_in_place' USING ERRCODE='23514'; END IF;
                    INSERT INTO public.legal_hold VALUES (a,v_id,p_case,v_reason,p_actor,clock_timestamp()) RETURNING * INTO h;
                    PERFORM public.eisc_document_audit(a,p_actor,'legal_hold_placed','case',p_case,to_jsonb(h));
                    RETURN public.eisc_records_view(a,p_actor,p_case);
                END IF;

                SELECT * INTO r FROM public.legal_hold_release x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (r.case_id,r.hold_id,r.reason,r.released_by) IS DISTINCT FROM (p_case,p_body->>'holdId',v_reason,p_actor)
                    THEN RAISE EXCEPTION 'legal_hold_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_records_view(a,p_actor,p_case);
                END IF;
                SELECT * INTO h FROM public.legal_hold x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=p_body->>'holdId' FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid hold' USING ERRCODE='22023'; END IF;
                IF EXISTS (SELECT 1 FROM public.legal_hold_release x WHERE x.agency_id=a AND x.hold_id=h.id)
                THEN RAISE EXCEPTION 'legal_hold_lifted' USING ERRCODE='23514'; END IF;
                INSERT INTO public.legal_hold_release VALUES (a,v_id,p_case,h.id,v_reason,p_actor,clock_timestamp()) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'legal_hold_lifted','case',p_case,to_jsonb(r));
                RETURN public.eisc_records_view(a,p_actor,p_case);
            END $$;

            -- The reviewer export holds the holds of the case and their release.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'legal_hold',x.id,to_jsonb(x) FROM public.legal_hold x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'legal_hold_release',x.id,to_jsonb(x) FROM public.legal_hold_release x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_case_held(text,text),eisc_retention_terms(text,date),eisc_case_last_service_day(text,text),
                eisc_case_last_billed_day(text,text),eisc_records_view(text,text,text),eisc_records_read(text,text),
                eisc_records_hold(text,text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
