using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Rates for evaluations and visits, and the modifier (design page 12). Three new policy values can be proposed and
// approved like the others: the rate of the core and of a supplemental evaluation, the rate of a visit for each
// discipline and way of delivery, and the modifier with its percentage, ZIP codes, activities and delivery
// conditions. The web service checks each value before it is proposed. No claim uses them yet.
[DbContext(typeof(EiscDbContext))]
[Migration("20270126100000_ClaimRates")]
public sealed class ClaimRates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb)'::regprocedure);
                v_part text:='NOT IN (''claim_filing_limit'',';
            BEGIN
                IF length(v_old)-length(replace(v_old,v_part,''))<>length(v_part) THEN RAISE EXCEPTION 'The policy proposal has an unexpected definition'; END IF;
                EXECUTE replace(v_old,v_part,'NOT IN (''evaluation_rate'',''direct_service_rate'',''rate_modifier'',''claim_filing_limit'',');
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
