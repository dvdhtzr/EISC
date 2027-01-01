using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Who may bill (design page 12): the agency's billing entity, its provider agreement, its enrollment for each payer
// route, and each coordinator's enrollment as the person who delivered the service. A login alone gives no right to
// bill. The route of a line comes from the child's insurance on the day of service: Medicaid goes to Medicaid, and
// everything else to municipal escrow, both through the fiscal agent. A line whose day is not covered is held, and
// the hold says who must act. What was submitted keeps the entity, route and people it was submitted with.
[DbContext(typeof(EiscDbContext))]
[Migration("20270122100000_BillingAuthority")]
public sealed class BillingAuthority : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE billing_authority(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                kind text NOT NULL CHECK (kind IN ('entity','agreement','enrollment','rendering','end')),
                name text CHECK (length(name) BETWEEN 2 AND 200),
                provider_number text CHECK (provider_number ~ '^[A-Za-z0-9-]{3,30}$'),
                route text CHECK (route IN ('medicaid','municipal_escrow')),
                account_id text,
                -- An end closes an earlier record on its last day. Nothing else is ever changed.
                ends_id text,
                starts_on date,
                ends_on date,
                reference text NOT NULL CHECK (length(reference) BETWEEN 1 AND 200 AND reference=btrim(reference)),
                basis text NOT NULL CHECK (basis IN ('invented','agency_approved')),
                note text CHECK (length(note)<=1000),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,ends_id),
                CHECK ((kind='entity')=(name IS NOT NULL) AND (kind='entity')=(provider_number IS NOT NULL)),
                CHECK ((kind='enrollment')=(route IS NOT NULL)),
                CHECK ((kind='rendering')=(account_id IS NOT NULL)),
                CHECK ((kind='end')=(ends_id IS NOT NULL) AND (kind='end')=(starts_on IS NULL)),
                CHECK (kind<>'end' OR ends_on IS NOT NULL),
                CHECK (ends_on IS NULL OR starts_on IS NULL OR ends_on>=starts_on),
                FOREIGN KEY(agency_id,ends_id) REFERENCES billing_authority(agency_id,id),
                FOREIGN KEY(agency_id,account_id) REFERENCES user_account(agency_id,id)
            );

            -- The entity, route and people a line was submitted with.
            CREATE TABLE billing_submission_authority(
                agency_id text NOT NULL,
                line_id text NOT NULL,
                revision integer NOT NULL,
                case_id text NOT NULL,
                authority jsonb NOT NULL CHECK (jsonb_typeof(authority)='object'),
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,line_id,revision),
                FOREIGN KEY(agency_id,line_id,revision) REFERENCES revenue_revision(agency_id,line_id,revision),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,created_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['billing_authority','billing_submission_authority'] LOOP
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

            -- The records in force on a day: their own period, shortened by an end.
            CREATE FUNCTION eisc_billing_authority_on(p_agency text,p_day date)
            RETURNS SETOF public.billing_authority LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT r.* FROM public.billing_authority r
                LEFT JOIN public.billing_authority e ON e.agency_id=r.agency_id AND e.ends_id=r.id
                WHERE r.agency_id=p_agency AND r.kind<>'end' AND r.starts_on<=p_day
                  AND (r.ends_on IS NULL OR r.ends_on>=p_day) AND (e.ends_on IS NULL OR e.ends_on>=p_day);
            $$;

            -- Medicaid when a current insurance entry of the child says so, municipal escrow for any other recorded
            -- coverage, and null when nothing about insurance was recorded for that day.
            CREATE FUNCTION eisc_billing_route_on(p_agency text,p_case text,p_day date)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH latest AS (SELECT DISTINCT ON (f.subject) f.change,f.details FROM public.eisc_family_entries(p_agency,p_case) f
                    WHERE f.kind='insurance' AND f.valid_from<=p_day ORDER BY f.subject,f.valid_from DESC,f.created_at DESC,f.id),
                live AS (SELECT details->>'coverage' AS coverage FROM latest WHERE change<>'end')
                SELECT CASE WHEN EXISTS (SELECT 1 FROM live WHERE coverage='medicaid') THEN 'medicaid'
                    WHEN EXISTS (SELECT 1 FROM live) THEN 'municipal_escrow' END;
            $$;

            -- The entity, route and people of a billing day, and what is missing. The people are the authors of the
            -- activities that count, or would count once confirmed.
            CREATE FUNCTION eisc_billing_authority_for(p_agency text,p_case text,p_day date,p_events text[])
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH now AS (SELECT * FROM public.eisc_billing_authority_on(p_agency,p_day)),
                route AS (SELECT public.eisc_billing_route_on(p_agency,p_case,p_day) AS r),
                people AS (SELECT DISTINCT e.author_id AS id FROM public.event e
                    WHERE e.agency_id=p_agency AND e.case_id=p_case AND e.id=ANY(coalesce(p_events,ARRAY[]::text[]))),
                shown AS (SELECT p.id,coalesce(person.display_name,u.username) AS name,
                        EXISTS (SELECT 1 FROM now WHERE now.kind='rendering' AND now.account_id=p.id) AS enrolled
                    FROM people p JOIN public.user_account u ON u.agency_id=p_agency AND u.id=p.id
                    LEFT JOIN public.person person ON person.agency_id=u.agency_id AND person.id=u.person_id)
                SELECT jsonb_build_object(
                    'day',p_day,
                    'route',(SELECT r FROM route),
                    'entity',(SELECT jsonb_build_object('id',n.id,'name',n.name,'providerNumber',n.provider_number,'basis',n.basis)
                        FROM now n WHERE n.kind='entity' ORDER BY n.starts_on DESC,n.id LIMIT 1),
                    'agreement',(SELECT jsonb_build_object('id',n.id,'reference',n.reference,'basis',n.basis)
                        FROM now n WHERE n.kind='agreement' ORDER BY n.starts_on DESC,n.id LIMIT 1),
                    'enrollment',(SELECT jsonb_build_object('id',n.id,'reference',n.reference,'basis',n.basis)
                        FROM now n,route WHERE n.kind='enrollment' AND n.route=route.r ORDER BY n.starts_on DESC,n.id LIMIT 1),
                    'people',coalesce((SELECT jsonb_agg(jsonb_build_object('accountId',id,'name',name,'enrolled',enrolled) ORDER BY id)
                        FROM shown),'[]'::jsonb),
                    'holds',to_jsonb(array_remove(ARRAY[
                        CASE WHEN NOT EXISTS (SELECT 1 FROM now WHERE kind='entity') THEN 'billing_entity_required' END,
                        CASE WHEN NOT EXISTS (SELECT 1 FROM now WHERE kind='agreement') THEN 'billing_agreement_required' END,
                        CASE WHEN (SELECT r FROM route) IS NULL THEN 'payer_route_unknown'
                            WHEN NOT EXISTS (SELECT 1 FROM now,route WHERE now.kind='enrollment' AND now.route=route.r)
                            THEN 'billing_enrollment_required' END,
                        CASE WHEN NOT EXISTS (SELECT 1 FROM shown) OR EXISTS (SELECT 1 FROM shown WHERE NOT enrolled)
                            THEN 'rendering_enrollment_required' END],NULL)));
            $$;

            CREATE FUNCTION eisc_billing_line_authority(p_case text,p_day date,p_events text[])
            RETURNS jsonb LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=p_case)
                THEN RAISE EXCEPTION 'Case required' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_billing_authority_for(a,p_case,p_day,p_events)
                    ||jsonb_build_object('submitted',(SELECT jsonb_agg(jsonb_build_object('lineId',s.line_id,'revision',s.revision,
                        'authority',s.authority,'at',s.created_at) ORDER BY s.created_at)
                        FROM public.billing_submission_authority s WHERE s.agency_id=a AND s.case_id=p_case
                          AND (s.authority->>'day')::date=p_day));
            END $$;

            -- Called by the billing service in the transaction that records a submission.
            CREATE FUNCTION eisc_billing_submission_authority(p_actor text,p_line text,p_revision integer,p_events text[])
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true); l public.revenue_line%ROWTYPE;
            BEGIN
                SELECT * INTO l FROM public.revenue_line x WHERE x.agency_id=a AND x.id=p_line;
                IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM public.revenue_revision r WHERE r.agency_id=a AND r.line_id=p_line
                    AND r.revision=p_revision AND r.operation='submit' AND r.state='Submitted' AND r.created_by=p_actor)
                THEN RAISE EXCEPTION 'Submitted revision required' USING ERRCODE='42501'; END IF;
                INSERT INTO public.billing_submission_authority(agency_id,line_id,revision,case_id,authority,created_by,created_at)
                VALUES(a,p_line,p_revision,l.case_id,public.eisc_billing_authority_for(a,l.case_id,l.service_date,p_events),
                    p_actor,clock_timestamp());
            END $$;

            CREATE FUNCTION eisc_billing_authority_view(p_agency text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object(
                    'today',(SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date FROM public.agency g WHERE g.id=p_agency),
                    'records',coalesce((SELECT jsonb_agg(jsonb_build_object('id',r.id,'kind',r.kind,'name',r.name,
                        'providerNumber',r.provider_number,'route',r.route,'accountId',r.account_id,'endsId',r.ends_id,
                        'startsOn',r.starts_on,'endsOn',r.ends_on,
                        'endedOn',(SELECT e.ends_on FROM public.billing_authority e WHERE e.agency_id=r.agency_id AND e.ends_id=r.id),
                        'reference',r.reference,'basis',r.basis,'note',r.note,'enteredBy',r.entered_by,'createdAt',r.created_at)
                        ORDER BY r.created_at,r.id) FROM public.billing_authority r WHERE r.agency_id=p_agency),'[]'::jsonb),
                    'people',coalesce((SELECT jsonb_agg(jsonb_build_object('accountId',u.id,
                        'name',coalesce(p.display_name,u.username)) ORDER BY u.id)
                        FROM public.user_account u LEFT JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=p_agency AND 'coordinator'=ANY(u.roles)),'[]'::jsonb));
            $$;

            CREATE FUNCTION eisc_billing_authority_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin','supervisor']);
                RETURN public.eisc_billing_authority_view(a);
            END $$;

            CREATE FUNCTION eisc_billing_authority_record(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); r public.billing_authority%ROWTYPE;
                old public.billing_authority%ROWTYPE; target public.billing_authority%ROWTYPE; today date;
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin']);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k
                    WHERE k NOT IN ('id','kind','name','providerNumber','route','accountId','endsId','startsOn','endsOn',
                        'reference','basis','note'))
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO today FROM public.agency g WHERE g.id=a;
                BEGIN
                    r.agency_id:=a; r.id:=p_body->>'id'; r.kind:=p_body->>'kind';
                    r.name:=nullif(btrim(p_body->>'name'),''); r.provider_number:=nullif(btrim(p_body->>'providerNumber'),'');
                    r.route:=p_body->>'route'; r.account_id:=p_body->>'accountId'; r.ends_id:=p_body->>'endsId';
                    r.starts_on:=(p_body->>'startsOn')::date; r.ends_on:=(p_body->>'endsOn')::date;
                    r.reference:=btrim(p_body->>'reference'); r.basis:=p_body->>'basis';
                    r.note:=nullif(btrim(p_body->>'note'),''); r.entered_by:=p_actor;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023';
                END;
                IF coalesce(r.id,'') !~ '^[0-9a-f]{32}$'
                    OR coalesce(r.kind,'') NOT IN ('entity','agreement','enrollment','rendering','end')
                    OR coalesce(length(r.reference),0) NOT BETWEEN 1 AND 200 OR coalesce(r.basis,'') NOT IN ('invented','agency_approved')
                    OR length(r.note)>1000
                    OR (r.kind='entity')<>(r.name IS NOT NULL AND length(r.name) BETWEEN 2 AND 200)
                    OR (r.kind='entity')<>(coalesce(r.provider_number,'') ~ '^[A-Za-z0-9-]{3,30}$')
                    OR (r.kind='enrollment')<>(coalesce(r.route,'') IN ('medicaid','municipal_escrow'))
                    OR (r.kind='rendering')<>(r.account_id IS NOT NULL)
                    OR (r.kind='end')<>(r.ends_id IS NOT NULL) OR (r.kind='end')=(r.starts_on IS NOT NULL)
                    OR (r.kind='end' AND r.ends_on IS NULL)
                    OR r.ends_on<r.starts_on OR r.starts_on<date '2000-01-01' OR r.ends_on>today+3660
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;

                -- A repeated save returns the page. The same ID with other content is refused.
                SELECT * INTO old FROM public.billing_authority x WHERE x.agency_id=a AND x.id=r.id;
                IF FOUND THEN
                    IF (old.kind,old.name,old.provider_number,old.route,old.account_id,old.ends_id,old.starts_on,old.ends_on,
                            old.reference,old.basis,old.note,old.entered_by)
                        IS DISTINCT FROM (r.kind,r.name,r.provider_number,r.route,r.account_id,r.ends_id,r.starts_on,r.ends_on,
                            r.reference,r.basis,r.note,r.entered_by)
                    THEN RAISE EXCEPTION 'billing_authority_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_billing_authority_view(a);
                END IF;

                IF r.kind='rendering' AND NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a
                    AND u.id=r.account_id AND 'coordinator'=ANY(u.roles))
                THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                IF r.kind='end' THEN
                    SELECT * INTO target FROM public.billing_authority x WHERE x.agency_id=a AND x.id=r.ends_id FOR SHARE;
                    IF NOT FOUND OR target.kind='end' THEN RAISE EXCEPTION 'Invalid billing authority' USING ERRCODE='22023'; END IF;
                    IF EXISTS (SELECT 1 FROM public.billing_authority x WHERE x.agency_id=a AND x.ends_id=r.ends_id)
                    THEN RAISE EXCEPTION 'billing_authority_ended' USING ERRCODE='23514'; END IF;
                    IF r.ends_on<target.starts_on OR r.ends_on>=coalesce(target.ends_on,'infinity'::date)
                    THEN RAISE EXCEPTION 'billing_authority_end_outside' USING ERRCODE='23514'; END IF;
                END IF;
                -- One billing entity at a time.
                IF r.kind='entity' AND EXISTS (SELECT 1 FROM public.billing_authority x
                    LEFT JOIN public.billing_authority e ON e.agency_id=x.agency_id AND e.ends_id=x.id
                    WHERE x.agency_id=a AND x.kind='entity'
                      AND daterange(x.starts_on,least(x.ends_on,e.ends_on),'[]') && daterange(r.starts_on,r.ends_on,'[]'))
                THEN RAISE EXCEPTION 'billing_entity_overlaps' USING ERRCODE='23514'; END IF;

                r.created_at:=clock_timestamp();
                INSERT INTO public.billing_authority VALUES (r.*);
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'administration','billing_authority_'||r.kind,'billing_authority',
                    r.id,r.created_at,encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex'),p_actor,r.created_at);
                RETURN public.eisc_billing_authority_view(a);
            END $$;

            -- A reviewer export holds the records in force on any billed day of the case, and what each line was
            -- submitted with.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'billing_authority',x.id,to_jsonb(x) FROM public.billing_authority x WHERE x.agency_id=p_agency
                    AND EXISTS (SELECT 1 FROM public.revenue_line l WHERE l.agency_id=p_agency AND l.case_id=p_case
                        AND (x.kind='end' OR (x.starts_on<=l.service_date AND (x.ends_on IS NULL OR x.ends_on>=l.service_date))))
                UNION ALL SELECT 'billing_submission_authority',x.line_id||'-'||x.revision,to_jsonb(x)
                    FROM public.billing_submission_authority x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_billing_authority_on(text,date),eisc_billing_route_on(text,text,date),
                eisc_billing_authority_for(text,text,date,text[]),eisc_billing_line_authority(text,date,text[]),
                eisc_billing_submission_authority(text,text,integer,text[]),eisc_billing_authority_view(text),
                eisc_billing_authority_list(text),eisc_billing_authority_record(text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
