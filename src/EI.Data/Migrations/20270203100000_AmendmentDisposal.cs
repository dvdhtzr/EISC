using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Amendment and destruction requests, and the approval of a disposal (design page 17; 34 CFR 303.410, 303.416;
// 10 NYCRR 69-4.26). The first half of M27 part 3: nothing is removed here.
//
// A parent may ask to amend a record. A supervisor with the case's reviewer export accepts it, with the change that
// was made, or refuses it, with the reason and the day the parent was told of the right to a hearing. A parent may
// also ask for the records to be destroyed. An administrator approves the disposal of a closed case only once every
// retention date has passed and no legal hold is in place: EISC never disposes of records before the retention period,
// even when the parent asks. Carrying out the disposal, by a second person, comes in the second half.
[DbContext(typeof(EiscDbContext))]
[Migration("20270203100000_AmendmentDisposal")]
public sealed class AmendmentDisposal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE amendment_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                received_on date NOT NULL,
                requested_by text NOT NULL CHECK (length(requested_by) BETWEEN 2 AND 200 AND requested_by=btrim(requested_by)),
                record_named text NOT NULL CHECK (length(record_named) BETWEEN 3 AND 300 AND record_named=btrim(record_named)),
                requested_change text NOT NULL CHECK (length(requested_change) BETWEEN 3 AND 1000 AND requested_change=btrim(requested_change)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE amendment_decision(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                request_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('accepted','refused')),
                decided_on date NOT NULL,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 1000 AND reason=btrim(reason)),
                -- Accepted: what was changed, through the usual correction of that record.
                change_made text CHECK (length(change_made) BETWEEN 3 AND 1000 AND change_made=btrim(change_made)),
                -- Refused: the day the parent was told of the right to a hearing.
                hearing_notice_on date,
                decided_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,request_id),
                CHECK ((decision='accepted' AND change_made IS NOT NULL AND hearing_notice_on IS NULL)
                    OR (decision='refused' AND change_made IS NULL AND hearing_notice_on IS NOT NULL)),
                FOREIGN KEY(agency_id,request_id) REFERENCES amendment_request(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,decided_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE destruction_request(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                received_on date NOT NULL,
                requested_by text NOT NULL CHECK (length(requested_by) BETWEEN 2 AND 200 AND requested_by=btrim(requested_by)),
                scope text NOT NULL CHECK (length(scope) BETWEEN 3 AND 500 AND scope=btrim(scope)),
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );

            CREATE TABLE disposal_approval(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                case_id text NOT NULL,
                basis text NOT NULL CHECK (basis IN ('retention_reached','destruction_request')),
                destruction_request_id text,
                reason text NOT NULL CHECK (length(reason) BETWEEN 3 AND 500 AND reason=btrim(reason)),
                -- The retention dates that had passed when it was approved.
                retention jsonb NOT NULL,
                approved_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,case_id),
                CHECK ((basis='destruction_request')=(destruction_request_id IS NOT NULL)),
                FOREIGN KEY(agency_id,destruction_request_id) REFERENCES destruction_request(agency_id,id),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,approved_by) REFERENCES user_account(agency_id,id)
            );

            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['amendment_request','amendment_decision','destruction_request','disposal_approval'] LOOP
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

            -- The retention dates of a case, and whether a disposal may be approved today, with why not.
            CREATE FUNCTION eisc_disposal_gate(p_agency text,p_case text,p_today date,
                OUT blocked_by text,OUT case_keep_until date,OUT billing_keep_until date)
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                WITH t AS (SELECT * FROM public.eisc_retention_terms(p_agency,p_today)),
                k AS (SELECT c.status,(coalesce(public.eisc_case_last_service_day(p_agency,c.id),c.referral_date)
                        +make_interval(years=>t.case_years))::date AS kept,
                    (public.eisc_case_last_billed_day(p_agency,c.id)+make_interval(years=>t.billing_years))::date AS billed
                    FROM public."case" c CROSS JOIN t WHERE c.agency_id=p_agency AND c.id=p_case)
                SELECT CASE WHEN k.status<>'closed' THEN 'case_open'
                        WHEN public.eisc_case_held(p_agency,p_case) THEN 'legal_hold'
                        WHEN p_today<=k.kept OR p_today<=k.billed THEN 'retention_running'
                        WHEN EXISTS (SELECT 1 FROM public.disposal_approval d WHERE d.agency_id=p_agency AND d.case_id=p_case)
                            THEN 'approved' END,k.kept,k.billed
                FROM k;
            $$;

            CREATE FUNCTION eisc_records_requests(p_agency text,p_case text,p_today date)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                SELECT jsonb_build_object(
                    'amendments',coalesce((SELECT jsonb_agg(jsonb_build_object('id',r.id,'receivedOn',r.received_on,'requestedBy',r.requested_by,
                        'recordNamed',r.record_named,'requestedChange',r.requested_change,'enteredBy',r.entered_by,'at',r.created_at,
                        'decision',CASE WHEN d.id IS NOT NULL THEN jsonb_build_object('id',d.id,'decision',d.decision,'decidedOn',d.decided_on,
                            'reason',d.reason,'changeMade',d.change_made,'hearingNoticeOn',d.hearing_notice_on,'decidedBy',d.decided_by,
                            'at',d.created_at) END) ORDER BY r.received_on DESC,r.created_at DESC,r.id)
                        FROM public.amendment_request r LEFT JOIN public.amendment_decision d ON d.agency_id=r.agency_id AND d.request_id=r.id
                        WHERE r.agency_id=p_agency AND r.case_id=p_case),'[]'::jsonb),
                    'destructions',coalesce((SELECT jsonb_agg(jsonb_build_object('id',r.id,'receivedOn',r.received_on,'requestedBy',r.requested_by,
                        'scope',r.scope,'enteredBy',r.entered_by,'at',r.created_at) ORDER BY r.received_on DESC,r.created_at DESC,r.id)
                        FROM public.destruction_request r WHERE r.agency_id=p_agency AND r.case_id=p_case),'[]'::jsonb),
                    'disposal',jsonb_build_object('blockedBy',g.blocked_by,
                        'approval',(SELECT jsonb_build_object('id',d.id,'basis',d.basis,'destructionRequestId',d.destruction_request_id,
                            'reason',d.reason,'approvedBy',d.approved_by,'at',d.created_at)
                            FROM public.disposal_approval d WHERE d.agency_id=p_agency AND d.case_id=p_case)))
                FROM public.eisc_disposal_gate(p_agency,p_case,p_today) g;
            $$;

            -- The records page also lists the requests and the disposal.
            ALTER FUNCTION eisc_records_view(text,text,text) RENAME TO eisc_records_base_view;
            CREATE FUNCTION eisc_records_view(p_agency text,p_actor text,p_case text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT v||public.eisc_records_requests(p_agency,p_case,(v->>'today')::date)
                FROM public.eisc_records_base_view(p_agency,p_actor,p_case) v;
            $$;

            -- A request, or a decision on an amendment. The coordinator or the supervisor records requests; only the
            -- supervisor decides. A closed case still takes them.
            CREATE FUNCTION eisc_records_request(p_actor text,p_case text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_kind text:=p_body->>'kind';
                v_id text:=p_body->>'id'; v_at timestamptz:=clock_timestamp();
                r public.amendment_request%ROWTYPE; old_r public.amendment_request%ROWTYPE;
                d public.amendment_decision%ROWTYPE; old_d public.amendment_decision%ROWTYPE;
                x public.destruction_request%ROWTYPE; old_x public.destruction_request%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_inspection_access(a,p_actor,p_case);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object' OR coalesce(v_kind,'') NOT IN ('amendment','decision','destruction')
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['kind','id']||CASE v_kind
                        WHEN 'amendment' THEN ARRAY['receivedOn','requestedBy','recordNamed','requestedChange']
                        WHEN 'decision' THEN ARRAY['requestId','decision','decidedOn','reason','changeMade','hearingNoticeOn']
                        ELSE ARRAY['receivedOn','requestedBy','scope'] END))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023'; END IF;

                IF v_kind='amendment' THEN
                    BEGIN
                        r:=ROW(a,v_id,p_case,(p_body->>'receivedOn')::date,btrim(p_body->>'requestedBy'),btrim(p_body->>'recordNamed'),
                            btrim(p_body->>'requestedChange'),p_actor,v_at);
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023';
                    END;
                    IF r.received_on IS NULL OR r.received_on>me.today OR coalesce(length(r.requested_by),0) NOT BETWEEN 2 AND 200
                        OR coalesce(length(r.record_named),0) NOT BETWEEN 3 AND 300 OR coalesce(length(r.requested_change),0) NOT BETWEEN 3 AND 1000
                    THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_r FROM public.amendment_request z WHERE z.agency_id=a AND z.id=v_id;
                    IF FOUND THEN
                        IF (to_jsonb(old_r)-'created_at') IS DISTINCT FROM (to_jsonb(r)-'created_at')
                        THEN RAISE EXCEPTION 'records_request_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_records_view(a,p_actor,p_case);
                    END IF;
                    INSERT INTO public.amendment_request VALUES (r.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'amendment_request','case',p_case,to_jsonb(r));
                    RETURN public.eisc_records_view(a,p_actor,p_case);
                END IF;

                IF v_kind='destruction' THEN
                    BEGIN
                        x:=ROW(a,v_id,p_case,(p_body->>'receivedOn')::date,btrim(p_body->>'requestedBy'),btrim(p_body->>'scope'),p_actor,v_at);
                    EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023';
                    END;
                    IF x.received_on IS NULL OR x.received_on>me.today OR coalesce(length(x.requested_by),0) NOT BETWEEN 2 AND 200
                        OR coalesce(length(x.scope),0) NOT BETWEEN 3 AND 500
                    THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023'; END IF;
                    SELECT * INTO old_x FROM public.destruction_request z WHERE z.agency_id=a AND z.id=v_id;
                    IF FOUND THEN
                        IF (to_jsonb(old_x)-'created_at') IS DISTINCT FROM (to_jsonb(x)-'created_at')
                        THEN RAISE EXCEPTION 'records_request_reused' USING ERRCODE='23514'; END IF;
                        RETURN public.eisc_records_view(a,p_actor,p_case);
                    END IF;
                    INSERT INTO public.destruction_request VALUES (x.*);
                    PERFORM public.eisc_document_audit(a,p_actor,'destruction_request','case',p_case,to_jsonb(x));
                    RETURN public.eisc_records_view(a,p_actor,p_case);
                END IF;

                IF me.acting_as<>'supervisor' THEN RAISE EXCEPTION 'Supervisor with the audit export required' USING ERRCODE='42501'; END IF;
                SELECT * INTO old_r FROM public.amendment_request z WHERE z.agency_id=a AND z.case_id=p_case AND z.id=p_body->>'requestId' FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023'; END IF;
                BEGIN
                    d:=ROW(a,v_id,p_case,old_r.id,p_body->>'decision',(p_body->>'decidedOn')::date,btrim(p_body->>'reason'),
                        nullif(btrim(p_body->>'changeMade'),''),(p_body->>'hearingNoticeOn')::date,p_actor,v_at);
                EXCEPTION WHEN data_exception THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023';
                END;
                IF coalesce(d.decision,'') NOT IN ('accepted','refused') OR d.decided_on IS NULL OR d.decided_on>me.today
                    OR d.decided_on<old_r.received_on OR coalesce(length(d.reason),0) NOT BETWEEN 3 AND 1000
                    OR (d.decision='accepted' AND (coalesce(length(d.change_made),0) NOT BETWEEN 3 AND 1000 OR d.hearing_notice_on IS NOT NULL))
                    OR (d.decision='refused' AND (d.change_made IS NOT NULL OR d.hearing_notice_on IS NULL
                        OR d.hearing_notice_on<d.decided_on OR d.hearing_notice_on>me.today))
                THEN RAISE EXCEPTION 'Invalid records request' USING ERRCODE='22023'; END IF;
                SELECT * INTO old_d FROM public.amendment_decision z WHERE z.agency_id=a AND z.id=v_id;
                IF FOUND THEN
                    IF (to_jsonb(old_d)-'created_at') IS DISTINCT FROM (to_jsonb(d)-'created_at')
                    THEN RAISE EXCEPTION 'records_request_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_records_view(a,p_actor,p_case);
                END IF;
                IF EXISTS (SELECT 1 FROM public.amendment_decision z WHERE z.agency_id=a AND z.request_id=old_r.id)
                THEN RAISE EXCEPTION 'amendment_decided' USING ERRCODE='23514'; END IF;
                INSERT INTO public.amendment_decision VALUES (d.*);
                PERFORM public.eisc_document_audit(a,p_actor,'amendment_'||d.decision,'case',p_case,to_jsonb(d));
                RETURN public.eisc_records_view(a,p_actor,p_case);
            END $$;

            -- What an administrator sees: every closed case, its retention dates and what stands in the way, and the
            -- approvals. Case ids and dates only.
            CREATE FUNCTION eisc_disposal_list_view(p_agency text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH t AS (SELECT (clock_timestamp() AT TIME ZONE g.iana_tz)::date AS today FROM public.agency g WHERE g.id=p_agency)
                SELECT jsonb_build_object('today',t.today,'cases',coalesce((SELECT jsonb_agg(jsonb_build_object('caseId',c.id,
                        'blockedBy',g.blocked_by,'caseKeepUntil',g.case_keep_until,'billingKeepUntil',g.billing_keep_until,
                        'destructionRequests',coalesce((SELECT jsonb_agg(jsonb_build_object('id',x.id,'receivedOn',x.received_on)
                            ORDER BY x.received_on,x.id) FROM public.destruction_request x WHERE x.agency_id=p_agency AND x.case_id=c.id),'[]'::jsonb),
                        'approval',(SELECT jsonb_build_object('id',d.id,'basis',d.basis,'reason',d.reason,'approvedBy',d.approved_by,'at',d.created_at)
                            FROM public.disposal_approval d WHERE d.agency_id=p_agency AND d.case_id=c.id))
                        ORDER BY g.blocked_by IS NOT NULL,g.case_keep_until,c.id)
                    FROM public."case" c CROSS JOIN LATERAL public.eisc_disposal_gate(p_agency,c.id,t.today) g
                    WHERE c.agency_id=p_agency AND c.status='closed'),'[]'::jsonb))
                FROM t;
            $$;

            CREATE FUNCTION eisc_disposal_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin']);
                RETURN public.eisc_disposal_list_view(a);
            END $$;

            -- An administrator approves the disposal of a closed case whose retention dates have all passed, with no
            -- legal hold. Once per case.
            CREATE FUNCTION eisc_disposal_approve(p_actor text,p_body jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_today date; g record;
                v_id text:=p_body->>'id'; v_case text:=p_body->>'caseId'; v_basis text:=p_body->>'basis';
                v_request text:=nullif(p_body->>'destructionRequestId',''); v_reason text:=btrim(coalesce(p_body->>'reason',''));
                d public.disposal_approval%ROWTYPE;
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin']);
                IF p_body IS NULL OR jsonb_typeof(p_body)<>'object'
                    OR EXISTS (SELECT 1 FROM jsonb_object_keys(p_body) k WHERE k <> ALL(ARRAY['id','caseId','basis','destructionRequestId','reason']))
                    OR coalesce(v_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(v_basis,'') NOT IN ('retention_reached','destruction_request')
                    OR (v_basis='destruction_request')<>(v_request IS NOT NULL) OR length(v_reason) NOT BETWEEN 3 AND 500
                    OR NOT EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a AND c.id=v_case)
                    OR (v_request IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.destruction_request x
                        WHERE x.agency_id=a AND x.id=v_request AND x.case_id=v_case))
                THEN RAISE EXCEPTION 'Invalid disposal' USING ERRCODE='22023'; END IF;
                SELECT * INTO d FROM public.disposal_approval x WHERE x.agency_id=a AND x.id=v_id;
                IF FOUND THEN
                    IF (d.case_id,d.basis,d.destruction_request_id,d.reason,d.approved_by) IS DISTINCT FROM (v_case,v_basis,v_request,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'disposal_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_disposal_list_view(a);
                END IF;
                PERFORM 1 FROM public."case" c WHERE c.agency_id=a AND c.id=v_case FOR UPDATE;
                SELECT (clock_timestamp() AT TIME ZONE x.iana_tz)::date INTO v_today FROM public.agency x WHERE x.id=a;
                SELECT * INTO g FROM public.eisc_disposal_gate(a,v_case,v_today);
                IF g.blocked_by IS NOT NULL THEN RAISE EXCEPTION 'disposal_%',g.blocked_by USING ERRCODE='23514'; END IF;
                INSERT INTO public.disposal_approval VALUES (a,v_id,v_case,v_basis,v_request,v_reason,
                    jsonb_build_object('today',v_today,'caseKeepUntil',g.case_keep_until,'billingKeepUntil',g.billing_keep_until),
                    p_actor,clock_timestamp()) RETURNING * INTO d;
                PERFORM public.eisc_document_audit(a,p_actor,'disposal_approved','case',v_case,to_jsonb(d));
                RETURN public.eisc_disposal_list_view(a);
            END $$;

            -- The reviewer export holds the requests, decisions and approval of the case.
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT 'amendment_request',x.id,to_jsonb(x) FROM public.amendment_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'amendment_decision',x.id,to_jsonb(x) FROM public.amendment_decision x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'destruction_request',x.id,to_jsonb(x) FROM public.destruction_request x WHERE x.agency_id=p_agency AND x.case_id=p_case
                UNION ALL SELECT 'disposal_approval',x.id,to_jsonb(x) FROM public.disposal_approval x WHERE x.agency_id=p_agency AND x.case_id=p_case;
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            REVOKE ALL ON FUNCTION eisc_disposal_gate(text,text,date),eisc_records_requests(text,text,date),
                eisc_records_base_view(text,text,text),eisc_records_view(text,text,text),eisc_records_request(text,text,jsonb),
                eisc_disposal_list_view(text),eisc_disposal_list(text),eisc_disposal_approve(text,jsonb) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
