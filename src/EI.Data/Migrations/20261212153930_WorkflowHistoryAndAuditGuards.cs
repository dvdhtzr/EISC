using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowHistoryAndAuditGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    relation_name text;
                BEGIN
                    FOREACH relation_name IN ARRAY ARRAY[
                        'user_account', 'blob', 'plan', 'service',
                        'authorization', 'consent', 'assignment',
                        'policy_rule', 'billing_line', 'audit_event'
                    ]
                    LOOP
                        EXECUTE format(
                            'ALTER TABLE %I ENABLE ROW LEVEL SECURITY',
                            relation_name);

                        EXECUTE format(
                            'ALTER TABLE %I FORCE ROW LEVEL SECURITY',
                            relation_name);

                        EXECUTE format(
                            'CREATE POLICY tenant_scope ON %I
                             USING (agency_id = current_setting(
                                 ''eisc.agency_id'', true))
                             WITH CHECK (agency_id = current_setting(
                                 ''eisc.agency_id'', true))',
                            relation_name);
                    END LOOP;
                END;
                $$;

                CREATE FUNCTION eisc_reject_history_change()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION
                        '% is append-only; insert a new version',
                        TG_TABLE_NAME
                        USING ERRCODE = '55000';
                END;
                $$;

                DO $$
                DECLARE
                    relation_name text;
                BEGIN
                    FOREACH relation_name IN ARRAY ARRAY[
                        'plan', 'authorization', 'consent',
                        'policy_rule', 'audit_event'
                    ]
                    LOOP
                        EXECUTE format(
                            'CREATE TRIGGER history_no_update_delete
                             BEFORE UPDATE OR DELETE ON %I
                             FOR EACH ROW EXECUTE FUNCTION
                             eisc_reject_history_change()',
                            relation_name);

                        EXECUTE format(
                            'CREATE TRIGGER history_no_truncate
                             BEFORE TRUNCATE ON %I
                             FOR EACH STATEMENT EXECUTE FUNCTION
                             eisc_reject_history_change()',
                            relation_name);
                    END LOOP;
                END;
                $$;

                CREATE FUNCTION eisc_audit_hash(p audit_event)
                RETURNS text
                LANGUAGE sql
                STABLE
                SET search_path = pg_catalog, public
                AS $$
                    SELECT encode(
                        sha256(convert_to(
                            jsonb_build_array(
                                'eisc-audit-v1',
                                (p).agency_id,
                                (p).id,
                                (p).sequence,
                                (p).actor_id,
                                (p).purpose,
                                (p).action,
                                (p).target_kind,
                                (p).target_id,
                                extract(epoch FROM (p)."at"),
                                (p).request_hash,
                                (p).prev_hash,
                                extract(epoch FROM (p).created_at),
                                (p).created_by
                            )::text,
                            'UTF8'
                        )),
                        'hex'
                    );
                $$;

                CREATE FUNCTION eisc_chain_audit_event()
                RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, public
                AS $$
                DECLARE
                    previous_sequence bigint;
                    previous_hash text;
                BEGIN
                    IF NEW.agency_id IS DISTINCT FROM
                        current_setting('eisc.agency_id', true)
                    THEN
                        RAISE EXCEPTION 'Audit agency context mismatch'
                            USING ERRCODE = '42501';
                    END IF;

                    PERFORM pg_advisory_xact_lock(
                        hashtextextended(
                            'eisc:audit:' || NEW.agency_id, 0));

                    SELECT a.sequence, a.entry_hash
                      INTO previous_sequence, previous_hash
                      FROM audit_event a
                     WHERE a.agency_id = NEW.agency_id
                     ORDER BY a.sequence DESC
                     LIMIT 1;

                    NEW.sequence := coalesce(previous_sequence, 0) + 1;
                    NEW.prev_hash := previous_hash;
                    NEW.entry_hash := eisc_audit_hash(NEW);

                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER audit_chain_insert
                BEFORE INSERT ON audit_event
                FOR EACH ROW
                EXECUTE FUNCTION eisc_chain_audit_event();

                CREATE FUNCTION eisc_verify_audit_chain()
                RETURNS boolean
                LANGUAGE sql
                STABLE
                SECURITY INVOKER
                SET search_path = pg_catalog, public
                AS $$
                    WITH ordered AS (
                        SELECT
                            a.sequence,
                            a.prev_hash,
                            a.entry_hash,
                            eisc_audit_hash(a) AS expected_hash,
                            row_number() OVER (
                                ORDER BY a.sequence) AS expected_sequence,
                            lag(a.entry_hash) OVER (
                                ORDER BY a.sequence) AS expected_previous
                        FROM audit_event a
                        WHERE a.agency_id =
                            current_setting('eisc.agency_id', true)
                    )
                    SELECT
                        nullif(current_setting(
                            'eisc.agency_id', true), '') IS NOT NULL
                        AND coalesce(bool_and(
                            sequence = expected_sequence
                            AND prev_hash IS NOT DISTINCT FROM
                                expected_previous
                            AND entry_hash = expected_hash
                        ), true)
                    FROM ordered;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION eisc_verify_audit_chain();
                DROP TRIGGER audit_chain_insert ON audit_event;
                DROP FUNCTION eisc_chain_audit_event();
                DROP FUNCTION eisc_audit_hash(audit_event);

                DO $$
                DECLARE
                    relation_name text;
                BEGIN
                    FOREACH relation_name IN ARRAY ARRAY[
                        'plan', 'authorization', 'consent',
                        'policy_rule', 'audit_event'
                    ]
                    LOOP
                        EXECUTE format(
                            'DROP TRIGGER history_no_update_delete ON %I',
                            relation_name);
                        EXECUTE format(
                            'DROP TRIGGER history_no_truncate ON %I',
                            relation_name);
                    END LOOP;

                    FOREACH relation_name IN ARRAY ARRAY[
                        'user_account', 'blob', 'plan', 'service',
                        'authorization', 'consent', 'assignment',
                        'policy_rule', 'billing_line', 'audit_event'
                    ]
                    LOOP
                        EXECUTE format(
                            'DROP POLICY tenant_scope ON %I',
                            relation_name);
                        EXECUTE format(
                            'ALTER TABLE %I DISABLE ROW LEVEL SECURITY',
                            relation_name);
                    END LOOP;
                END;
                $$;

                DROP FUNCTION eisc_reject_history_change();
                """);
        }
    }
}
