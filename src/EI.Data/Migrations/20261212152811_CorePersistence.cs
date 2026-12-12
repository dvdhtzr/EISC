using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class CorePersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agency",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false),
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    iana_tz = table.Column<string>(type: "text", nullable: false),
                    singleton = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agency", x => x.id);
                    table.CheckConstraint("ck_agency_identity", "agency_id = id");
                    table.CheckConstraint("ck_agency_singleton", "singleton = true");
                });

            migrationBuilder.CreateTable(
                name: "person",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    verified_identity = table.Column<bool>(type: "boolean", nullable: false),
                    display_name = table.Column<string>(type: "text", nullable: true),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_person", x => new { x.agency_id, x.id });
                    table.ForeignKey(
                        name: "FK_person_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "case",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    child_id = table.Column<string>(type: "text", nullable: false),
                    ei_number = table.Column<string>(type: "text", nullable: true),
                    referral_date = table.Column<DateOnly>(type: "date", nullable: false),
                    assigned_coordinator_id = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_case", x => new { x.agency_id, x.id });
                    table.ForeignKey(
                        name: "FK_case_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_case_person_agency_id_child_id",
                        columns: x => new { x.agency_id, x.child_id },
                        principalTable: "person",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "event",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    author_id = table.Column<string>(type: "text", nullable: false),
                    participant_id = table.Column<string>(type: "text", nullable: true),
                    channel = table.Column<string>(type: "text", nullable: false),
                    start_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirmed_facts = table.Column<string>(type: "jsonb", nullable: false),
                    source_blob_id = table.Column<string>(type: "text", nullable: true),
                    bt_effective_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    st_known_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    prev_event_id = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event", x => new { x.agency_id, x.id });
                    table.UniqueConstraint("AK_event_agency_id_case_id_id", x => new { x.agency_id, x.case_id, x.id });
                    table.CheckConstraint("ck_event_facts_array", "jsonb_typeof(confirmed_facts) = 'array'");
                    table.CheckConstraint("ck_event_not_self_correction", "prev_event_id IS NULL OR prev_event_id <> id");
                    table.ForeignKey(
                        name: "FK_event_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_event_case_agency_id_case_id",
                        columns: x => new { x.agency_id, x.case_id },
                        principalTable: "case",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_event_event_agency_id_case_id_prev_event_id",
                        columns: x => new { x.agency_id, x.case_id, x.prev_event_id },
                        principalTable: "event",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_event_person_agency_id_participant_id",
                        columns: x => new { x.agency_id, x.participant_id },
                        principalTable: "person",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "task",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    owner_id = table.Column<string>(type: "text", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deadline_basis = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    closing_evidence_event_id = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task", x => new { x.agency_id, x.id });
                    table.ForeignKey(
                        name: "FK_task_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_task_case_agency_id_case_id",
                        columns: x => new { x.agency_id, x.case_id },
                        principalTable: "case",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_task_event_agency_id_case_id_closing_evidence_event_id",
                        columns: x => new { x.agency_id, x.case_id, x.closing_evidence_event_id },
                        principalTable: "event",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agency_singleton",
                table: "agency",
                column: "singleton",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_case_agency_id_child_id",
                table: "case",
                columns: new[] { "agency_id", "child_id" });

            migrationBuilder.CreateIndex(
                name: "IX_event_agency_id_case_id_prev_event_id",
                table: "event",
                columns: new[] { "agency_id", "case_id", "prev_event_id" },
                unique: true,
                filter: "prev_event_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_event_agency_id_case_id_st_known_at",
                table: "event",
                columns: new[] { "agency_id", "case_id", "st_known_at" });

            migrationBuilder.CreateIndex(
                name: "IX_event_agency_id_participant_id",
                table: "event",
                columns: new[] { "agency_id", "participant_id" });

            migrationBuilder.CreateIndex(
                name: "IX_task_agency_id_case_id_closing_evidence_event_id",
                table: "task",
                columns: new[] { "agency_id", "case_id", "closing_evidence_event_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task");

            migrationBuilder.DropTable(
                name: "event");

            migrationBuilder.DropTable(
                name: "case");

            migrationBuilder.DropTable(
                name: "person");

            migrationBuilder.DropTable(
                name: "agency");
        }
    }
}
