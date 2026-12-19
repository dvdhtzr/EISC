using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215070000_ManualPapone")]
public sealed class ManualPapone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE event ADD COLUMN papone_json jsonb;
            ALTER TABLE event ADD CONSTRAINT event_papone_object
                CHECK (papone_json IS NULL OR
                    jsonb_typeof(papone_json) = 'object');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("PAPONE history must be retained.");
}
