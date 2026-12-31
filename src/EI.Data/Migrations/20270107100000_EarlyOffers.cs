using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Keeps what a therapist or agency offered before the family plan exists. An offer is a report. Nothing
// turns it into a service, an authorization, a staffing offer or a start.
[DbContext(typeof(EiscDbContext))]
[Migration("20270107100000_EarlyOffers")]
public sealed class EarlyOffers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE early_offer(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                offered_by text NOT NULL CHECK (length(offered_by) BETWEEN 2 AND 200 AND offered_by=btrim(offered_by)),
                discipline text NOT NULL CHECK (discipline IN ('speech','special_instruction','physical_therapy','occupational_therapy')),
                weekly_visits integer NOT NULL CHECK (weekly_visits BETWEEN 1 AND 14),
                minutes integer CHECK (minutes BETWEEN 1 AND 480),
                mode text CHECK (mode IN ('home','community','facility','telehealth')),
                offered_on date NOT NULL,
                source text NOT NULL CHECK (length(source) BETWEEN 3 AND 200 AND source=btrim(source)),
                note text CHECK (length(note) BETWEEN 1 AND 500 AND note=btrim(note)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            -- The offer was taken back, or was entered by mistake.
            CREATE TABLE early_offer_end(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                offer_id text NOT NULL,
                reason text NOT NULL CHECK (reason IN ('withdrawn','mistake')),
                note text NOT NULL CHECK (length(note) BETWEEN 3 AND 500 AND note=btrim(note)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,offer_id),
                FOREIGN KEY(agency_id,case_id,offer_id) REFERENCES early_offer(agency_id,case_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['early_offer','early_offer_end'] LOOP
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

            CREATE FUNCTION eisc_early_offer_view(p_agency text,p_actor text,p_case text,p_allowed boolean)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object(
                    'canOffer',x.can_write AND NOT EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=p_agency AND p.case_id=p_case),
                    'offers',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',o.id,'offeredBy',o.offered_by,'discipline',o.discipline,
                            'weeklyVisits',o.weekly_visits,'minutes',o.minutes,'mode',o.mode,'offeredOn',o.offered_on,'source',o.source,'note',o.note,
                            'enteredBy',o.entered_by,'enteredAt',o.created_at,'canEnd',x.can_write AND n.id IS NULL,
                            'ended',CASE WHEN n.id IS NOT NULL THEN jsonb_build_object('reason',n.reason,'note',n.note,'by',n.entered_by,'at',n.created_at) END)
                            ORDER BY o.created_at DESC,o.id),'[]'::jsonb)
                        FROM public.early_offer o LEFT JOIN public.early_offer_end n ON n.agency_id=o.agency_id AND n.offer_id=o.id
                        WHERE p_allowed AND o.agency_id=p_agency AND o.case_id=p_case))
                FROM public.eisc_document_access(p_agency,p_actor,p_case) me
                CROSS JOIN LATERAL (SELECT p_allowed AND me.is_open AND EXISTS (SELECT 1 FROM public."case" c
                    WHERE c.agency_id=p_agency AND c.id=p_case AND c.assigned_coordinator_id=p_actor) AS can_write) x;
            $$;

            -- The coordinator of the case, with access to plans.
            CREATE FUNCTION eisc_early_offer_writer(p_agency text,p_actor text,p_case text,OUT is_open boolean,OUT today date,OUT referral date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                SELECT m.is_open,m.today INTO is_open,today FROM public.eisc_document_access(p_agency,p_actor,p_case) m;
                SELECT c.referral_date INTO referral FROM public."case" c
                    WHERE c.agency_id=p_agency AND c.id=p_case AND c.assigned_coordinator_id=p_actor;
                IF NOT FOUND OR NOT public.eisc_plan_entry_access(p_agency,p_actor,p_case)
                THEN RAISE EXCEPTION 'Coordinator of the case with access to plans required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_early_offer_add(p_actor text,p_case text,p_id text,p_by text,p_discipline text,p_visits integer,p_minutes integer,
                p_mode text,p_offered date,p_source text,p_note text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; o public.early_offer%ROWTYPE;
                v_by text:=btrim(p_by); v_source text:=btrim(p_source); v_note text:=nullif(btrim(p_note),'');
            BEGIN
                SELECT * INTO me FROM public.eisc_early_offer_writer(a,p_actor,p_case);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(length(v_by),0) NOT BETWEEN 2 AND 200
                    OR coalesce(p_discipline,'') NOT IN ('speech','special_instruction','physical_therapy','occupational_therapy')
                    OR coalesce(p_visits,0) NOT BETWEEN 1 AND 14 OR p_minutes NOT BETWEEN 1 AND 480
                    OR p_mode NOT IN ('home','community','facility','telehealth') OR p_offered IS NULL OR p_offered<me.referral OR p_offered>me.today
                    OR coalesce(length(v_source),0) NOT BETWEEN 3 AND 200 OR length(v_note)>500
                THEN RAISE EXCEPTION 'Invalid offer' USING ERRCODE='22023'; END IF;
                SELECT * INTO o FROM public.early_offer x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (o.case_id,o.offered_by,o.discipline,o.weekly_visits,o.minutes,o.mode,o.offered_on,o.source,o.note,o.entered_by)
                        IS DISTINCT FROM (p_case,v_by,p_discipline,p_visits,p_minutes,p_mode,p_offered,v_source,v_note,p_actor)
                    THEN RAISE EXCEPTION 'offer_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=a AND p.case_id=p_case)
                THEN RAISE EXCEPTION 'offer_plan_exists' USING ERRCODE='23514'; END IF;
                INSERT INTO public.early_offer(agency_id,id,case_id,offered_by,discipline,weekly_visits,minutes,mode,offered_on,source,note,entered_by,created_at)
                VALUES(a,p_id,p_case,v_by,p_discipline,p_visits,p_minutes,p_mode,p_offered,v_source,v_note,p_actor,clock_timestamp()) RETURNING * INTO o;
                PERFORM public.eisc_document_audit(a,p_actor,'early_offer_entered','early_offer',p_id,to_jsonb(o));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            CREATE FUNCTION eisc_early_offer_finish(p_actor text,p_case text,p_offer text,p_id text,p_reason text,p_note text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; n public.early_offer_end%ROWTYPE; v_note text:=btrim(p_note);
            BEGIN
                SELECT * INTO me FROM public.eisc_early_offer_writer(a,p_actor,p_case);
                IF NOT EXISTS (SELECT 1 FROM public.early_offer o WHERE o.agency_id=a AND o.case_id=p_case AND o.id=p_offer)
                THEN RAISE EXCEPTION 'Offer of this case required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_reason,'') NOT IN ('withdrawn','mistake') OR coalesce(length(v_note),0) NOT BETWEEN 3 AND 500
                THEN RAISE EXCEPTION 'Invalid end of an offer' USING ERRCODE='22023'; END IF;
                SELECT * INTO n FROM public.early_offer_end x WHERE x.agency_id=a AND x.id=p_id;
                IF FOUND THEN
                    IF (n.case_id,n.offer_id,n.reason,n.note,n.entered_by) IS DISTINCT FROM (p_case,p_offer,p_reason,v_note,p_actor)
                    THEN RAISE EXCEPTION 'offer_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
                END IF;
                IF NOT me.is_open THEN RAISE EXCEPTION 'document_case_closed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.early_offer_end x WHERE x.agency_id=a AND x.offer_id=p_offer)
                THEN RAISE EXCEPTION 'offer_ended' USING ERRCODE='23514'; END IF;
                INSERT INTO public.early_offer_end(agency_id,id,case_id,offer_id,reason,note,entered_by,created_at)
                VALUES(a,p_id,p_case,p_offer,p_reason,v_note,p_actor,clock_timestamp()) RETURNING * INTO n;
                PERFORM public.eisc_document_audit(a,p_actor,'early_offer_ended','early_offer',p_offer,to_jsonb(n));
                RETURN public.eisc_plan_entry_view(a,p_actor,p_case);
            END $$;

            -- The plan page shows the offers, and the reviewer export holds them.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_plan_entry_view(text,text,text)'::regprocedure);
                v_text text:='public.eisc_authorization_entry_view(p_agency,p_actor,p_case,x.allowed)||'; v_new text;
            BEGIN
                IF length(v_old)-length(replace(v_old,v_text,''))<>length(v_text)
                THEN RAISE EXCEPTION 'The plan view has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_text,v_text||'public.eisc_early_offer_view(p_agency,p_actor,p_case,x.allowed)||');
                v_old:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure);
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'early_offer',x.id,to_jsonb(x) FROM public.early_offer x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'early_offer_end',x.id,to_jsonb(x) FROM public.early_offer_end x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace AND p.proname LIKE 'eisc\_early\_offer\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
