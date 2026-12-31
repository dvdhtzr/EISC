using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Reads what a coordinator checks before a call, each fact with its proof: verified by a supervisor, only
// reported, or in need of a new look. It stores nothing and never decides that a task can close.
[DbContext(typeof(EiscDbContext))]
[Migration("20270108100000_CallFacts")]
public sealed class CallFacts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- A supervisor took back the document that a record was approved with.
            CREATE FUNCTION eisc_call_fact_rejected(p_agency text,p_case text,p_blob text) RETURNS boolean
            LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT coalesce(bool_and(l.decision='rejected'),false) FROM public.case_document_upload d
                JOIN public.eisc_document_latest(p_agency,p_case) l ON l.upload_id=d.id
                WHERE d.agency_id=p_agency AND d.case_id=p_case AND d.blob_id=p_blob;
            $$;

            CREATE FUNCTION eisc_call_facts(p_actor text,p_case text) RETURNS jsonb
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET "TimeZone"='UTC' AS $$
                WITH RECURSIVE me AS (
                    SELECT x.*,'plans'=ANY(x.scopes) AS plans,'staffing'=ANY(x.scopes) AS staffing,'consents'=ANY(x.scopes) AS consents
                    FROM (SELECT c.agency_id,c.id,g.iana_tz AS tz,u.person_id,
                            ARRAY(SELECT a.scope FROM public.assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                                AND a.agency_user_id=u.id AND a.role='coordinator' AND a."start"<=clock_timestamp()
                                AND (a."end" IS NULL OR a."end">clock_timestamp())) AS scopes
                        FROM public."case" c JOIN public.agency g ON g.id=c.agency_id
                        JOIN public.user_account u ON u.agency_id=c.agency_id AND u.id=c.assigned_coordinator_id
                        WHERE c.agency_id=public.eisc_delegated_work_runtime_agency() AND c.id=p_case AND u.id=p_actor) x
                    WHERE 'events'=ANY(x.scopes)
                ), replaced AS (
                    SELECT e.prev_event_id AS id FROM me JOIN public.event e ON e.agency_id=me.agency_id AND e.case_id=me.id
                    WHERE e.prev_event_id IS NOT NULL
                ), plan_fact(value) AS (
                    (SELECT jsonb_build_object('signedOn',(p.signed_at AT TIME ZONE me.tz)::date,'effectiveFrom',p.effective_from,
                        'effectiveTo',p.effective_to,'waiting',false,'proof',jsonb_build_object(
                            'status',CASE WHEN r.by IS NULL THEN 'reported'
                                WHEN public.eisc_call_fact_rejected(p.agency_id,p.case_id,p.document_blob_id) THEN 'review' ELSE 'verified' END,
                            'by',coalesce(r.by,p.created_by),'at',coalesce(r.at,p.created_at)))
                    FROM me JOIN public.plan p ON p.agency_id=me.agency_id AND p.case_id=me.id
                    LEFT JOIN LATERAL (
                        SELECT v.reviewed_by,v.created_at FROM public.plan_entry_review v WHERE v.agency_id=p.agency_id AND v.case_id=p.case_id
                            AND v.decision='approved' AND v.plan_id=p.id AND v.plan_version=p.version
                        UNION ALL SELECT v.reviewer_id,v.created_at FROM public.case_document_evidence v WHERE v.agency_id=p.agency_id
                            AND v.case_id=p.case_id AND v.kind='plan' AND v.record_id=p.id AND v.version=p.version
                        ORDER BY 2 DESC LIMIT 1) r(by,at) ON true
                    WHERE me.plans ORDER BY p.signed_at DESC,p.version DESC,p.id LIMIT 1)
                    UNION ALL
                    (SELECT jsonb_build_object('signedOn',n.signed_on,'effectiveFrom',n.effective_from,'effectiveTo',n.effective_to,'waiting',true,
                        'proof',jsonb_build_object('status','reported','by',n.entered_by,'at',n.created_at))
                    FROM me JOIN public.plan_entry n ON n.agency_id=me.agency_id AND n.case_id=me.id
                    WHERE me.plans AND NOT EXISTS (SELECT 1 FROM public.plan p WHERE p.agency_id=me.agency_id AND p.case_id=me.id)
                        AND NOT EXISTS (SELECT 1 FROM public.plan_entry_review r WHERE r.agency_id=n.agency_id AND r.entry_id=n.id)
                    ORDER BY n.created_at DESC LIMIT 1)
                ), start_fact AS (
                    -- Only an independent supervisor's record of the visit verifies a start. Everything else is a report.
                    SELECT s.id,s.discipline,(x.happened AT TIME ZONE me.tz)::date AS started_on,x.status,x.by,x.at
                    FROM me JOIN public.service s ON s.agency_id=me.agency_id AND s.case_id=me.id AND s.discipline<>'service_coordination'
                    LEFT JOIN LATERAL (
                        (SELECT 1 AS place,v.bt_effective_at AS happened,CASE WHEN v.id IN (SELECT id FROM replaced) OR b.superseded_at IS NOT NULL
                                OR reviewer.person_id=me.person_id OR public.eisc_call_fact_rejected(e.agency_id,e.case_id,e.blob_id)
                                THEN 'review' ELSE 'verified' END AS status,e.reviewer_id AS by,e.created_at AS at
                        FROM public.case_stage_evidence e JOIN public.event v ON v.agency_id=e.agency_id AND v.case_id=e.case_id AND v.id=e.event_id
                        JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                        JOIN public.user_account reviewer ON reviewer.agency_id=e.agency_id AND reviewer.id=e.reviewer_id
                        WHERE e.agency_id=s.agency_id AND e.case_id=s.case_id AND e.kind='verified_first_visit' AND e.service_id=s.id
                        ORDER BY e.created_at DESC,e.id DESC LIMIT 1)
                        UNION ALL
                        (SELECT 2,s.first_visit_on::timestamp AT TIME ZONE me.tz,CASE WHEN v.id IN (SELECT id FROM replaced) THEN 'review' ELSE 'reported' END,
                            coalesce(v.author_id,s.created_by),coalesce(v.st_known_at,s.created_at)
                        FROM (SELECT 1) one LEFT JOIN public.event v ON v.agency_id=s.agency_id AND v.case_id=s.case_id AND v.id=s.first_visit_evidence_event_id
                        WHERE s.first_visit_on IS NOT NULL)
                        UNION ALL
                        (SELECT 3,(r.result_json->'Report'->>'ReportedAt')::timestamptz,
                            CASE WHEN v.id IN (SELECT id FROM replaced) THEN 'review' ELSE 'reported' END,v.author_id,r.created_at
                        FROM public.staffing_delivery_report r JOIN public.event v ON v.agency_id=r.agency_id AND v.case_id=r.case_id AND v.id=r.evidence_event_id
                        WHERE r.agency_id=s.agency_id AND r.case_id=s.case_id AND r.service_id=s.id AND r.operation='reported_start'
                        ORDER BY r.version DESC LIMIT 1)
                        ORDER BY place LIMIT 1) x ON true
                    WHERE me.staffing
                ), month AS (
                    SELECT m.version,m.result_json AS result,m.created_at,
                        CASE WHEN m.evidence_event_id IN (SELECT id FROM replaced) THEN 'review' ELSE 'reported' END AS status
                    FROM me JOIN public.monthly_monitoring m ON m.agency_id=me.agency_id AND m.case_id=me.id WHERE me.staffing
                ), last_month AS (SELECT * FROM month ORDER BY version DESC LIMIT 1),
                concern_fact(value) AS (
                    SELECT jsonb_build_object('text',m.result->'Report'->>'NewConcern',
                        'openedOn',((m.result->'Report'->>'ReportedAt')::timestamptz AT TIME ZONE me.tz)::date,
                        'isOpen',o.mine>0,'otherOpen',o.every-o.mine,
                        'proof',jsonb_build_object('status',m.status,'by',m.result->>'OwnerId','at',m.created_at))
                    FROM me JOIN month m ON m.result->'Report'->>'NewConcern' IS NOT NULL
                    CROSS JOIN LATERAL (SELECT count(*) AS every,count(*) FILTER (WHERE (c.value->>'OpenedVersion')::integer=m.version) AS mine
                        FROM last_month l,jsonb_array_elements(l.result->'OpenConcerns') c) o
                    ORDER BY m.version DESC LIMIT 1
                ), commitment AS (
                    SELECT t.id,t.status,t.due_at,e.id AS event_id,e.author_id,e.bt_effective_at,e.st_known_at,f.value AS fact
                    FROM me JOIN public.task t ON t.agency_id=me.agency_id AND t.case_id=me.id AND t.deadline_basis LIKE 'event\_commitment:%'
                    JOIN public.event e ON e.agency_id=t.agency_id AND e.case_id=t.case_id AND e.id=split_part(t.deadline_basis,':',2)
                    JOIN LATERAL jsonb_array_elements(e.confirmed_facts) f ON 'event_commitment:'||e.id||':'||(f.value->>'id')=t.deadline_basis
                ), version(event_id,id) AS (
                    SELECT event_id,event_id FROM commitment
                    UNION SELECT v.event_id,e.id FROM version v JOIN me ON true
                    JOIN public.event e ON e.agency_id=me.agency_id AND e.case_id=me.id AND e.prev_event_id=v.id
                ), promise_fact(value) AS (
                    SELECT jsonb_build_object('text',x.text,'promisedOn',(x.promised AT TIME ZONE me.tz)::date,'dueOn',x.due,'isOpen',x.is_open,
                        'proof',jsonb_build_object('status',x.status,'by',x.by,'at',x.at))
                    FROM me JOIN (
                        -- A correction must still state the same promise, as when its task is closed.
                        SELECT c.fact->>'text' AS text,c.bt_effective_at AS promised,(c.due_at AT TIME ZONE me.tz)::date AS due,c.status<>'closed' AS is_open,
                            CASE WHEN EXISTS (SELECT 1 FROM version v JOIN public.event e ON e.agency_id=me.agency_id AND e.id=v.id
                                WHERE v.event_id=c.event_id AND v.id NOT IN (SELECT id FROM replaced)
                                  AND NOT e.confirmed_facts @> jsonb_build_array(c.fact)) THEN 'review' ELSE 'reported' END AS status,
                            c.author_id AS by,c.st_known_at AS at
                        FROM commitment c JOIN me ON true
                        UNION ALL SELECT m.result->'Report'->>'NextContactBasis',(m.result->'Report'->>'ReportedAt')::timestamptz,
                            (m.result->'Report'->>'NextContactOn')::date,true,m.status,m.result->>'OwnerId',m.created_at
                        FROM last_month m) x ON true
                    ORDER BY x.promised DESC,x.at DESC,x.text LIMIT 1
                ), consent_row AS (
                    SELECT k.service_id,k.purpose,CASE WHEN k.revoked_at IS NULL THEN 'given' ELSE 'withdrawn' END AS answer,
                        (coalesce(k.revoked_at,k.signed_at) AT TIME ZONE me.tz)::date AS answered_on,k.recipients,k.fields,k.channel,
                        CASE WHEN k.revoked_at IS NOT NULL THEN 'reported'
                            WHEN v.reviewer_id IS NOT NULL AND NOT public.eisc_call_fact_rejected(k.agency_id,k.case_id,k.evidence_blob_id)
                                AND public.eisc_consent_authority_status(k.case_id,k.id,k.version,p_actor,'coordinator')='authority_current'
                            THEN 'verified' ELSE 'review' END AS status,
                        coalesce(v.reviewer_id,k.created_by) AS by,coalesce(v.created_at,k.created_at) AS at
                    FROM me JOIN (SELECT DISTINCT ON (q.agency_id,q.id) q.* FROM public.consent q WHERE q.case_id=p_case
                        ORDER BY q.agency_id,q.id,q.version DESC) k ON k.agency_id=me.agency_id
                    LEFT JOIN LATERAL (SELECT e.reviewer_id,e.created_at FROM public.case_document_evidence e WHERE e.agency_id=k.agency_id
                        AND e.case_id=k.case_id AND e.kind='consent' AND e.record_id=k.id AND e.version=k.version
                        ORDER BY e.created_at DESC LIMIT 1) v ON true
                    WHERE me.consents
                    UNION ALL SELECT e.service_id,e.purpose,'refused',e.answered_on,NULL,NULL,NULL,'reported',e.entered_by,e.created_at
                    FROM me JOIN public.consent_entry e ON e.agency_id=me.agency_id AND e.case_id=me.id AND e.answer='refused' WHERE me.consents
                ), consent_fact AS (
                    -- A given consent stands until it is withdrawn. Without one, the last answer limits the call.
                    SELECT x.*,s.discipline FROM (SELECT r.*,
                            bool_or(r.answer='given') OVER (PARTITION BY r.service_id,r.purpose) AS any_given,
                            row_number() OVER (PARTITION BY r.service_id,r.purpose ORDER BY r.at DESC) AS place FROM consent_row r) x
                    JOIN me ON true JOIN public.service s ON s.agency_id=me.agency_id AND s.id=x.service_id
                    WHERE x.answer='given' OR (NOT x.any_given AND x.place=1)
                )
                SELECT jsonb_build_object('today',(clock_timestamp() AT TIME ZONE me.tz)::date,
                    'access',jsonb_build_object('plans',me.plans,'staffing',me.staffing,'consents',me.consents),
                    'plan',(SELECT value FROM plan_fact LIMIT 1),
                    'starts',(SELECT coalesce(jsonb_agg(jsonb_build_object('serviceId',f.id,'discipline',f.discipline,'startedOn',f.started_on,
                            'proof',CASE WHEN f.status IS NOT NULL THEN jsonb_build_object('status',f.status,'by',f.by,'at',f.at) END)
                            ORDER BY f.discipline,f.id),'[]'::jsonb) FROM start_fact f),
                    'concern',(SELECT value FROM concern_fact),
                    'requests',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',q.id,'label',q.label,'recipient',q.recipient,'requestedOn',q.requested_on,
                            'state',q.state,'proof',jsonb_build_object('status','reported','by',coalesce(l.recorded_by,q.requested_by),
                                'at',coalesce(l.created_at,q.created_at))) ORDER BY q.requested_on,q.id),'[]'::jsonb)
                        FROM (SELECT d.*,public.eisc_document_request_status(d) AS state FROM public.document_request d
                            WHERE d.agency_id=me.agency_id AND d.case_id=me.id) q
                        LEFT JOIN LATERAL (SELECT s.recorded_by,s.created_at FROM public.document_request_step s
                            WHERE s.agency_id=q.agency_id AND s.request_id=q.id ORDER BY s.created_at DESC LIMIT 1) l ON true
                        WHERE q.state IN ('requested','sent','returned')),
                    'consents',(SELECT coalesce(jsonb_agg(jsonb_build_object('serviceId',f.service_id,'discipline',f.discipline,'purpose',f.purpose,
                            'answer',f.answer,'answeredOn',f.answered_on,'recipients',f.recipients,'fields',f.fields,'channel',f.channel,
                            'proof',jsonb_build_object('status',f.status,'by',f.by,'at',f.at))
                            ORDER BY f.answer='given',f.discipline,f.purpose,f.at DESC),'[]'::jsonb) FROM consent_fact f),
                    'promise',(SELECT value FROM promise_fact))
                FROM me;
            $$;
            REVOKE ALL ON FUNCTION eisc_call_fact_rejected(text,text,text),eisc_call_facts(text,text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
