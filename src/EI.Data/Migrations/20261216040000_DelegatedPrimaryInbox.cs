using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261216040000_DelegatedPrimaryInbox")]
public sealed class DelegatedPrimaryInbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_delegated_primary_inbox(p_case text,p_actor text,p_after text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=eisc_delegated_work_runtime_agency(); now_at timestamptz;
                cursor_row coordinator_delegated_work%ROWTYPE; result jsonb;
            BEGIN
                PERFORM 1 FROM "case" WHERE agency_id=a AND id=p_case FOR SHARE;
                PERFORM 1 FROM user_account WHERE agency_id=a AND id=p_actor FOR SHARE;
                PERFORM 1 FROM assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                now_at:=clock_timestamp();
                IF NOT EXISTS(SELECT 1 FROM "case" c JOIN user_account u
                        ON u.agency_id=c.agency_id AND u.id=c.assigned_coordinator_id
                    WHERE c.agency_id=a AND c.id=p_case AND c.status='open'
                    AND c.assigned_coordinator_id=p_actor AND u.disabled_at IS NULL
                    AND 'coordinator'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                    AND EXISTS(SELECT 1 FROM assignment s WHERE s.agency_id=a AND s.case_id=p_case
                      AND s.agency_user_id=p_actor AND s.role='coordinator' AND s.scope='events'
                      AND s.created_at<=now_at AND s."start"<=now_at AND (s."end" IS NULL OR s."end">now_at)))
                THEN RAISE EXCEPTION 'Current primary event scope required' USING ERRCODE='42501'; END IF;
                IF p_after IS NOT NULL THEN
                    SELECT * INTO cursor_row FROM coordinator_delegated_work d
                    WHERE d.agency_id=a AND d.case_id=p_case AND d.id=p_after;
                    IF NOT FOUND OR NOT eisc_authorize_delegated_handoff(cursor_row,p_actor,now_at)
                    THEN RAISE EXCEPTION 'Current authorized cursor required' USING ERRCODE='42501'; END IF;
                END IF;
                WITH candidates AS (
                    SELECT d.id,d.created_at,d.occurred_at,d.task_id,d.result_json->>'activity' AS activity,
                        coalesce(h.decision,'awaiting_primary_review') AS status
                    FROM coordinator_delegated_work d
                    LEFT JOIN coordinator_delegated_work_handoff h ON h.agency_id=d.agency_id AND h.report_id=d.id
                    WHERE d.agency_id=a AND d.case_id=p_case
                      AND eisc_authorize_delegated_handoff(d,p_actor,now_at)
                      AND (p_after IS NULL OR (d.created_at,d.id)<(cursor_row.created_at,cursor_row.id))
                    ORDER BY d.created_at DESC,d.id DESC LIMIT 51
                ), page AS (
                    SELECT * FROM candidates ORDER BY created_at DESC,id DESC LIMIT 50
                )
                SELECT jsonb_build_object('caseId',p_case,'reports',coalesce((
                    SELECT jsonb_agg(jsonb_build_object('reportId',id,'taskId',task_id,
                        'activity',activity,'occurredAt',occurred_at,'status',status)
                        ORDER BY created_at DESC,id DESC) FROM page),'[]'::jsonb),
                    'nextCursor',CASE WHEN (SELECT count(*) FROM candidates)>50
                        THEN (SELECT id FROM page ORDER BY created_at,id LIMIT 1) ELSE NULL END)
                INTO result;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_actor,'coordination','delegated_primary_inbox_read',
                    'case',p_case,now_at,encode(sha256(convert_to(result::text,'UTF8')),'hex'),p_actor,now_at);
                RETURN result;
            END $$;
            REVOKE ALL ON FUNCTION eisc_delegated_primary_inbox(text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Primary inbox audit history must be retained.");
}
