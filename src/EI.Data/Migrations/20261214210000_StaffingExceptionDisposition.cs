using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214210000_StaffingExceptionDisposition")]
public sealed class StaffingExceptionDisposition : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE staffing_report_review
                DROP CONSTRAINT staffing_report_review_kind_check;

            ALTER TABLE staffing_report_review
                ADD CONSTRAINT staffing_report_review_kind_check
                CHECK (kind IN (
                    'parent_signature','written_consent',
                    'projected_initiation','later_projection',
                    'device_applicability','delivery',
                    'exception_disposition'));

            CREATE OR REPLACE FUNCTION eisc_staffing_review_target(
                p_case text,p_service text,p_target text,p_kind text)
            RETURNS jsonb
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                v_now timestamptz;
                v_report jsonb;
                v_author text;
                v_target jsonb;
                v_version integer;
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname=session_user
                      AND rolcanlogin AND NOT rolsuper
                      AND NOT rolcreatedb AND NOT rolcreaterole
                      AND NOT rolbypassrls AND NOT rolreplication)
                OR NOT pg_has_role(
                    session_user,'eisc_packet_operator','MEMBER')
                OR pg_has_role(
                    session_user,'eisc_runtime','MEMBER')
                THEN
                    RAISE EXCEPTION 'Independent operator required'
                        USING ERRCODE='42501';
                END IF;

                SELECT * INTO m
                FROM public.mde_packet_principal
                WHERE login_name=session_user AND revoked_at IS NULL;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active operator binding required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM set_config('eisc.agency_id',m.agency_id,true);

                PERFORM pg_advisory_xact_lock(
                    hashtextextended('eisc:history:'||m.agency_id,0));

                PERFORM pg_advisory_xact_lock(
                    hashtextextended('eisc:browser-auth:'||m.agency_id,0));

                v_now:=clock_timestamp();

                PERFORM 1 FROM public.mde_packet_principal p
                WHERE p.login_name=session_user
                  AND p.agency_id=m.agency_id
                  AND p.actor_id=m.actor_id
                  AND p.revoked_at IS NULL
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Operator binding invalidated'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.user_account u
                WHERE u.agency_id=m.agency_id
                  AND u.id=m.actor_id
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND 'supervisor'=ANY(u.roles)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active supervisor required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.assignment a
                WHERE a.agency_id=m.agency_id
                  AND a.case_id=p_case
                  AND a.agency_user_id=m.actor_id
                  AND a.role='supervisor'
                  AND a.scope='documents_review'
                  AND a.created_at<=v_now
                  AND a."start"<=v_now
                  AND (a."end" IS NULL OR a."end">v_now)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Explicit document review scope required'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind IS NULL OR p_kind NOT IN (
                    'parent_signature','written_consent',
                    'projected_initiation','later_projection',
                    'device_applicability','delivery','exception_disposition')
                THEN
                    RAISE EXCEPTION 'Invalid staffing classification'
                        USING ERRCODE='22023';
                END IF;

                -- Timing originals may contain consent information.
                -- Do not infer permission from staffing scope alone.
                IF p_kind<>'delivery' THEN
                    PERFORM 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id
                      AND a.case_id=p_case
                      AND a.agency_user_id=m.actor_id
                      AND a.role='supervisor'
                      AND a.scope='consents'
                      AND a.created_at<=v_now
                      AND a."start"<=v_now
                      AND (a."end" IS NULL OR a."end">v_now)
                    FOR SHARE;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Separate consent scope required'
                            USING ERRCODE='42501';
                    END IF;
                END IF;

                PERFORM 1 FROM public."case" c
                JOIN public.service s
                  ON s.agency_id=c.agency_id AND s.case_id=c.id
                WHERE c.agency_id=m.agency_id
                  AND c.id=p_case AND c.status='open'
                  AND s.id=p_service
                  AND s.discipline<>'service_coordination'
                FOR SHARE OF c,s;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Service review scope denied'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind='delivery' THEN
                    SELECT r.result_json INTO v_report
                    FROM public.staffing_delivery_report r
                    WHERE r.agency_id=m.agency_id
                      AND r.case_id=p_case
                      AND r.service_id=p_service
                      AND r.evidence_event_id=p_target
                      AND r.created_at<=v_now
                      AND r.operation IN (
                          'reported_start','reported_resume');
                ELSE
                    SELECT r.result_json INTO v_report
                    FROM public.staffing_timing_report r
                    WHERE r.agency_id=m.agency_id
                      AND r.case_id=p_case
                      AND r.service_id=p_service
                      AND r.evidence_event_id=p_target
                      AND r.created_at<=v_now;

                    IF (CASE p_kind
                        WHEN 'parent_signature' THEN
                            v_report->'Anchors'->>'ParentSignatureOn' IS NULL
                        WHEN 'written_consent' THEN
                            v_report->'Anchors'->>'WrittenConsentOn' IS NULL
                        WHEN 'projected_initiation' THEN
                            v_report->'Anchors'->>'ProjectedInitiationOn' IS NULL
                        WHEN 'later_projection' THEN
                            v_report->'Anchors'->>'LaterProjectionOn' IS NULL
                        WHEN 'exception_disposition' THEN
                            COALESCE(
                                v_report->'Anchors'->>'DeviceApplicability',
                                'unknown')<>'device'
                            AND v_report->'Anchors'->>'LaterProjectionOn' IS NULL
                        WHEN 'device_applicability' THEN
                            COALESCE(
                                v_report->'Anchors'->>'DeviceApplicability',
                                'unknown')='unknown'
                        ELSE true
                    END) THEN
                        RAISE EXCEPTION 'Reported anchor is not established'
                            USING ERRCODE='23514';
                    END IF;
                END IF;

                IF v_report IS NULL THEN
                    RAISE EXCEPTION 'Exact report unavailable'
                        USING ERRCODE='42501';
                END IF;

                SELECT e.author_id INTO v_author
                FROM public.event e
                WHERE e.agency_id=m.agency_id
                  AND e.case_id=p_case AND e.id=p_target
                  AND e.author_id<>m.actor_id
                  AND e.st_known_at<=v_now
                  AND e.bt_effective_at<=v_now
                  AND NOT EXISTS (
                    SELECT 1 FROM public.event successor
                    WHERE successor.agency_id=e.agency_id
                      AND successor.case_id=e.case_id
                      AND successor.prev_event_id=e.id
                      AND successor.st_known_at<=v_now);

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Independent current report required'
                        USING ERRCODE='42501';
                END IF;

                v_target:=jsonb_build_object(
                    'caseId',p_case,
                    'serviceId',p_service,
                    'targetEventId',p_target,
                    'classification',p_kind,
                    'reporterId',v_author,
                    'report',v_report);

                SELECT COALESCE(max(version),0) INTO v_version
                FROM public.staffing_report_review
                WHERE agency_id=m.agency_id
                  AND target_event_id=p_target AND kind=p_kind;

                RETURN jsonb_build_object(
                    'agency',m.agency_id,
                    'actor',m.actor_id,
                    'target',v_target,
                    'targetHash',encode(sha256(
                        convert_to(v_target::text,'UTF8')),'hex'),
                    'reviewVersion',v_version);
            END;
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Staffing exception disposition history must be retained.");
}
