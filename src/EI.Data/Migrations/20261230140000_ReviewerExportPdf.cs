using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Records every file of a reviewer export: the PDF, the data file and the
// original documents, with the place where each one is stored.
[DbContext(typeof(EiscDbContext))]
[Migration("20261230140000_ReviewerExportPdf")]
public sealed class ReviewerExportPdf : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Earlier exports have no PDF or documents and keep an empty value.
            ALTER TABLE audit_export_receipt
                ADD COLUMN packet_files jsonb NULL,
                ADD CONSTRAINT audit_export_files_check CHECK (
                    packet_files IS NOT NULL AND jsonb_typeof(packet_files)='array'
                    AND packet_files<>'[]'::jsonb) NOT VALID;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
