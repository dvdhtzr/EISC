using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The check of a new assignment within the approved number of days, and the
// insurance and notices of a family. Neither of them changes billing or consent.
[DbContext(typeof(EiscDbContext))]
[Migration("20270104100000_AssignmentCheck")]
public sealed class AssignmentCheck : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE family_record DROP CONSTRAINT family_record_kind_check,
                DROP CONSTRAINT family_record_check,DROP CONSTRAINT family_record_check2,
                ADD CONSTRAINT family_record_kind_check CHECK (kind IN ('address','language','caregiver','insurance','notice')),
                ADD CONSTRAINT family_record_subject_check CHECK ((kind IN ('caregiver','insurance','notice'))=(subject<>'child')),
                ADD CONSTRAINT family_record_end_check CHECK (change<>'end' OR kind IN ('caregiver','insurance'));

            CREATE OR REPLACE FUNCTION eisc_family_details(p_kind text,p_details jsonb)
            RETURNS jsonb LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
            DECLARE d jsonb; allowed text[]:=CASE p_kind
                WHEN 'address' THEN ARRAY['street','unit','city','state','postalCode'] WHEN 'language' THEN ARRAY['language']
                WHEN 'caregiver' THEN ARRAY['name','relationship','phone','contactNote','language','interpreter']
                WHEN 'insurance' THEN ARRAY['coverage','insurer','memberNumber','holder']
                WHEN 'notice' THEN ARRAY['notice','title','method','recipient'] END;
            BEGIN
                IF allowed IS NULL OR p_details IS NULL OR jsonb_typeof(p_details)<>'object' THEN RETURN NULL; END IF;
                IF EXISTS (SELECT 1 FROM jsonb_each(p_details) f WHERE f.key<>ALL(allowed) OR jsonb_typeof(f.value) NOT IN ('string','null'))
                THEN RETURN NULL; END IF;
                SELECT coalesce(jsonb_object_agg(f.key,btrim(f.value)),'{}') INTO d FROM jsonb_each_text(p_details) f WHERE btrim(f.value)<>'';
                RETURN CASE WHEN CASE p_kind
                    WHEN 'address' THEN length(d->>'street') BETWEEN 3 AND 200 AND length(coalesce(d->>'unit',''))<=50
                        AND length(d->>'city') BETWEEN 2 AND 100 AND d->>'state' ~ '^[A-Z]{2}$' AND d->>'postalCode' ~ '^[0-9]{5}(-[0-9]{4})?$'
                    WHEN 'language' THEN length(d->>'language') BETWEEN 2 AND 100
                    WHEN 'insurance' THEN d->>'coverage' IN ('medicaid','child_health_plus','commercial','none','declined')
                        AND (d->>'coverage'<>'commercial' OR d ? 'insurer')
                        AND (d->>'coverage' NOT IN ('none','declined') OR d-'coverage'='{}'::jsonb)
                        AND length(coalesce(d->>'insurer',''))<=200 AND length(coalesce(d->>'memberNumber',''))<=50
                        AND length(coalesce(d->>'holder',''))<=200
                    WHEN 'notice' THEN d->>'notice' IN ('family_rights','insurance','confidentiality','other')
                        AND (d->>'notice'='other')=(d ? 'title') AND length(coalesce(d->>'title',''))<=200
                        AND d->>'method' IN ('in_person','mail','email','other') AND length(d->>'recipient') BETWEEN 2 AND 200
                    ELSE length(d->>'name') BETWEEN 2 AND 200 AND d->>'relationship' IN ('parent','foster_parent','relative','other')
                        AND coalesce(d->>'phone','0000000') ~ '^[0-9+(). x-]{7,30}$' AND length(coalesce(d->>'contactNote',''))<=200
                        AND length(coalesce(d->>'language',''))<=100 AND d->>'interpreter' IN ('needed','not_needed','unknown') END
                    THEN d END;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_family_record(p_actor text,p_case text,p_id text,p_kind text,p_subject text,p_change text,p_expects text,
                p_from date,p_source text,p_details text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; r public.family_record%ROWTYPE;
                latest public.family_record%ROWTYPE; v_details jsonb:=public.eisc_family_details(p_kind,p_details::jsonb);
                -- A family has several of these, so each has its own ID.
                v_many boolean:=p_kind IN ('caregiver','insurance','notice'); v_source text:=btrim(p_source); v_subject text;
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor)
                THEN RAISE EXCEPTION 'Coordinator of the case required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_kind,'') NOT IN ('address','language','caregiver','insurance','notice')
                    OR coalesce(p_change,'') NOT IN ('new','correction','end') OR p_from IS NULL OR p_from>me.today
                    OR coalesce(length(v_source),0) NOT BETWEEN 3 AND 200
                    OR (p_change='end' AND (p_kind NOT IN ('caregiver','insurance') OR p_details IS NOT NULL)) OR (p_change<>'end' AND v_details IS NULL)
                    OR (NOT v_many AND p_subject IS NOT NULL) OR (p_change<>'new' AND p_expects IS NULL)
                    OR (v_many AND (p_subject IS NULL)<>(p_expects IS NULL))
                    -- A notice was given once. Giving it again is another notice.
                    OR (p_kind='notice' AND p_change='new' AND p_subject IS NOT NULL)
                THEN RAISE EXCEPTION 'Invalid family record' USING ERRCODE='22023'; END IF;
                v_subject:=CASE WHEN v_many THEN coalesce(p_subject,p_id) ELSE 'child' END;
                SELECT * INTO r FROM public.family_record x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.case_id,r.kind,r.subject,r.change,r.valid_from,r.source,r.details,r.recorded_by)
                        IS DISTINCT FROM (p_case,p_kind,v_subject,p_change,p_from,v_source,v_details,p_actor)
                    THEN RAISE EXCEPTION 'family_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_family_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                SELECT * INTO latest FROM public.eisc_family_current(a,p_case,p_kind,v_subject);
                IF p_subject IS NOT NULL AND latest.id IS NULL THEN RAISE EXCEPTION 'Entry unavailable' USING ERRCODE='42501'; END IF;
                -- The page showed another entry than the current one.
                IF latest.id IS DISTINCT FROM p_expects THEN RAISE EXCEPTION 'family_changed' USING ERRCODE='23514'; END IF;
                IF latest.change='end' AND p_change<>'new' THEN RAISE EXCEPTION 'The entry already ended' USING ERRCODE='22023'; END IF;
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

            CREATE TABLE case_assignment_check(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                outcome text NOT NULL CHECK (outcome IN ('confirmed','problem')),
                note text CHECK (length(note) BETWEEN 10 AND 500),
                -- What the coordinator saw, and the deadline that applied.
                facts jsonb NOT NULL,
                due_on date,
                policy_id text,
                policy_version integer,
                checked_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                CHECK (outcome<>'problem' OR note IS NOT NULL),
                CHECK ((due_on IS NULL)=(policy_id IS NULL) AND (due_on IS NULL)=(policy_version IS NULL)),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,policy_id,policy_version) REFERENCES policy_rule(agency_id,id,version),
                FOREIGN KEY(agency_id,checked_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX case_assignment_check_case ON case_assignment_check(agency_id,case_id);
            ALTER TABLE case_assignment_check ENABLE ROW LEVEL SECURITY;
            ALTER TABLE case_assignment_check FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON case_assignment_check USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON case_assignment_check
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON case_assignment_check
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON case_assignment_check FROM PUBLIC;

            -- What a coordinator compares: number, name, birth date, address, caregivers, language and coordinator.
            CREATE FUNCTION eisc_assignment_check_facts(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT jsonb_build_object('eiNumber',nullif(btrim(c.ei_number),''),'childName',child.display_name,'birthDate',child.birth_date,
                    'coordinatorId',c.assigned_coordinator_id,'referralDate',c.referral_date,
                    'address',(SELECT f.details FROM public.eisc_family_current(p_agency,p_case,'address','child') f),
                    'language',(SELECT f.details->>'language' FROM public.eisc_family_current(p_agency,p_case,'language','child') f),
                    'caregivers',(SELECT coalesce(jsonb_agg(f.details ORDER BY f.subject),'[]'::jsonb)
                        FROM (SELECT DISTINCT x.subject FROM public.family_record x
                            WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.kind='caregiver') s
                        CROSS JOIN LATERAL public.eisc_family_current(p_agency,p_case,'caregiver',s.subject) f WHERE f.change<>'end'))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            -- The last day under the approved value for the referral date. No row when there is not exactly one value.
            CREATE FUNCTION eisc_assignment_check_deadline(p_agency text,p_referral date,
                OUT due_on date,OUT policy_id text,OUT policy_version integer)
            RETURNS SETOF record LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH value AS (SELECT DISTINCT ON (r.id) r.* FROM public.policy_rule r WHERE r.agency_id=p_agency AND r.activity='assignment_check'
                    AND p_referral BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity') ORDER BY r.id,r.version DESC)
                SELECT p_referral+(v.rule_json->>'calendar_days')::integer-(v.rule_json->>'anchor_is_day_one')::boolean::integer,v.id,v.version
                FROM value v WHERE (SELECT count(*) FROM value)=1;
            $$;

            CREATE FUNCTION eisc_assignment_check_view(p_agency text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('dueOn',coalesce(last.due_on,d.due_on),'coordinatorId',c.assigned_coordinator_id,
                    'late',late.yes,'status',CASE WHEN last.outcome='confirmed' THEN 'done' WHEN last.outcome='problem' THEN 'problem'
                        WHEN d.due_on IS NULL THEN 'no_deadline' WHEN late.yes THEN 'late' ELSE 'waiting' END,
                    'state',encode(sha256(convert_to(f.facts::text,'UTF8')),'hex'),
                    'missing',(SELECT coalesce(jsonb_agg(m.name ORDER BY m.rank),'[]'::jsonb) FROM (VALUES
                        (1,'eiNumber',f.facts->>'eiNumber' IS NULL),(2,'childName',f.facts->>'childName' IS NULL),
                        (3,'birthDate',f.facts->>'birthDate' IS NULL),(4,'address',f.facts->>'address' IS NULL),
                        (5,'caregiver',f.facts->'caregivers'='[]'::jsonb),(6,'language',f.facts->>'language' IS NULL)) m(rank,name,is_missing)
                        WHERE m.is_missing),
                    'last',CASE WHEN last.id IS NOT NULL THEN jsonb_build_object('outcome',last.outcome,'note',last.note,
                        'by',last.checked_by,'at',last.created_at) END)
                FROM public."case" c JOIN public.agency g ON g.id=c.agency_id
                CROSS JOIN LATERAL (SELECT public.eisc_assignment_check_facts(p_agency,p_case) AS facts) f
                LEFT JOIN LATERAL public.eisc_assignment_check_deadline(p_agency,c.referral_date) d ON true
                LEFT JOIN LATERAL (SELECT k.* FROM public.case_assignment_check k WHERE k.agency_id=p_agency AND k.case_id=p_case
                    ORDER BY k.created_at DESC,k.id LIMIT 1) last ON true
                CROSS JOIN LATERAL (SELECT last.outcome IS DISTINCT FROM 'confirmed'
                    AND coalesce(d.due_on<(clock_timestamp() AT TIME ZONE g.iana_tz)::date,false) AS yes) late
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_assignment_check_record(p_actor text,p_case text,p_id text,p_outcome text,p_state text,p_note text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; r public.case_assignment_check%ROWTYPE;
                v_now jsonb; v_referral date; d record; v_note text:=nullif(btrim(p_note),'');
            BEGIN
                SELECT * INTO me FROM public.eisc_document_access(a,p_actor,p_case);
                SELECT c.referral_date INTO v_referral FROM public."case" c
                    WHERE c.agency_id=a AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND THEN RAISE EXCEPTION 'Coordinator of the case required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_outcome,'') NOT IN ('confirmed','problem')
                    OR length(v_note) NOT BETWEEN 10 AND 500 OR (p_outcome='problem' AND v_note IS NULL)
                THEN RAISE EXCEPTION 'Invalid assignment check' USING ERRCODE='22023'; END IF;
                SELECT * INTO r FROM public.case_assignment_check x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (r.case_id,r.outcome,r.note,r.checked_by) IS DISTINCT FROM (p_case,p_outcome,v_note,p_actor)
                    THEN RAISE EXCEPTION 'assignment_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_family_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                v_now:=public.eisc_assignment_check_view(a,p_case);
                IF v_now->>'status'='done' THEN RAISE EXCEPTION 'assignment_checked' USING ERRCODE='23514'; END IF;
                -- The page showed other facts than the current ones.
                IF v_now->>'state' IS DISTINCT FROM p_state THEN RAISE EXCEPTION 'assignment_facts_changed' USING ERRCODE='23514'; END IF;
                IF p_outcome='confirmed' AND v_now->'missing'<>'[]'::jsonb
                THEN RAISE EXCEPTION 'assignment_incomplete' USING ERRCODE='23514'; END IF;
                SELECT * INTO d FROM public.eisc_assignment_check_deadline(a,v_referral);
                INSERT INTO public.case_assignment_check(agency_id,id,case_id,outcome,note,facts,due_on,policy_id,policy_version,checked_by,created_at)
                VALUES(a,p_id,p_case,p_outcome,v_note,public.eisc_assignment_check_facts(a,p_case),d.due_on,d.policy_id,d.policy_version,
                    p_actor,clock_timestamp()) RETURNING * INTO r;
                PERFORM public.eisc_document_audit(a,p_actor,'assignment_'||p_outcome,'assignment_check',p_id,to_jsonb(r));
                RETURN public.eisc_family_view(a,p_actor,p_case);
            END $$;

            -- For the case page of the assigned coordinator, while there is something to do.
            CREATE FUNCTION eisc_assignment_check_status(p_actor text,p_case text)
            RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT s.status FROM public."case" c
                CROSS JOIN LATERAL (SELECT public.eisc_assignment_check_view(c.agency_id,c.id)->>'status' AS status) s
                WHERE c.agency_id=public.eisc_delegated_work_runtime_agency() AND c.id=p_case AND c.assigned_coordinator_id=p_actor
                    AND c.status='open' AND s.status IN ('waiting','late','problem');
            $$;

            -- Late checks and reported problems. A new case has no supervisor yet, so the one who verified
            -- the referral sees it too, without access to the case.
            CREATE FUNCTION eisc_assignment_check_queue(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_now timestamptz:=clock_timestamp();
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND 'supervisor'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                RETURN (WITH mine AS (
                    SELECT c.id,c.referral_date,x.can_open,public.eisc_assignment_check_view(a,c.id) AS k FROM public."case" c
                    CROSS JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM public.assignment s WHERE s.agency_id=a AND s.case_id=c.id
                        AND s.agency_user_id=p_actor AND s.role='supervisor' AND s.scope='coordination_assignment'
                        AND s."start"<=v_now AND (s."end" IS NULL OR s."end">v_now)) AS can_open) x
                    WHERE c.agency_id=a AND c.status='open' AND (x.can_open OR EXISTS (SELECT 1 FROM public.referral_admission_evidence v
                        WHERE v.agency_id=a AND v.case_id=c.id AND v.reviewer_id=p_actor)))
                SELECT jsonb_build_object(
                    'policyMissing',NOT EXISTS (SELECT 1 FROM public.agency g CROSS JOIN LATERAL
                        public.eisc_assignment_check_deadline(a,(v_now AT TIME ZONE g.iana_tz)::date) WHERE g.id=a),
                    'waiting',(SELECT count(*) FROM mine WHERE k->>'status'='waiting'),
                    'cases',(SELECT coalesce(jsonb_agg(jsonb_build_object('caseId',id,'referralDate',referral_date,'dueOn',k->'dueOn',
                            'late',k->'late','coordinatorId',k->'coordinatorId','note',k->'last'->'note','canOpen',can_open)
                            ORDER BY k->>'dueOn',id),'[]'::jsonb)
                        FROM mine WHERE k->>'status' IN ('late','problem'))));
            END $$;

            -- The new deadline can be proposed and approved like the others.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb)'::regprocedure);
                v_part text:='NOT IN (''initial_contact'',';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The policy proposal has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'NOT IN (''assignment_check'',''initial_contact'',');
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_family_view(text,text,text)'::regprocedure); v_part text:='''today'',me.today,';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The family view has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,v_part||'''assignment'',public.eisc_assignment_check_view(p_agency,p_case),');
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'assignment_check',x.id,to_jsonb(x) FROM public.case_assignment_check x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND p.proname LIKE 'eisc\_assignment\_check%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
