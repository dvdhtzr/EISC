using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an assigned supervisor record the evidence that billing relies on, and
// lets an administrator assign billers and billing reviewers to a case.
[DbContext(typeof(EiscDbContext))]
[Migration("20261229200000_BillingReconciliation")]
public sealed class BillingReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Evidence names either a stored document or the source that the
            -- supervisor checked. Existing records all name a document.
            ALTER TABLE revenue_evidence
                ALTER COLUMN source_blob_id DROP NOT NULL,
                ADD COLUMN source_reference text NULL,
                ADD COLUMN review_note text NULL,
                ADD COLUMN request_hash text NULL,
                ADD CONSTRAINT revenue_evidence_source_check CHECK (
                    source_blob_id IS NOT NULL
                    OR (length(btrim(source_reference)) BETWEEN 1 AND 200
                        AND source_reference IS NOT NULL
                        AND request_hash IS NOT NULL AND request_hash ~ '^[0-9a-f]{64}$')),
                DROP CONSTRAINT revenue_evidence_kind_check,
                ADD CONSTRAINT revenue_evidence_kind_check CHECK (kind IN (
                    'interval','allocation','duplicate_resolution','eligibility','submission',
                    'payment','correction','opening_balance','reversal','adjustment'));

            ALTER TABLE revenue_revision
                DROP CONSTRAINT revenue_revision_state_check,
                ADD CONSTRAINT revenue_revision_state_check CHECK (state IN (
                    'Calculated','Held','Validated','Released','Submitted','RemittanceRecorded',
                    'Reconciled','ReconciliationReview','CorrectionReview','Closed'));

            -- The runtime still cannot insert evidence. It names a supervisor that it
            -- authenticated, and this function checks that account, its role, its case
            -- assignment and its independence before it writes anything.
            CREATE FUNCTION eisc_billing_review_record(p_actor text,p_case text,p_service text,p_id text,
                p_hash text,p_entries jsonb,p_reference text,p_note text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_person text; v_now timestamptz;
                v_kind text; v_event text; v_line text; v_id text; v_index integer:=0; entry jsonb; e public.event%ROWTYPE;
            BEGIN
                SELECT person_id INTO v_person FROM public.user_account WHERE agency_id=a AND id=p_actor
                    AND disabled_at IS NULL AND 'supervisor'=ANY(roles) AND argon2_hash IS NOT NULL
                    AND totp_secret IS NOT NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                v_now:=clock_timestamp();
                IF NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=p_case
                        AND x.agency_user_id=p_actor AND x.role='supervisor' AND x.scope='billing_review'
                        AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                    OR NOT EXISTS (SELECT 1 FROM public.service v WHERE v.agency_id=a AND v.case_id=p_case
                        AND v.id=p_service AND v.discipline='service_coordination')
                THEN RAISE EXCEPTION 'Billing review assignment required' USING ERRCODE='42501'; END IF;
                IF p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$' OR p_hash IS NULL OR p_hash !~ '^[0-9a-f]{64}$'
                    OR p_reference IS NULL OR length(btrim(p_reference)) NOT BETWEEN 1 AND 200
                    OR length(p_note)>4000
                THEN RAISE EXCEPTION 'Invalid billing decision' USING ERRCODE='22023'; END IF;

                -- An exact retry changes nothing.
                IF EXISTS (SELECT 1 FROM public.revenue_evidence WHERE agency_id=a AND id=p_id||'-1') THEN
                    IF EXISTS (SELECT 1 FROM public.revenue_evidence WHERE agency_id=a AND id=p_id||'-1'
                        AND (request_hash IS DISTINCT FROM p_hash OR created_by<>p_actor OR case_id<>p_case))
                    THEN RAISE EXCEPTION 'Conflicting billing decision' USING ERRCODE='23505'; END IF;
                ELSE
                    IF p_entries IS NULL OR jsonb_typeof(p_entries)<>'array'
                        OR jsonb_array_length(p_entries) NOT BETWEEN 1 AND 2
                    THEN RAISE EXCEPTION 'Invalid billing decision' USING ERRCODE='22023'; END IF;
                    FOR entry IN SELECT value FROM jsonb_array_elements(p_entries) LOOP
                        v_index:=v_index+1; v_id:=p_id||'-'||v_index;
                        v_kind:=entry->>'kind'; v_event:=entry->>'eventId'; v_line:=entry->>'lineId';
                        IF v_kind IS NULL OR v_kind NOT IN ('interval','allocation','duplicate_resolution','eligibility',
                                'submission','payment','correction','reversal','adjustment')
                            OR (v_kind IN ('interval','allocation','duplicate_resolution'))<>(v_line IS NULL)
                            OR (v_kind IN ('interval','allocation','duplicate_resolution','correction'))<>(v_event IS NOT NULL)
                            OR (entry->'payload'->>'lineId') IS DISTINCT FROM v_line
                        THEN RAISE EXCEPTION 'Invalid billing decision' USING ERRCODE='22023'; END IF;
                        IF v_event IS NOT NULL THEN
                            SELECT * INTO e FROM public.event x WHERE x.agency_id=a AND x.case_id=p_case AND x.id=v_event
                                AND NOT EXISTS (SELECT 1 FROM public.event n WHERE n.agency_id=a AND n.case_id=p_case
                                    AND n.prev_event_id=x.id);
                            IF NOT FOUND THEN RAISE EXCEPTION 'Current activity required' USING ERRCODE='23514'; END IF;
                            IF EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=e.author_id
                                AND u.person_id=v_person)
                            THEN RAISE EXCEPTION 'Independent reviewer required' USING ERRCODE='42501'; END IF;
                            IF v_kind='interval' AND ((entry->'payload'->>'start')::timestamptz IS DISTINCT FROM e.start_ts
                                OR (entry->'payload'->>'end')::timestamptz IS DISTINCT FROM e.end_ts
                                OR e.start_ts>=e.end_ts OR e.end_ts>v_now)
                            THEN RAISE EXCEPTION 'Exact recorded interval required' USING ERRCODE='23514'; END IF;
                        END IF;
                        IF v_line IS NOT NULL THEN
                            IF NOT EXISTS (SELECT 1 FROM public.revenue_line l WHERE l.agency_id=a AND l.case_id=p_case
                                AND l.service_id=p_service AND l.id=v_line)
                            THEN RAISE EXCEPTION 'Exact billing line required' USING ERRCODE='42501'; END IF;
                            IF EXISTS (SELECT 1 FROM public.revenue_revision r JOIN public.user_account u
                                ON u.agency_id=r.agency_id AND u.id=r.created_by
                                WHERE r.agency_id=a AND r.line_id=v_line AND u.person_id=v_person)
                            THEN RAISE EXCEPTION 'Independent reviewer required' USING ERRCODE='42501'; END IF;
                        END IF;
                        INSERT INTO public.revenue_evidence(agency_id,id,case_id,service_id,event_id,source_blob_id,kind,
                            payload,source_reference,review_note,request_hash,effective_at,created_at,created_by)
                        VALUES(a,v_id,p_case,p_service,v_event,NULL,v_kind,entry->'payload',btrim(p_reference),p_note,p_hash,
                            coalesce((entry->>'effectiveAt')::timestamptz,v_now),v_now,p_actor);
                        INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",
                            request_hash,created_by,created_at)
                        VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'audit','billing_evidence_'||v_kind,
                            CASE WHEN v_line IS NULL THEN 'case' ELSE 'revenue_line' END,coalesce(v_line,p_case),v_now,
                            p_hash,p_actor,v_now);
                    END LOOP;
                END IF;
                RETURN (SELECT jsonb_build_object('caseId',p_case,'reviewerId',p_actor,'recordedAt',min(created_at),
                        'evidence',jsonb_agg(jsonb_build_object('id',id,'kind',kind) ORDER BY id))
                    FROM public.revenue_evidence WHERE agency_id=a AND id IN (p_id||'-1',p_id||'-2'));
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_billing_review_record(text,text,text,text,text,jsonb,text,text) FROM PUBLIC;

            CREATE OR REPLACE FUNCTION public.eisc_case_access_view(p_agency text, p_case text, p_now timestamp with time zone)
             RETURNS jsonb
             LANGUAGE sql
             STABLE
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
                SELECT jsonb_build_object('caseId',c.id,'status',c.status,'coordinatorId',c.assigned_coordinator_id,
                    'assignments',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',a.id,'accountId',a.agency_user_id,
                            'scope',a.scope,'startedAt',a."start",'endsAt',a."end",'approverId',a.approver_id)
                            ORDER BY a.scope,a."start",a.id),'[]'::jsonb)
                        FROM public.assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                          AND (a.role,a.scope) IN (('coordinator','transition'),('coordinator','staffing'),
                              ('supervisor','documents_review'),('supervisor','coordination_assignment'),
                              ('supervisor','billing_review'),('biller','billing'))
                          AND a."start"<=p_now AND (a."end" IS NULL OR a."end">p_now)),
                    'reviewers',(SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u
                        JOIN public.user_account owner ON owner.agency_id=u.agency_id AND owner.id=c.assigned_coordinator_id
                        WHERE u.agency_id=c.agency_id AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.person_id<>owner.person_id
                          AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=c.agency_id
                            AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role='coordinator'
                            AND (x."end" IS NULL OR x."end">p_now))),
                    'billers',(SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u
                        JOIN public.user_account owner ON owner.agency_id=u.agency_id AND owner.id=c.assigned_coordinator_id
                        WHERE u.agency_id=c.agency_id AND u.disabled_at IS NULL AND 'biller'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.person_id<>owner.person_id))
                FROM public."case" c WHERE c.agency_id=p_agency AND c.id=p_case;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_case_access_grant(p_actor text, p_case text, p_id text, p_scope text, p_account text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; v_role text;
                c public."case"%ROWTYPE; retained public.assignment%ROWTYPE; assignment_key text;
            BEGIN
                v_role:=CASE WHEN p_scope IN ('transition','staffing') THEN 'coordinator'
                    WHEN p_scope IN ('documents_review','coordination_assignment','billing_review') THEN 'supervisor'
                    WHEN p_scope='billing' THEN 'biller' END;
                IF v_role IS NULL OR p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Unsupported case assignment' USING ERRCODE='22023'; END IF;
                assignment_key:='access-'||p_id;
                SELECT * INTO c FROM public."case" WHERE agency_id=a AND id=p_case FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.user_account WHERE agency_id=a
                    AND id IN (p_actor,p_account,c.assigned_coordinator_id) FOR SHARE;
                PERFORM 1 FROM public.assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                v_now:=clock_timestamp();

                -- An exact retry changes nothing, even after the assignment was ended.
                SELECT * INTO retained FROM public.assignment WHERE agency_id=a AND id=assignment_key;
                IF FOUND THEN
                    IF ROW(retained.case_id,retained.agency_user_id,retained.scope,retained.approver_id)
                        IS DISTINCT FROM ROW(p_case,p_account,p_scope,p_actor)
                    THEN RAISE EXCEPTION 'Conflicting case assignment request' USING ERRCODE='23505'; END IF;
                    RETURN public.eisc_case_access_view(a,p_case,v_now);
                END IF;

                IF c.status<>'open' THEN RAISE EXCEPTION 'Open case required' USING ERRCODE='23514'; END IF;
                -- Nobody approves their own access, and a coordinator cannot choose their own reviewer.
                IF EXISTS (SELECT 1 FROM public.user_account issuer JOIN public.user_account other
                    ON other.agency_id=issuer.agency_id AND other.person_id=issuer.person_id
                    WHERE issuer.agency_id=a AND issuer.id=p_actor AND other.id IN (p_account,c.assigned_coordinator_id))
                THEN RAISE EXCEPTION 'Independent administrator required' USING ERRCODE='42501'; END IF;
                IF v_role='supervisor' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'reviewers' ? p_account,false)
                    OR v_role='biller' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'billers' ? p_account,false)
                    OR v_role='coordinator' AND NOT EXISTS (SELECT 1 FROM public.user_account u
                        JOIN public.assignment e ON e.agency_id=u.agency_id AND e.agency_user_id=u.id AND e.case_id=p_case
                            AND e.role='coordinator' AND e.scope='events' AND e."start"<=v_now
                            AND (e."end" IS NULL OR e."end">v_now)
                        WHERE u.agency_id=a AND u.id=p_account AND u.id=c.assigned_coordinator_id
                          AND u.disabled_at IS NULL AND 'coordinator'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                THEN RAISE EXCEPTION 'Eligible account required' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=p_case
                    AND x.agency_user_id=p_account AND x.role=v_role AND x.scope=p_scope
                    AND (x."end" IS NULL OR x."end">v_now))
                THEN RAISE EXCEPTION 'Assignment already current' USING ERRCODE='23505'; END IF;

                INSERT INTO public.assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES(a,assignment_key,p_case,p_account,v_role,p_scope,v_now,p_actor,p_actor,v_now);
                PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_granted',assignment_key,
                    jsonb_build_object('case',p_case,'account',p_account,'role',v_role,'scope',p_scope));
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_case_access_end(p_actor text, p_case text, p_assignment text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SECURITY DEFINER
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; x public.assignment%ROWTYPE;
            BEGIN
                SELECT * INTO x FROM public.assignment WHERE agency_id=a AND case_id=p_case AND id=p_assignment
                    AND (role,scope) IN (('coordinator','transition'),('coordinator','staffing'),
                        ('supervisor','documents_review'),('supervisor','coordination_assignment'),
                              ('supervisor','billing_review'),('biller','billing')) FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case assignment unavailable' USING ERRCODE='42501'; END IF;
                v_now:=clock_timestamp();
                IF x."start">v_now THEN RAISE EXCEPTION 'Current assignment required' USING ERRCODE='23514'; END IF;
                IF x."end" IS NULL OR x."end">v_now THEN
                    UPDATE public.assignment SET "end"=v_now WHERE agency_id=a AND id=x.id;
                    PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_ended',x.id,
                        jsonb_build_object('case',p_case,'account',x.agency_user_id,'role',x.role,'scope',x.scope));
                END IF;
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $function$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Billing review history must be retained.");
}
