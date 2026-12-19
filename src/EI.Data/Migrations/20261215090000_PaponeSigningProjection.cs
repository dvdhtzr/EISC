using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215090000_PaponeSigningProjection")]
public sealed class PaponeSigningProjection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_papone_signing_projection(p_case text,p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC'
            AS $$
            DECLARE
                v_agency text:=current_setting('eisc.agency_id',true);
                v_now timestamptz:=clock_timestamp();
                v_day date;
                v_zone text;
                v_rows jsonb;
            BEGIN
                -- The actor is supplied only by the authenticated repository.
                -- Independently enforce the same live event-read scope here.
                IF v_agency IS NULL OR v_agency='' OR p_actor IS NULL OR p_case IS NULL
                    OR NOT pg_has_role(session_user,'eisc_runtime','MEMBER')
                    OR pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                    OR NOT EXISTS (SELECT 1 FROM public.user_account u
                        JOIN public.assignment a ON a.agency_id=u.agency_id AND a.agency_user_id=u.id
                        WHERE u.agency_id=v_agency AND u.id=p_actor
                          AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL
                          AND u.totp_secret IS NOT NULL AND 'coordinator'=ANY(u.roles)
                          AND a.case_id=p_case AND a.role='coordinator' AND a.scope='events'
                          AND a.created_at<=v_now AND a."start"<=v_now
                          AND (a."end" IS NULL OR a."end">v_now))
                THEN RAISE EXCEPTION 'Current coordinator event scope required' USING ERRCODE='42501'; END IF;
                SELECT iana_tz INTO v_zone FROM public.agency WHERE id=v_agency;
                v_day:=(v_now AT TIME ZONE v_zone)::date;
                SELECT COALESCE(jsonb_agg(jsonb_build_object(
                    'eventId',r.target_event_id,'reviewId',r.id,'version',r.version,
                    'decision',r.decision,'reviewedAt',r.created_at,
                    'reviewerId',r.reviewer_id,'signerId',r.signer_id,
                    'signedAt',r.signed_at,'signingSystem',r.signing_system,
                    'policyId',r.policy_id,'policyVersion',r.policy_version,
                    'status',CASE WHEN r.decision='rejected' THEN 'rejected'
                    WHEN b.bucket='originals' AND b.superseded_at IS NULL AND b.hash=r.source_hash
                      AND r.target_hash=encode(sha256(convert_to(jsonb_build_object(
                          'caseId',e.case_id,'targetEventId',e.id,'authorId',e.author_id,
                          'record',to_jsonb(e))::text,'UTF8')),'hex')
                      AND r.signer_id=e.author_id AND r.reviewer_id<>e.author_id
                      AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                      AND 'supervisor'=ANY(u.roles)
                      AND EXISTS (SELECT 1 FROM public.mde_packet_principal m
                          JOIN pg_roles login ON login.rolname=m.login_name
                          WHERE m.agency_id=r.agency_id AND m.actor_id=r.reviewer_id
                            AND m.revoked_at IS NULL AND m.created_at<=r.created_at
                            AND login.rolcanlogin AND NOT login.rolsuper AND NOT login.rolcreatedb
                            AND NOT login.rolcreaterole AND NOT login.rolbypassrls AND NOT login.rolreplication
                            AND pg_has_role(login.oid,'eisc_packet_operator','MEMBER')
                            AND NOT pg_has_role(login.oid,'eisc_runtime','MEMBER'))
                      AND EXISTS (SELECT 1 FROM public.assignment a
                          WHERE a.agency_id=r.agency_id AND a.case_id=r.case_id
                            AND a.agency_user_id=r.reviewer_id AND a.role='supervisor' AND a.scope='documents_review'
                            AND a.created_at<=v_now AND a."start"<=v_now AND (a."end" IS NULL OR a."end">v_now))
                      AND EXISTS (SELECT 1 FROM public.policy_rule p
                          WHERE p.agency_id=r.agency_id AND p.id=r.policy_id AND p.version=r.policy_version
                            AND p.activity='papone_external_signing' AND p.created_at<=r.signed_at
                            AND p.effective_from<=(r.signed_at AT TIME ZONE v_zone)::date
                            AND (p.effective_to IS NULL OR p.effective_to>=v_day)
                            AND p.rule_json @> jsonb_build_object('approved',true,'system',r.signing_system)
                            AND NOT EXISTS (SELECT 1 FROM public.policy_rule newer
                                WHERE newer.agency_id=p.agency_id AND newer.id=p.id AND newer.version>p.version
                                  AND newer.created_at<=v_now AND newer.effective_from<=v_day))
                    THEN 'verified_external_evidence' ELSE 'review_required' END
                ) ORDER BY r.target_event_id,r.version DESC),'[]'::jsonb) INTO v_rows
                FROM public.papone_signing_review r
                JOIN public.event e ON e.agency_id=r.agency_id AND e.case_id=r.case_id AND e.id=r.target_event_id
                JOIN public.blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                JOIN public.user_account u ON u.agency_id=r.agency_id AND u.id=r.reviewer_id
                WHERE r.agency_id=v_agency AND r.case_id=p_case AND r.created_at<=v_now
                  AND e.papone_json IS NOT NULL AND e.st_known_at<=v_now AND e.bt_effective_at<=v_now;
                RETURN v_rows;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_papone_signing_projection(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP FUNCTION eisc_papone_signing_projection(text,text);");
}
