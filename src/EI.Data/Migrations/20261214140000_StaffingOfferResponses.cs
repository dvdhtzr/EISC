using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261214140000_StaffingOfferResponses")]
public sealed class StaffingOfferResponses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE staffing_action
                ADD COLUMN response_offer_revision integer;

            ALTER TABLE staffing_action
                ADD CONSTRAINT staffing_response_shape
                CHECK (
                    response_offer_revision IS NULL OR
                    (operation='record_family_choice' AND
                     response_offer_revision>0 AND
                     response_offer_revision<revision)
                );

            ALTER TABLE staffing_action
                ADD CONSTRAINT staffing_response_offer_fk
                FOREIGN KEY (
                    agency_id,service_id,response_offer_revision)
                REFERENCES staffing_action (
                    agency_id,service_id,revision);

            CREATE UNIQUE INDEX staffing_one_response_per_offer
                ON staffing_action (
                    agency_id,service_id,response_offer_revision)
                WHERE response_offer_revision IS NOT NULL;

            CREATE FUNCTION eisc_guard_staffing_offer_response()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path=pg_catalog,public,pg_temp
                AS $$
                BEGIN
                    IF NEW.response_offer_revision IS NOT NULL
                       AND NOT EXISTS (
                           SELECT 1 FROM staffing_action a
                           WHERE a.agency_id=NEW.agency_id
                             AND a.case_id=NEW.case_id
                             AND a.service_id=NEW.service_id
                             AND a.revision=NEW.response_offer_revision
                             AND a.provider_id=NEW.provider_id
                             AND a.operation='record_offer'
                             AND a.offer_json IS NOT NULL
                       )
                    THEN
                        RAISE EXCEPTION
                            'Exact structured response offer required';
                    END IF;
                    RETURN NEW;
                END;
                $$;

            CREATE TRIGGER staffing_response_guard
                BEFORE INSERT ON staffing_action
                FOR EACH ROW
                EXECUTE FUNCTION eisc_guard_staffing_offer_response();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException(
            "Staffing response lineage must be retained.");
}
