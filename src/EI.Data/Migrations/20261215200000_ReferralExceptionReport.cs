using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215200000_ReferralExceptionReport")]
public sealed class ReferralExceptionReport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE referral_exception_report (
                agency_id text NOT NULL, id text NOT NULL CHECK(id ~ '^[0-9a-f]{64}$'),
                case_id text NOT NULL, reporter_id text NOT NULL,
                version integer NOT NULL CHECK(version>0),
                source_event_id text NOT NULL, clearance_event_id text,
                effort_event_ids text[] NOT NULL,
                request_hash text NOT NULL CHECK(request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL CHECK(jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id), UNIQUE(agency_id,case_id,version),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,reporter_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,case_id,source_event_id) REFERENCES event(agency_id,case_id,id),
                FOREIGN KEY(agency_id,case_id,clearance_event_id) REFERENCES event(agency_id,case_id,id),
                CHECK(cardinality(effort_event_ids)<=50)
            );
            ALTER TABLE referral_exception_report ENABLE ROW LEVEL SECURITY;
            ALTER TABLE referral_exception_report FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON referral_exception_report
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON referral_exception_report
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON referral_exception_report
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_referral_exception_report()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp();
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public."case" c JOIN public.user_account u
                  ON u.agency_id=c.agency_id AND u.id=c.assigned_coordinator_id
                  WHERE c.agency_id=NEW.agency_id AND c.id=NEW.case_id AND c.status='open'
                    AND u.id=NEW.reporter_id AND u.disabled_at IS NULL
                    AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                    AND 'coordinator'=ANY(u.roles))
                  OR EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                    WHERE NOT EXISTS (SELECT 1 FROM public.assignment a
                      WHERE a.agency_id=NEW.agency_id AND a.case_id=NEW.case_id
                        AND a.agency_user_id=NEW.reporter_id AND a.role='coordinator'
                        AND a.scope=s.scope AND a.created_at<=v_now AND a."start"<=v_now
                        AND (a."end" IS NULL OR a."end">v_now)))
                THEN RAISE EXCEPTION 'Current assigned intake coordinator required' USING ERRCODE='42501'; END IF;
                IF (NEW.result_json->>'Version') IS DISTINCT FROM NEW.version::text
                    OR (NEW.result_json#>>'{Report,CaseId}') IS DISTINCT FROM NEW.case_id
                    OR (NEW.result_json#>>'{Report,RevisionId}') IS DISTINCT FROM NEW.id
                    OR (NEW.result_json#>>'{Report,ReporterId}') IS DISTINCT FROM NEW.reporter_id
                    OR (NEW.result_json#>>'{Report,SourceEvidenceId}') IS DISTINCT FROM NEW.source_event_id
                    OR (NEW.result_json#>>'{Report,ClearanceEvidenceId}') IS DISTINCT FROM NEW.clearance_event_id
                    OR (SELECT array_agg(v->>'EvidenceId' ORDER BY n) FROM
                        jsonb_array_elements(NEW.result_json#>'{Report,Efforts}') WITH ORDINALITY a(v,n))
                        IS DISTINCT FROM NULLIF(NEW.effort_event_ids,ARRAY[]::text[])
                THEN RAISE EXCEPTION 'Exception receipt does not match source references' USING ERRCODE='23514'; END IF;
                IF NEW.version <> (SELECT COALESCE(max(version),0)+1 FROM public.referral_exception_report
                    WHERE agency_id=NEW.agency_id AND case_id=NEW.case_id)
                THEN RAISE EXCEPTION 'Stale exception report revision' USING ERRCODE='23514'; END IF;
                IF cardinality(NEW.effort_event_ids)<>(SELECT count(DISTINCT x) FROM unnest(NEW.effort_event_ids) x)
                THEN RAISE EXCEPTION 'Duplicate or null effort evidence' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM unnest(ARRAY[NEW.source_event_id,NEW.clearance_event_id] ||
                    NEW.effort_event_ids) x(id) WHERE x.id IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public.event e WHERE e.agency_id=NEW.agency_id
                    AND e.case_id=NEW.case_id AND e.id=x.id AND e.st_known_at<=NEW.created_at
                    AND e.bt_effective_at<=NEW.created_at AND NOT EXISTS (
                        SELECT 1 FROM public.event s WHERE s.agency_id=e.agency_id
                        AND s.case_id=e.case_id AND s.prev_event_id=e.id)))
                THEN RAISE EXCEPTION 'Current exact case evidence required' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER referral_exception_report_guard BEFORE INSERT ON referral_exception_report
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_referral_exception_report();
            REVOKE ALL ON referral_exception_report FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Original referral exception evidence must be retained.");
}
