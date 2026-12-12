using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "service_id",
                table: "task",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "blob",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    bucket = table.Column<string>(type: "text", nullable: false),
                    hash = table.Column<string>(type: "text", nullable: false),
                    length_bytes = table.Column<long>(type: "bigint", nullable: false),
                    content_type = table.Column<string>(type: "text", nullable: false),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_blob", x => new { x.agency_id, x.id });
                    table.CheckConstraint("ck_blob_bucket", "bucket IN ('originals','exports','corpus','backups')");
                    table.CheckConstraint("ck_blob_hash", "hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_blob_length", "length_bytes >= 0");
                    table.ForeignKey(
                        name: "FK_blob_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "policy_rule",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    jurisdiction = table.Column<string>(type: "text", nullable: false),
                    activity = table.Column<string>(type: "text", nullable: false),
                    source_doc_id = table.Column<string>(type: "text", nullable: false),
                    section = table.Column<string>(type: "text", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    rule_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_policy_rule", x => new { x.agency_id, x.id, x.version });
                    table.CheckConstraint("ck_policy_json", "jsonb_typeof(rule_json) = 'object'");
                    table.CheckConstraint("ck_policy_period", "effective_to IS NULL OR effective_to >= effective_from");
                    table.CheckConstraint("ck_policy_rule_version", "version >= 1");
                    table.ForeignKey(
                        name: "FK_policy_rule_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_account",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    person_id = table.Column<string>(type: "text", nullable: false),
                    username = table.Column<string>(type: "text", nullable: false),
                    argon2_hash = table.Column<string>(type: "text", nullable: true),
                    totp_secret = table.Column<string>(type: "text", nullable: true),
                    roles = table.Column<string[]>(type: "text[]", nullable: false),
                    disabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_account", x => new { x.agency_id, x.id });
                    table.CheckConstraint("ck_user_disabled_or_credentials", "disabled_at IS NOT NULL OR (argon2_hash IS NOT NULL AND totp_secret IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_user_account_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_account_person_agency_id_person_id",
                        columns: x => new { x.agency_id, x.person_id },
                        principalTable: "person",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "plan",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    document_blob_id = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plan", x => new { x.agency_id, x.id, x.version });
                    table.UniqueConstraint("AK_plan_agency_id_case_id_id_version", x => new { x.agency_id, x.case_id, x.id, x.version });
                    table.CheckConstraint("ck_plan_period", "effective_to IS NULL OR effective_to >= effective_from");
                    table.CheckConstraint("ck_plan_version", "version >= 1");
                    table.ForeignKey(
                        name: "FK_plan_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_plan_blob_agency_id_document_blob_id",
                        columns: x => new { x.agency_id, x.document_blob_id },
                        principalTable: "blob",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_plan_case_agency_id_case_id",
                        columns: x => new { x.agency_id, x.case_id },
                        principalTable: "case",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "assignment",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    agency_user_id = table.Column<string>(type: "text", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    scope = table.Column<string>(type: "text", nullable: false),
                    start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approver_id = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_assignment", x => new { x.agency_id, x.id });
                    table.CheckConstraint("ck_assignment_period", "\"end\" IS NULL OR \"end\" >= \"start\"");
                    table.ForeignKey(
                        name: "FK_assignment_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_assignment_case_agency_id_case_id",
                        columns: x => new { x.agency_id, x.case_id },
                        principalTable: "case",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_assignment_user_account_agency_id_agency_user_id",
                        columns: x => new { x.agency_id, x.agency_user_id },
                        principalTable: "user_account",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_assignment_user_account_agency_id_approver_id",
                        columns: x => new { x.agency_id, x.approver_id },
                        principalTable: "user_account",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "audit_event",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    actor_id = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    target_kind = table.Column<string>(type: "text", nullable: false),
                    target_id = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_hash = table.Column<string>(type: "text", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    prev_hash = table.Column<string>(type: "text", nullable: true),
                    entry_hash = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_event", x => new { x.agency_id, x.id });
                    table.CheckConstraint("ck_audit_hashes", "request_hash ~ '^[0-9a-f]{64}$' AND entry_hash ~ '^[0-9a-f]{64}$' AND (prev_hash IS NULL OR prev_hash ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_audit_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "FK_audit_event_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_audit_event_user_account_agency_id_actor_id",
                        columns: x => new { x.agency_id, x.actor_id },
                        principalTable: "user_account",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "authorization",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    service_id = table.Column<string>(type: "text", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    balance_units = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_authorization", x => new { x.agency_id, x.id, x.version });
                    table.UniqueConstraint("AK_authorization_agency_id_service_id_id_version", x => new { x.agency_id, x.service_id, x.id, x.version });
                    table.CheckConstraint("ck_authorization_balance", "balance_units >= 0");
                    table.CheckConstraint("ck_authorization_period", "end_date >= start_date");
                    table.CheckConstraint("ck_authorization_version", "version >= 1");
                    table.ForeignKey(
                        name: "FK_authorization_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "service",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    plan_id = table.Column<string>(type: "text", nullable: false),
                    plan_version = table.Column<int>(type: "integer", nullable: false),
                    discipline = table.Column<string>(type: "text", nullable: false),
                    frequency = table.Column<string>(type: "text", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    mode = table.Column<string>(type: "text", nullable: false),
                    location = table.Column<string>(type: "text", nullable: false),
                    authorization_id = table.Column<string>(type: "text", nullable: true),
                    authorization_version = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    first_visit_on = table.Column<DateOnly>(type: "date", nullable: true),
                    first_visit_evidence_event_id = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service", x => new { x.agency_id, x.id });
                    table.UniqueConstraint("AK_service_agency_id_case_id_id", x => new { x.agency_id, x.case_id, x.id });
                    table.CheckConstraint("ck_service_authorization_pointer", "(authorization_id IS NULL) = (authorization_version IS NULL)");
                    table.CheckConstraint("ck_service_duration", "duration_minutes > 0");
                    table.CheckConstraint("ck_service_first_visit_evidence", "(first_visit_on IS NULL) = (first_visit_evidence_event_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_service_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_service_authorization_agency_id_id_authorization_id_authori~",
                        columns: x => new { x.agency_id, x.id, x.authorization_id, x.authorization_version },
                        principalTable: "authorization",
                        principalColumns: new[] { "agency_id", "service_id", "id", "version" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_service_event_agency_id_case_id_first_visit_evidence_event_~",
                        columns: x => new { x.agency_id, x.case_id, x.first_visit_evidence_event_id },
                        principalTable: "event",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_service_plan_agency_id_case_id_plan_id_plan_version",
                        columns: x => new { x.agency_id, x.case_id, x.plan_id, x.plan_version },
                        principalTable: "plan",
                        principalColumns: new[] { "agency_id", "case_id", "id", "version" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "billing_line",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    service_id = table.Column<string>(type: "text", nullable: false),
                    authorization_id = table.Column<string>(type: "text", nullable: false),
                    authorization_version = table.Column<int>(type: "integer", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    computed_minutes = table.Column<int>(type: "integer", nullable: false),
                    counted_minutes = table.Column<int>(type: "integer", nullable: false),
                    units = table.Column<int>(type: "integer", nullable: false),
                    rate_version = table.Column<string>(type: "text", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    submission_id = table.Column<string>(type: "text", nullable: true),
                    hold_reason = table.Column<string>(type: "text", nullable: true),
                    paid_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    remittance_id = table.Column<string>(type: "text", nullable: true),
                    previous_billing_line_id = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_billing_line", x => new { x.agency_id, x.id });
                    table.UniqueConstraint("AK_billing_line_agency_id_case_id_service_id_id", x => new { x.agency_id, x.case_id, x.service_id, x.id });
                    table.CheckConstraint("ck_billing_counts", "computed_minutes >= 0 AND counted_minutes >= 0 AND units >= 0");
                    table.CheckConstraint("ck_billing_not_self_correction", "previous_billing_line_id IS NULL OR previous_billing_line_id <> id");
                    table.ForeignKey(
                        name: "FK_billing_line_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_billing_line_authorization_agency_id_service_id_authorizati~",
                        columns: x => new { x.agency_id, x.service_id, x.authorization_id, x.authorization_version },
                        principalTable: "authorization",
                        principalColumns: new[] { "agency_id", "service_id", "id", "version" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_billing_line_billing_line_agency_id_case_id_service_id_prev~",
                        columns: x => new { x.agency_id, x.case_id, x.service_id, x.previous_billing_line_id },
                        principalTable: "billing_line",
                        principalColumns: new[] { "agency_id", "case_id", "service_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_billing_line_service_agency_id_case_id_service_id",
                        columns: x => new { x.agency_id, x.case_id, x.service_id },
                        principalTable: "service",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "consent",
                columns: table => new
                {
                    agency_id = table.Column<string>(type: "text", nullable: false),
                    id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    service_id = table.Column<string>(type: "text", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    recipients = table.Column<string[]>(type: "text[]", nullable: false),
                    fields = table.Column<string[]>(type: "text[]", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    signer_id = table.Column<string>(type: "text", nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    evidence_blob_id = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consent", x => new { x.agency_id, x.id, x.version });
                    table.CheckConstraint("ck_consent_revocation", "revoked_at IS NULL OR revoked_at >= signed_at");
                    table.CheckConstraint("ck_consent_scope", "cardinality(recipients) > 0 AND cardinality(fields) > 0");
                    table.CheckConstraint("ck_consent_version", "version >= 1");
                    table.ForeignKey(
                        name: "FK_consent_agency_agency_id",
                        column: x => x.agency_id,
                        principalTable: "agency",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_consent_blob_agency_id_evidence_blob_id",
                        columns: x => new { x.agency_id, x.evidence_blob_id },
                        principalTable: "blob",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_consent_person_agency_id_signer_id",
                        columns: x => new { x.agency_id, x.signer_id },
                        principalTable: "person",
                        principalColumns: new[] { "agency_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_consent_service_agency_id_case_id_service_id",
                        columns: x => new { x.agency_id, x.case_id, x.service_id },
                        principalTable: "service",
                        principalColumns: new[] { "agency_id", "case_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_task_agency_id_case_id_service_id",
                table: "task",
                columns: new[] { "agency_id", "case_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "IX_task_agency_id_owner_id",
                table: "task",
                columns: new[] { "agency_id", "owner_id" });

            migrationBuilder.CreateIndex(
                name: "IX_event_agency_id_author_id",
                table: "event",
                columns: new[] { "agency_id", "author_id" });

            migrationBuilder.CreateIndex(
                name: "IX_event_agency_id_source_blob_id",
                table: "event",
                columns: new[] { "agency_id", "source_blob_id" });

            migrationBuilder.CreateIndex(
                name: "IX_case_agency_id_assigned_coordinator_id",
                table: "case",
                columns: new[] { "agency_id", "assigned_coordinator_id" });

            migrationBuilder.CreateIndex(
                name: "IX_assignment_agency_id_agency_user_id",
                table: "assignment",
                columns: new[] { "agency_id", "agency_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_assignment_agency_id_approver_id",
                table: "assignment",
                columns: new[] { "agency_id", "approver_id" });

            migrationBuilder.CreateIndex(
                name: "IX_assignment_agency_id_case_id",
                table: "assignment",
                columns: new[] { "agency_id", "case_id" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_event_agency_id_actor_id",
                table: "audit_event",
                columns: new[] { "agency_id", "actor_id" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_event_agency_id_sequence",
                table: "audit_event",
                columns: new[] { "agency_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_billing_line_agency_id_case_id_service_id_previous_billing_~",
                table: "billing_line",
                columns: new[] { "agency_id", "case_id", "service_id", "previous_billing_line_id" });

            migrationBuilder.CreateIndex(
                name: "IX_billing_line_agency_id_service_id_authorization_id_authoriz~",
                table: "billing_line",
                columns: new[] { "agency_id", "service_id", "authorization_id", "authorization_version" });

            migrationBuilder.CreateIndex(
                name: "IX_blob_agency_id_bucket_hash",
                table: "blob",
                columns: new[] { "agency_id", "bucket", "hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_consent_agency_id_case_id_service_id",
                table: "consent",
                columns: new[] { "agency_id", "case_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "IX_consent_agency_id_evidence_blob_id",
                table: "consent",
                columns: new[] { "agency_id", "evidence_blob_id" });

            migrationBuilder.CreateIndex(
                name: "IX_consent_agency_id_signer_id",
                table: "consent",
                columns: new[] { "agency_id", "signer_id" });

            migrationBuilder.CreateIndex(
                name: "IX_plan_agency_id_document_blob_id",
                table: "plan",
                columns: new[] { "agency_id", "document_blob_id" });

            migrationBuilder.CreateIndex(
                name: "IX_service_agency_id_case_id_first_visit_evidence_event_id",
                table: "service",
                columns: new[] { "agency_id", "case_id", "first_visit_evidence_event_id" });

            migrationBuilder.CreateIndex(
                name: "IX_service_agency_id_case_id_plan_id_plan_version",
                table: "service",
                columns: new[] { "agency_id", "case_id", "plan_id", "plan_version" });

            migrationBuilder.CreateIndex(
                name: "IX_service_agency_id_id_authorization_id_authorization_version",
                table: "service",
                columns: new[] { "agency_id", "id", "authorization_id", "authorization_version" });

            migrationBuilder.CreateIndex(
                name: "IX_user_account_agency_id_person_id",
                table: "user_account",
                columns: new[] { "agency_id", "person_id" });

            migrationBuilder.CreateIndex(
                name: "IX_user_account_agency_id_username",
                table: "user_account",
                columns: new[] { "agency_id", "username" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_case_user_account_agency_id_assigned_coordinator_id",
                table: "case",
                columns: new[] { "agency_id", "assigned_coordinator_id" },
                principalTable: "user_account",
                principalColumns: new[] { "agency_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_event_blob_agency_id_source_blob_id",
                table: "event",
                columns: new[] { "agency_id", "source_blob_id" },
                principalTable: "blob",
                principalColumns: new[] { "agency_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_event_user_account_agency_id_author_id",
                table: "event",
                columns: new[] { "agency_id", "author_id" },
                principalTable: "user_account",
                principalColumns: new[] { "agency_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_task_service_agency_id_case_id_service_id",
                table: "task",
                columns: new[] { "agency_id", "case_id", "service_id" },
                principalTable: "service",
                principalColumns: new[] { "agency_id", "case_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_task_user_account_agency_id_owner_id",
                table: "task",
                columns: new[] { "agency_id", "owner_id" },
                principalTable: "user_account",
                principalColumns: new[] { "agency_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_authorization_service_agency_id_service_id",
                table: "authorization",
                columns: new[] { "agency_id", "service_id" },
                principalTable: "service",
                principalColumns: new[] { "agency_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_case_user_account_agency_id_assigned_coordinator_id",
                table: "case");

            migrationBuilder.DropForeignKey(
                name: "FK_event_blob_agency_id_source_blob_id",
                table: "event");

            migrationBuilder.DropForeignKey(
                name: "FK_event_user_account_agency_id_author_id",
                table: "event");

            migrationBuilder.DropForeignKey(
                name: "FK_task_service_agency_id_case_id_service_id",
                table: "task");

            migrationBuilder.DropForeignKey(
                name: "FK_task_user_account_agency_id_owner_id",
                table: "task");

            migrationBuilder.DropForeignKey(
                name: "FK_authorization_service_agency_id_service_id",
                table: "authorization");

            migrationBuilder.DropTable(
                name: "assignment");

            migrationBuilder.DropTable(
                name: "audit_event");

            migrationBuilder.DropTable(
                name: "billing_line");

            migrationBuilder.DropTable(
                name: "consent");

            migrationBuilder.DropTable(
                name: "policy_rule");

            migrationBuilder.DropTable(
                name: "user_account");

            migrationBuilder.DropTable(
                name: "service");

            migrationBuilder.DropTable(
                name: "authorization");

            migrationBuilder.DropTable(
                name: "plan");

            migrationBuilder.DropTable(
                name: "blob");

            migrationBuilder.DropIndex(
                name: "IX_task_agency_id_case_id_service_id",
                table: "task");

            migrationBuilder.DropIndex(
                name: "IX_task_agency_id_owner_id",
                table: "task");

            migrationBuilder.DropIndex(
                name: "IX_event_agency_id_author_id",
                table: "event");

            migrationBuilder.DropIndex(
                name: "IX_event_agency_id_source_blob_id",
                table: "event");

            migrationBuilder.DropIndex(
                name: "IX_case_agency_id_assigned_coordinator_id",
                table: "case");

            migrationBuilder.DropColumn(
                name: "service_id",
                table: "task");
        }
    }
}
