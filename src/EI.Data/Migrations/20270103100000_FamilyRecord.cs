using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Address, caregivers and language of a family, with their history. Nothing here
// changes the signed plan or gives anybody authority to decide for the child.
[DbContext(typeof(EiscDbContext))]
[Migration("20270103100000_FamilyRecord")]
public sealed class FamilyRecord : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE family_record(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('address','language','caregiver')),
                -- 'child', or for a caregiver the ID of the first entry about this person.
                subject text NOT NULL,
                change text NOT NULL CHECK (change IN ('new','correction','end')),
                -- The entry that a correction puts right. It stays in the history only.
                replaces text,
                valid_from date NOT NULL,
                details jsonb,
                source text NOT NULL CHECK (length(source) BETWEEN 3 AND 200),
                recorded_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                UNIQUE(agency_id,replaces),
                CHECK ((kind='caregiver')=(subject<>'child')),
                CHECK ((change='end')=(details IS NULL)),
                CHECK (change<>'end' OR kind='caregiver'),
                CHECK ((change='correction')=(replaces IS NOT NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,case_id,replaces) REFERENCES family_record(agency_id,case_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX family_record_subject ON family_record(agency_id,case_id,kind,subject);
            ALTER TABLE family_record ENABLE ROW LEVEL SECURITY;
            ALTER TABLE family_record FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON family_record USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON family_record
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON family_record
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON family_record FROM PUBLIC;

            -- The entries that count, without the replaced ones.
            CREATE FUNCTION eisc_family_entries(p_agency text,p_case text)
            RETURNS SETOF public.family_record LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT f.* FROM public.family_record f WHERE f.agency_id=p_agency AND f.case_id=p_case
                    AND NOT EXISTS (SELECT 1 FROM public.family_record n WHERE n.agency_id=f.agency_id AND n.replaces=f.id);
            $$;

            CREATE FUNCTION eisc_family_current(p_agency text,p_case text,p_kind text,p_subject text)
            RETURNS SETOF public.family_record LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT f.* FROM public.eisc_family_entries(p_agency,p_case) f WHERE f.kind=p_kind AND f.subject=p_subject
                ORDER BY f.valid_from DESC,f.created_at DESC,f.id LIMIT 1;
            $$;

            -- The fields that a kind allows, trimmed. Null when something is missing, wrong or unknown.
            CREATE FUNCTION eisc_family_details(p_kind text,p_details jsonb)
            RETURNS jsonb LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
            DECLARE d jsonb; allowed text[]:=CASE p_kind
                WHEN 'address' THEN ARRAY['street','unit','city','state','postalCode'] WHEN 'language' THEN ARRAY['language']
                WHEN 'caregiver' THEN ARRAY['name','relationship','phone','contactNote','language','interpreter'] END;
            BEGIN
                IF allowed IS NULL OR p_details IS NULL OR jsonb_typeof(p_details)<>'object' THEN RETURN NULL; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_each(p_details) f WHERE f.key<>ALL(allowed) OR jsonb_typeof(f.value) NOT IN ('string','null'))
                THEN RETURN NULL; END IF;
                SELECT coalesce(jsonb_object_agg(f.key,btrim(f.value)),'{}') INTO d FROM jsonb_each_text(p_details) f WHERE btrim(f.value)<>'';
                RETURN CASE WHEN CASE p_kind
                    WHEN 'address' THEN length(d->>'street') BETWEEN 3 AND 200 AND length(coalesce(d->>'unit',''))<=50
                        AND length(d->>'city') BETWEEN 2 AND 100 AND d->>'state' ~ '^[A-Z]{2}$' AND d->>'postalCode' ~ '^[0-9]{5}(-[0-9]{4})?$'
                    WHEN 'language' THEN length(d->>'language') BETWEEN 2 AND 100
                    ELSE length(d->>'name') BETWEEN 2 AND 200 AND d->>'relationship' IN ('parent','foster_parent','relative','other')
                        AND coalesce(d->>'phone','0000000') ~ '^[0-9+(). x-]{7,30}$' AND length(coalesce(d->>'contactNote',''))<=200
                        AND length(coalesce(d->>'language',''))<=100 AND d->>'interpreter' IN ('needed','not_needed','unknown') END
                    THEN d END;
            END $$;

            -- Compares the address on the day of the latest signing with the current one. It changes no plan.
            CREATE FUNCTION eisc_family_plan_address(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_build_object('signedOn',p.signed_on,'address',at_signing.details,
                    'status',CASE WHEN at_signing.id IS NULL THEN 'unknown'
                        WHEN lower(at_signing.details::text)=lower(now_at.details::text) THEN 'same' ELSE 'different' END,
                    'homeServices',(SELECT count(*) FROM public.service s WHERE s.agency_id=p_agency AND s.case_id=p_case
                        AND s.plan_id=p.id AND s.plan_version=p.version AND s.location='home'))
                FROM (SELECT x.id,x.version,(x.signed_at AT TIME ZONE g.iana_tz)::date AS signed_on
                    FROM public.plan x JOIN public.agency g ON g.id=x.agency_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case ORDER BY x.signed_at DESC,x.version DESC,x.id LIMIT 1) p
                CROSS JOIN LATERAL public.eisc_family_current(p_agency,p_case,'address','child') now_at
                LEFT JOIN LATERAL (SELECT f.id,f.details FROM public.eisc_family_entries(p_agency,p_case) f
                    WHERE f.kind='address' AND f.valid_from<=p.signed_on
                    ORDER BY f.valid_from DESC,f.created_at DESC,f.id LIMIT 1) at_signing ON true;
            $$;

            -- For the case page of the assigned coordinator. Everybody else gets nothing.
            CREATE FUNCTION eisc_family_plan_status(p_actor text,p_case text)
            RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT public.eisc_family_plan_address(c.agency_id,c.id)->>'status' FROM public."case" c
                WHERE c.agency_id=public.eisc_delegated_work_runtime_agency() AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
            $$;

            CREATE FUNCTION eisc_family_history(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT coalesce(jsonb_agg(jsonb_build_object('id',f.id,'kind',f.kind,'subject',f.subject,'change',f.change,
                    'validFrom',f.valid_from,'details',f.details,'source',f.source,'by',f.recorded_by,'at',f.created_at,
                    'replaced',EXISTS (SELECT 1 FROM public.family_record n WHERE n.agency_id=f.agency_id AND n.replaces=f.id),
                    'current',f.id=(SELECT x.id FROM public.eisc_family_current(p_agency,p_case,f.kind,f.subject) x))
                    ORDER BY f.valid_from DESC,f.created_at DESC,f.id),'[]'::jsonb)
                FROM public.family_record f WHERE f.agency_id=p_agency AND f.case_id=p_case;
            $$;

            CREATE FUNCTION eisc_family_record(p_actor text,p_case text,p_id text,p_kind text,p_subject text,p_change text,p_expects text,
                p_from date,p_source text,p_details text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; r public.family_record%ROWTYPE;
                latest public.family_record%ROWTYPE; v_details jsonb:=public.eisc_family_details(p_kind,p_details::jsonb);
                v_source text:=btrim(p_source); v_subject text;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor)
                THEN RAISE EXCEPTION 'Coordinator of the case required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_kind,'') NOT IN ('address','language','caregiver')
                    OR coalesce(p_change,'') NOT IN ('new','correction','end') OR p_from IS NULL OR p_from>me.today
                    OR coalesce(length(v_source),0) NOT BETWEEN 3 AND 200
                    OR (p_change='end' AND (p_kind<>'caregiver' OR p_details IS NOT NULL)) OR (p_change<>'end' AND v_details IS NULL)
                    OR (p_kind<>'caregiver' AND p_subject IS NOT NULL) OR (p_change<>'new' AND p_expects IS NULL)
                    OR (p_kind='caregiver' AND (p_subject IS NULL)<>(p_expects IS NULL))
                THEN RAISE EXCEPTION 'Invalid family record' USING ERRCODE='22023'; END IF;
                v_subject:=CASE WHEN p_kind='caregiver' THEN coalesce(p_subject,p_id) ELSE 'child' END;
                SELECT * INTO r FROM public.family_record x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.case_id,r.kind,r.subject,r.change,r.valid_from,r.source,r.details,r.recorded_by)
                        IS DISTINCT FROM (p_case,p_kind,v_subject,p_change,p_from,v_source,v_details,p_actor)
                    THEN RAISE EXCEPTION 'family_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_family_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                SELECT * INTO latest FROM public.eisc_family_current(a,p_case,p_kind,v_subject);
                IF p_subject IS NOT NULL AND latest.id IS NULL THEN RAISE EXCEPTION 'Caregiver unavailable' USING ERRCODE='42501'; END IF;
                -- The page showed another entry than the current one.
                IF latest.id IS DISTINCT FROM p_expects THEN RAISE EXCEPTION 'family_changed' USING ERRCODE='23514'; END IF;
                IF latest.change='end' AND p_change<>'new' THEN RAISE EXCEPTION 'The caregiver already ended' USING ERRCODE='22023'; END IF;
                -- A correction must fit after the entry before the replaced one.
                IF p_from<(SELECT max(f.valid_from) FROM public.eisc_family_entries(a,p_case) f WHERE f.kind=p_kind AND f.subject=v_subject
                    AND (p_change<>'correction' OR f.id<>latest.id))
                THEN RAISE EXCEPTION 'family_date_order' USING ERRCODE='23514'; END IF;
                INSERT INTO public.family_record(agency_id,id,case_id,kind,subject,change,replaces,valid_from,details,source,recorded_by,created_at)
                VALUES(a,p_id,p_case,p_kind,v_subject,p_change,CASE WHEN p_change='correction' THEN latest.id END,p_from,v_details,v_source,
                    p_actor,clock_timestamp()) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'family_recorded','family_record',p_id,to_jsonb(r));
                RETURN public.eisc_family_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_family_view(text,text,text)'::regprocedure); v_part text:='''canPropose'',me.is_open AND c.assigned_coordinator_id=p_actor,';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The family view has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,v_part||'''today'',me.today,''canEdit'',me.is_open AND c.assigned_coordinator_id=p_actor,''records'',public.eisc_family_history(p_agency,p_case),''planAddress'',CASE WHEN c.assigned_coordinator_id=p_actor THEN public.eisc_family_plan_address(p_agency,p_case) END,');
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'family_record',x.id,to_jsonb(x) FROM public.family_record x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND p.proname LIKE 'eisc\_family\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
