using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The notice to the parent before the school district (CPSE) is notified, and any written objection. The district
// may be notified only once 30 full calendar days have passed since the latest notice, and never after a written
// objection. The objection blocks the notification only (guide case T07).
[DbContext(typeof(EiscDbContext))]
[Migration("20270118100000_TransitionNotice")]
public sealed class TransitionNotice : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE transition_notice(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                given_on date NOT NULL,
                method text NOT NULL CHECK (method IN ('in_person','mail','email')),
                note text CHECK (note IS NULL OR length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE transition_objection(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                received_on date NOT NULL,
                signed_by text NOT NULL CHECK (length(signed_by) BETWEEN 2 AND 200),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['transition_notice','transition_objection'] LOOP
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

            -- Why the district cannot be notified on this day, or NULL when it can. The day of the notice does not
            -- count: a notice given on March 1 allows notification from April 1.
            CREATE FUNCTION eisc_transition_gate_on(p_agency text,p_case text,p_today date)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE
                    WHEN EXISTS (SELECT 1 FROM public.transition_objection o WHERE o.agency_id=p_agency AND o.case_id=p_case)
                        THEN 'written_objection'
                    WHEN n.given IS NULL THEN 'transition_notice_required'
                    WHEN p_today<n.given+31 THEN 'objection_period_running' END
                FROM (SELECT max(x.given_on) AS given FROM public.transition_notice x WHERE x.agency_id=p_agency AND x.case_id=p_case) n;
            $$;

            -- The same answer for the case being worked on, for the application.
            CREATE FUNCTION eisc_transition_notification_gate(p_case text)
            RETURNS text LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true); v_today date;
            BEGIN
                SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date INTO v_today
                FROM public."case" c JOIN public.agency g ON g.id=c.agency_id WHERE c.agency_id=a AND c.id=p_case;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case required' USING ERRCODE='42501'; END IF;
                RETURN public.eisc_transition_gate_on(a,p_case,v_today);
            END $$;

            -- Every path that records the notification is checked here, whoever records it.
            CREATE FUNCTION eisc_guard_transition_notification()
            RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_today date; v_gate text;
            BEGIN
                IF NEW.operation<>'record_cpse_notification' THEN RETURN NEW; END IF;
                SELECT (NEW.created_at AT TIME ZONE g.iana_tz)::date INTO v_today FROM public.agency g WHERE g.id=NEW.agency_id;
                v_gate:=public.eisc_transition_gate_on(NEW.agency_id,NEW.case_id,v_today);
                IF v_gate IS NOT NULL THEN RAISE EXCEPTION 'Notification refused: %',v_gate USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END $$;

            CREATE TRIGGER transition_notification_guard BEFORE INSERT ON case_completion_action
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_transition_notification();

            -- The coordinator of the case with the transition assignment writes; a supervisor who may review the
            -- case's documents reads.
            CREATE FUNCTION eisc_transition_access(p_agency text,p_actor text,p_case text,
                OUT writes boolean,OUT is_open boolean,OUT today date,OUT referral date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp(); v_coordinator boolean;
            BEGIN
                SELECT c.status='open',(v_now AT TIME ZONE g.iana_tz)::date,c.referral_date,c.assigned_coordinator_id=p_actor
                    INTO is_open,today,referral,v_coordinator
                FROM public."case" c JOIN public.agency g ON g.id=c.agency_id
                JOIN public.user_account u ON u.agency_id=c.agency_id AND u.id=p_actor AND u.disabled_at IS NULL
                    AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                WHERE c.agency_id=p_agency AND c.id=p_case;
                writes:=coalesce(v_coordinator,false) AND EXISTS (SELECT 1 FROM public.assignment x JOIN public.user_account u
                    ON u.agency_id=x.agency_id AND u.id=x.agency_user_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor AND x.role='coordinator'
                        AND x.role=ANY(u.roles) AND x.scope='transition' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now));
                IF NOT writes AND NOT EXISTS (SELECT 1 FROM public.assignment x JOIN public.user_account u
                    ON u.agency_id=x.agency_id AND u.id=x.agency_user_id
                    WHERE x.agency_id=p_agency AND x.case_id=p_case AND x.agency_user_id=p_actor AND x.role='supervisor'
                        AND x.role=ANY(u.roles) AND x.scope='documents_review' AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                THEN RAISE EXCEPTION 'Current transition access required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_transition_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH me AS (SELECT * FROM public.eisc_transition_access(p_agency,p_actor,p_case)),
                n AS (SELECT max(x.given_on) AS given FROM public.transition_notice x WHERE x.agency_id=p_agency AND x.case_id=p_case),
                done AS (SELECT min(r.created_at) AS at FROM public.case_completion_action r
                    WHERE r.agency_id=p_agency AND r.case_id=p_case AND r.operation='record_cpse_notification')
                SELECT jsonb_build_object('caseId',c.id,'hasAccess',true,'childName',child.display_name,'isOpen',me.is_open,'today',me.today,
                    'records',me.writes AND me.is_open,'referralDate',me.referral,
                    'notification',jsonb_build_object(
                        'status',CASE WHEN done.at IS NOT NULL THEN 'notified'
                            WHEN NOT EXISTS (SELECT 1 FROM public.transition_objection o WHERE o.agency_id=p_agency AND o.case_id=p_case)
                                AND EXISTS (SELECT 1 FROM public.event e WHERE e.agency_id=p_agency AND e.case_id=p_case AND e.kind='written_opt_out')
                                THEN 'written_opt_out'
                            ELSE coalesce(public.eisc_transition_gate_on(p_agency,p_case,me.today),'allowed') END,
                        'allowedFrom',n.given+31,'notifiedAt',done.at),
                    'notices',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'givenOn',x.given_on,'method',x.method,'note',x.note)
                        ORDER BY x.given_on,x.created_at),'[]'::jsonb) FROM public.transition_notice x WHERE x.agency_id=p_agency AND x.case_id=p_case),
                    'objections',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'receivedOn',x.received_on,'signedBy',x.signed_by,'note',x.note)
                        ORDER BY x.received_on,x.created_at),'[]'::jsonb) FROM public.transition_objection x WHERE x.agency_id=p_agency AND x.case_id=p_case))
                FROM public."case" c JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id CROSS JOIN me CROSS JOIN n CROSS JOIN done
                WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_transition_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_transition_access(a,p_actor,p_case);
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_transition_writer(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date,OUT referral date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_writes boolean;
            BEGIN
                SELECT m.writes,m.is_open,m.today,m.referral INTO v_writes,is_open,today,referral FROM public.eisc_transition_access(p_agency,p_actor,p_case) m;
                IF NOT v_writes THEN RAISE EXCEPTION 'Coordinator of the case with the transition assignment required' USING ERRCODE='42501'; END IF;
            END $$;

            -- The notice given to the parent, on a day that has passed.
            CREATE FUNCTION eisc_transition_notice(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_notice%ROWTYPE;
                v_id text:=p_body->>'id'; v_method text:=p_body->>'method'; v_note text:=nullif(btrim(coalesce(p_body->>'note','')),''); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'givenOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid notice' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_method,'') NOT IN ('in_person','mail','email') OR v_on IS NULL
                    OR v_on>me.today OR v_on<me.referral OR (v_note IS NOT NULL AND length(v_note) NOT BETWEEN 3 AND 500)
                THEN RAISE EXCEPTION 'Invalid notice' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_notice x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.given_on,saved.method,saved.note,saved.entered_by) IS DISTINCT FROM (p_case,v_on,v_method,v_note,p_actor)
                    THEN RAISE EXCEPTION 'transition_notice_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_notice(agency_id,id,case_id,given_on,method,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_on,v_method,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_notice','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            -- A written objection to notifying the district, received on a day that has passed.
            CREATE FUNCTION eisc_transition_objection(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; saved public.transition_objection%ROWTYPE;
                v_id text:=p_body->>'id'; v_by text:=btrim(coalesce(p_body->>'signedBy','')); v_note text:=btrim(coalesce(p_body->>'note','')); v_on date;
            BEGIN
                SELECT * INTO me FROM public.eisc_transition_writer(a,p_actor,p_case);
                BEGIN v_on:=(p_body->>'receivedOn')::date;
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid objection' USING ERRCODE='22023'; END;
                IF coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR v_on IS NULL OR v_on>me.today OR v_on<me.referral
                    OR length(v_by) NOT BETWEEN 2 AND 200 OR length(v_note) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid objection' USING ERRCODE='22023'; END IF;
                SELECT * INTO saved FROM public.transition_objection x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (saved.case_id,saved.received_on,saved.signed_by,saved.note,saved.entered_by) IS DISTINCT FROM (p_case,v_on,v_by,v_note,p_actor)
                    THEN RAISE EXCEPTION 'transition_objection_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_transition_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.case_completion_action r WHERE r.agency_id=a AND r.case_id=p_case AND r.operation='record_cpse_notification')
                THEN RAISE EXCEPTION 'transition_already_notified' USING ERRCODE='23514'; END IF;
                INSERT INTO public.transition_objection(agency_id,id,case_id,received_on,signed_by,note,entered_by,created_at)
                VALUES(a,v_id,p_case,v_on,v_by,v_note,p_actor,clock_timestamp()) RETURNING * INTO saved;
                PERFORM public.eisc_document_audit(a,p_actor,'transition_objection','case',p_case,to_jsonb(saved));
                RETURN public.eisc_transition_view(a,p_actor,p_case);
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'transition_notice',x.id,to_jsonb(x) FROM public.transition_notice x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'transition_objection',x.id,to_jsonb(x) FROM public.transition_objection x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND (p.proname LIKE 'eisc\_transition\_%' OR p.proname='eisc_guard_transition_notification') LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
