using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class EventWriteReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "event_request",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    actor_id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    request_hash = table.Column<string>(type: "text", nullable: false),
                    result_event_id = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_request", x => new { x.agency_id, x.id });
                    table.CheckConstraint("ck_event_request_hash", "request_hash ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "FK_event_request_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_event_request_event_agency_id_case_id_result_event_id",
                        columns: x => new { x.agency_id, x.case_id, x.result_event_id },
                        principalTable: "event",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_event_request_user_account_agency_id_actor_id",
                        columns: x => new { x.agency_id, x.actor_id },
                        principalTable: "user_account",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_event_request_agency_id_actor_id",
                table: "event_request",
                columns: new[] { "agency_id", "actor_id" });

            migrationBuilder.CreateIndex(
                name: "IX_event_request_agency_id_case_id_result_event_id",
                table: "event_request",
                columns: new[] { "agency_id", "case_id", "result_event_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "event_request");
        }
    }
}
