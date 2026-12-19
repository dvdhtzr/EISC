using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215180000_CombinedIntakeMilestones")]
public sealed class CombinedIntakeMilestones : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- A private transactional uniqueness index over immutable closure receipts.
            -- Ordinary evidence remains exclusive; only contact and appointment may share.
            CREATE TABLE task_close_event_claim (
                agency_id text NOT NULL, event_id text NOT NULL,
                ordinary_receipt_id text, contact_receipt_id text, appointment_receipt_id text,
                PRIMARY KEY(agency_id,event_id),
                FOREIGN KEY(agency_id,ordinary_receipt_id) REFERENCES task_close_receipt(agency_id,id) DEFERRABLE INITIALLY DEFERRED,
                FOREIGN KEY(agency_id,contact_receipt_id) REFERENCES task_close_receipt(agency_id,id) DEFERRABLE INITIALLY DEFERRED,
                FOREIGN KEY(agency_id,appointment_receipt_id) REFERENCES task_close_receipt(agency_id,id) DEFERRABLE INITIALLY DEFERRED,
                CHECK ((ordinary_receipt_id IS NOT NULL AND contact_receipt_id IS NULL AND appointment_receipt_id IS NULL)
                    OR (ordinary_receipt_id IS NULL AND (contact_receipt_id IS NOT NULL OR appointment_receipt_id IS NOT NULL)))
            );
            -- Never silently backfill an RLS-filtered subset of existing receipts.
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname=current_user AND (rolsuper OR rolbypassrls))
                THEN RAISE EXCEPTION 'Privileged migration required for complete closure claim backfill'; END IF;
            END;
            $$;
            INSERT INTO task_close_event_claim(agency_id,event_id,ordinary_receipt_id,contact_receipt_id,appointment_receipt_id)
            SELECT r.agency_id,r.event_id,
                CASE WHEN t.kind NOT IN ('initial_contact','initial_appointment') THEN r.id END,
                CASE WHEN t.kind='initial_contact' THEN r.id END,
                CASE WHEN t.kind='initial_appointment' THEN r.id END
            FROM task_close_receipt r JOIN task t ON t.agency_id=r.agency_id AND t.id=r.task_id;

            ALTER TABLE task_close_event_claim ENABLE ROW LEVEL SECURITY;
            ALTER TABLE task_close_event_claim FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON task_close_event_claim
                USING(agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK(agency_id=current_setting('eisc.agency_id',true));
            REVOKE ALL ON task_close_event_claim FROM PUBLIC;

            CREATE FUNCTION eisc_claim_task_close_event()
            RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE task_kind text; claimed integer;
            BEGIN
                IF NEW.agency_id IS DISTINCT FROM current_setting('eisc.agency_id',true)
                THEN RAISE EXCEPTION 'Closure agency mismatch' USING ERRCODE='42501'; END IF;
                SELECT t.kind INTO task_kind FROM public.task t WHERE t.agency_id=NEW.agency_id
                    AND t.case_id=NEW.case_id AND t.id=NEW.task_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Exact closure task required' USING ERRCODE='23514'; END IF;

                INSERT INTO public.task_close_event_claim AS c
                    (agency_id,event_id,ordinary_receipt_id,contact_receipt_id,appointment_receipt_id)
                VALUES(NEW.agency_id,NEW.event_id,
                    CASE WHEN task_kind NOT IN ('initial_contact','initial_appointment') THEN NEW.id END,
                    CASE WHEN task_kind='initial_contact' THEN NEW.id END,
                    CASE WHEN task_kind='initial_appointment' THEN NEW.id END)
                ON CONFLICT(agency_id,event_id) DO UPDATE SET
                    contact_receipt_id=coalesce(c.contact_receipt_id,excluded.contact_receipt_id),
                    appointment_receipt_id=coalesce(c.appointment_receipt_id,excluded.appointment_receipt_id)
                WHERE c.ordinary_receipt_id IS NULL AND excluded.ordinary_receipt_id IS NULL
                    AND (c.contact_receipt_id IS NULL OR excluded.contact_receipt_id IS NULL)
                    AND (c.appointment_receipt_id IS NULL OR excluded.appointment_receipt_id IS NULL)
                RETURNING 1 INTO claimed;
                IF NOT FOUND THEN RAISE EXCEPTION 'Completion event slot already consumed' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_claim_task_close_event() FROM PUBLIC;
            CREATE TRIGGER task_close_event_claim_guard BEFORE INSERT ON task_close_receipt
                FOR EACH ROW EXECUTE FUNCTION eisc_claim_task_close_event();
            ALTER TABLE task_close_receipt DROP CONSTRAINT task_close_receipt_agency_id_event_id_key;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Combined milestone closure history must be retained.");
}
