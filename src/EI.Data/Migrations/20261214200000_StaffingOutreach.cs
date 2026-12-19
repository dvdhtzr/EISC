using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214200000_StaffingOutreach")]
public sealed class StaffingOutreach : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE staffing_outreach (
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{64}$'),
                case_id text NOT NULL,
                service_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                recipient_id text NOT NULL,
                evidence_event_id text NOT NULL,
                request_hash text NOT NULL
                    CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                result_json jsonb NOT NULL
                    CHECK (jsonb_typeof(result_json)='object'),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,service_id,version),
                UNIQUE (agency_id,evidence_event_id),
                FOREIGN KEY (agency_id,case_id,service_id)
                    REFERENCES service(agency_id,case_id,id),
                FOREIGN KEY (agency_id,recipient_id)
                    REFERENCES person(agency_id,id),
                FOREIGN KEY (agency_id,case_id,evidence_event_id)
                    REFERENCES event(agency_id,case_id,id)
            );

            ALTER TABLE staffing_outreach ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staffing_outreach FORCE ROW LEVEL SECURITY;

            CREATE POLICY tenant_scope ON staffing_outreach
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));

            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON staffing_outreach
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON staffing_outreach
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_staffing_outreach()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path=pg_catalog,public,pg_temp
                AS $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM event e
                        WHERE e.agency_id=NEW.agency_id
                          AND e.case_id=NEW.case_id
                          AND e.id=NEW.evidence_event_id
                          AND e.kind='staffing_outreach_reported'
                          AND e.participant_id=NEW.recipient_id
                    ) THEN
                        RAISE EXCEPTION
                            'Exact outreach source required';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM person p
                        WHERE p.agency_id=NEW.agency_id
                          AND p.id=NEW.recipient_id
                          AND p.kind='staff'
                          AND p.verified_identity
                    ) THEN
                        RAISE EXCEPTION
                            'Verified staff recipient required';
                    END IF;

                    IF NEW.result_json->'Report'->>'DisclosureBasis'
                            IS DISTINCT FROM 'generic_capacity_only'
                       OR NEW.result_json->'Report'
                            ->'RecipientAndChannelConfirmed'
                            IS DISTINCT FROM 'true'::jsonb
                       OR NEW.result_json->'Report'
                            ->'NoIdentifyingInformationConfirmed'
                            IS DISTINCT FROM 'true'::jsonb
                    THEN
                        RAISE EXCEPTION
                            'Non-identifying outreach confirmation required';
                    END IF;

                    RETURN NEW;
                END;
                $$;

            CREATE TRIGGER staffing_outreach_guard
                BEFORE INSERT ON staffing_outreach
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_staffing_outreach();

            REVOKE ALL ON staffing_outreach FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Outreach history must be retained.");
}
