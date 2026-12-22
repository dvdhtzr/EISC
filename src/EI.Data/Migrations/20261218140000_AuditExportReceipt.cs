using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261218140000_AuditExportReceipt")]
public partial class AuditExportReceipt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE audit_export_receipt (
                agency_id text NOT NULL,
                id text NOT NULL,
                actor_id text NOT NULL,
                case_id text NOT NULL,
                idempotency_key text NOT NULL,
                request_hash text NOT NULL,
                jsonl_sha256 text NOT NULL,
                manifest_sha256 text NOT NULL,
                jsonl_blob_sha256 text NOT NULL,
                manifest_blob_sha256 text NOT NULL,
                retain_until timestamptz NOT NULL,
                legal_hold boolean NOT NULL DEFAULT false,
                released boolean NOT NULL DEFAULT false,
                release_blocked boolean NOT NULL DEFAULT false,
                created_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),
                UNIQUE (agency_id,idempotency_key),
                FOREIGN KEY (agency_id,actor_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY (agency_id,case_id) REFERENCES "case"(agency_id,id),
                CHECK (actor_id = created_by),
                CHECK (id ~ '^[0-9a-f]{64}$'),
                CHECK (request_hash ~ '^[0-9a-f]{64}$'),
                CHECK (jsonl_sha256 ~ '^[0-9a-f]{64}$'),
                CHECK (manifest_sha256 ~ '^[0-9a-f]{64}$'),
                CHECK (jsonl_blob_sha256 ~ '^[0-9a-f]{64}$'),
                CHECK (manifest_blob_sha256 ~ '^[0-9a-f]{64}$'),
                CHECK (released = false OR release_blocked = false)
            );

            ALTER TABLE audit_export_receipt ENABLE ROW LEVEL SECURITY;
            ALTER TABLE audit_export_receipt FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON audit_export_receipt
                USING (agency_id = current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id = current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON audit_export_receipt
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON audit_export_receipt
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM audit_export_receipt) THEN
                    RAISE EXCEPTION 'Audit export history must be preserved';
                END IF;
            END $$;
            DROP TRIGGER history_no_truncate ON audit_export_receipt;
            DROP TRIGGER history_no_update_delete ON audit_export_receipt;
            DROP TABLE audit_export_receipt;
            """);
    }
}
