using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class RevenuePersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE revenue_evidence (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                event_id text NULL,
                source_blob_id text NOT NULL,
                kind text NOT NULL,
                payload jsonb NOT NULL,
                effective_at timestamptz NOT NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,case_id,service_id)
                    REFERENCES service(
                        agency_id,case_id,id),

                FOREIGN KEY (
                    agency_id,case_id,event_id)
                    REFERENCES event(
                        agency_id,case_id,id),

                FOREIGN KEY (
                    agency_id,source_blob_id)
                    REFERENCES blob(
                        agency_id,id),

                FOREIGN KEY (
                    agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                CHECK (kind IN (
                    'interval',
                    'allocation',
                    'duplicate_resolution',
                    'eligibility',
                    'submission',
                    'payment',
                    'correction',
                    'opening_balance')),

                CHECK (jsonb_typeof(payload) = 'object'),
                CHECK (effective_at <= created_at)
            );

            CREATE TABLE revenue_line (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                child_id text NOT NULL,
                service_id text NOT NULL,
                authorization_id text NOT NULL,
                authorization_version integer NOT NULL,
                service_date date NOT NULL,
                policy_id text NOT NULL,
                policy_version integer NOT NULL,
                rate_id text NOT NULL,
                rate_version integer NOT NULL,
                previous_line_id text NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,case_id,service_id)
                    REFERENCES service(
                        agency_id,case_id,id),

                FOREIGN KEY (
                    agency_id,child_id)
                    REFERENCES person(
                        agency_id,id),

                FOREIGN KEY (
                    agency_id,service_id,
                    authorization_id,authorization_version)
                    REFERENCES "authorization"(
                        agency_id,service_id,id,version),

                FOREIGN KEY (
                    agency_id,policy_id,policy_version)
                    REFERENCES policy_rule(
                        agency_id,id,version),

                FOREIGN KEY (
                    agency_id,rate_id,rate_version)
                    REFERENCES policy_rule(
                        agency_id,id,version),

                FOREIGN KEY (
                    agency_id,case_id,service_id,
                    previous_line_id)
                    REFERENCES revenue_line(
                        agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                CHECK (authorization_version >= 1),
                CHECK (policy_version >= 1),
                CHECK (rate_version >= 1),

                CHECK (
                    previous_line_id IS NULL
                    OR previous_line_id <> id)
            );

            -- This milestone handles service-coordination billing.
            -- One original calculation per child and local day.
            -- Corrections have their own identities and lineage.
            CREATE UNIQUE INDEX revenue_one_original_day
                ON revenue_line (
                    agency_id,child_id,service_date)
                WHERE previous_line_id IS NULL;

            CREATE UNIQUE INDEX revenue_one_successor
                ON revenue_line (
                    agency_id,previous_line_id)
                WHERE previous_line_id IS NOT NULL;

            CREATE INDEX revenue_authorization_lookup
                ON revenue_line (
                    agency_id,authorization_id,
                    authorization_version);

            CREATE TABLE revenue_revision (
                agency_id text NOT NULL,
                line_id text NOT NULL,
                revision integer NOT NULL,
                state text NOT NULL,
                operation text NOT NULL,
                units integer NULL,
                amount numeric(18,2) NULL,
                paid_amount numeric(18,2) NOT NULL,
                input_json jsonb NOT NULL,
                result_json jsonb NOT NULL,
                effective_at timestamptz NOT NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (
                    agency_id,line_id,revision),

                FOREIGN KEY (agency_id,line_id)
                    REFERENCES revenue_line(
                        agency_id,id),

                FOREIGN KEY (agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                CHECK (revision >= 1),

                CHECK (state IN (
                    'Calculated',
                    'Held',
                    'Validated',
                    'Released',
                    'Submitted',
                    'RemittanceRecorded',
                    'Reconciled',
                    'ReconciliationReview',
                    'CorrectionReview')),

                CHECK (length(trim(operation)) > 0),

                CHECK (units IS NULL OR units >= 0),
                CHECK (amount IS NULL OR amount >= 0),
                CHECK (paid_amount >= 0),

                CHECK (jsonb_typeof(input_json) = 'object'),
                CHECK (jsonb_typeof(result_json) = 'object'),
                CHECK (effective_at <= created_at)
            );

            CREATE TABLE revenue_request (
                agency_id text NOT NULL,
                id text NOT NULL,
                actor_id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                line_id text NOT NULL,
                result_revision integer NOT NULL,
                idempotency_key text NOT NULL,
                request_hash text NOT NULL,
                outcome text NOT NULL,
                result_json jsonb NOT NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (agency_id,id),

                UNIQUE (
                    agency_id,actor_id,idempotency_key),

                FOREIGN KEY (
                    agency_id,actor_id)
                    REFERENCES user_account(
                        agency_id,id),

                FOREIGN KEY (
                    agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                FOREIGN KEY (
                    agency_id,case_id,service_id,line_id)
                    REFERENCES revenue_line(
                        agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,line_id,result_revision)
                    REFERENCES revenue_revision(
                        agency_id,line_id,revision),

                CHECK (
                    length(trim(idempotency_key))
                        BETWEEN 1 AND 200),

                CHECK (
                    request_hash ~ '^[0-9a-f]{64}$'),

                CHECK (outcome IN (
                    'Applied',
                    'Replay',
                    'ReviewRequired')),

                CHECK (jsonb_typeof(result_json) = 'object')
            );

            CREATE TABLE revenue_payment (
                agency_id text NOT NULL,
                remittance_id text NOT NULL,
                case_id text NOT NULL,
                service_id text NOT NULL,
                line_id text NOT NULL,
                revision integer NOT NULL,
                submission_id text NOT NULL,
                evidence_id text NOT NULL,
                amount numeric(18,2) NOT NULL,
                effective_at timestamptz NOT NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (
                    agency_id,remittance_id),

                FOREIGN KEY (
                    agency_id,case_id,service_id,line_id)
                    REFERENCES revenue_line(
                        agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,line_id,revision)
                    REFERENCES revenue_revision(
                        agency_id,line_id,revision),

                FOREIGN KEY (
                    agency_id,case_id,service_id,evidence_id)
                    REFERENCES revenue_evidence(
                        agency_id,case_id,service_id,id),

                FOREIGN KEY (
                    agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                UNIQUE (
                    agency_id,line_id,revision),

                CHECK (length(trim(remittance_id)) > 0),
                CHECK (length(trim(submission_id)) > 0),
                CHECK (amount >= 0),
                CHECK (effective_at <= created_at)
            );

            CREATE TABLE revenue_unit_consumption (
                agency_id text NOT NULL,
                line_id text NOT NULL,
                revision integer NOT NULL,
                units integer NOT NULL,
                created_at timestamptz NOT NULL,
                created_by text NOT NULL,

                PRIMARY KEY (
                    agency_id,line_id),

                FOREIGN KEY (
                    agency_id,line_id,revision)
                    REFERENCES revenue_revision(
                        agency_id,line_id,revision),

                FOREIGN KEY (
                    agency_id,created_by)
                    REFERENCES user_account(
                        agency_id,id),

                CHECK (units > 0)
            );

            -- Every new financial table is tenant-scoped
            -- and append-only, including evidence and receipts.
            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'revenue_evidence',
                    'revenue_line',
                    'revenue_revision',
                    'revenue_request',
                    'revenue_payment',
                    'revenue_unit_consumption'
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
                         USING (
                            agency_id = current_setting(
                                ''eisc.agency_id'', true))
                         WITH CHECK (
                            agency_id = current_setting(
                                ''eisc.agency_id'', true))',
                        relation_name);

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

            -- Protect existing M2 billing history.
            CREATE TRIGGER history_no_update_delete
                BEFORE UPDATE OR DELETE ON billing_line
                FOR EACH ROW EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE TRIGGER history_no_truncate
                BEFORE TRUNCATE ON billing_line
                FOR EACH STATEMENT EXECUTE FUNCTION
                eisc_reject_history_change();

            CREATE FUNCTION eisc_validate_revenue_line()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            DECLARE
                prior revenue_line%ROWTYPE;
            BEGIN
                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:' || NEW.agency_id, 0));

                IF NOT EXISTS (
                    SELECT 1
                    FROM "case" c
                    WHERE c.agency_id = NEW.agency_id
                      AND c.id = NEW.case_id
                      AND c.child_id = NEW.child_id
                ) THEN
                    RAISE EXCEPTION 'Revenue child binding mismatch'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM service s
                    WHERE s.agency_id = NEW.agency_id
                      AND s.case_id = NEW.case_id
                      AND s.id = NEW.service_id
                      AND s.discipline = 'service_coordination'
                ) THEN
                    RAISE EXCEPTION 'Revenue service mismatch'
                        USING ERRCODE = '23514';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM billing_line b
                    WHERE b.agency_id = NEW.agency_id
                      AND b.id = NEW.id
                ) THEN
                    RAISE EXCEPTION 'Existing billing identity'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW.previous_line_id IS NULL THEN
                    IF EXISTS (
                        SELECT 1
                        FROM billing_line b
                        JOIN "case" c
                          ON c.agency_id = b.agency_id
                         AND c.id = b.case_id
                        JOIN service s
                          ON s.agency_id = b.agency_id
                         AND s.id = b.service_id
                        WHERE b.agency_id = NEW.agency_id
                          AND c.child_id = NEW.child_id
                          AND s.discipline = 'service_coordination'
                          AND b.service_date = NEW.service_date
                          AND (
                              b.submission_id IS NOT NULL
                              OR b.paid_amount IS NOT NULL)
                    ) THEN
                        RAISE EXCEPTION
                            'Existing financial history requires review'
                            USING ERRCODE = '23514';
                    END IF;

                    RETURN NEW;
                END IF;

                SELECT *
                  INTO prior
                  FROM revenue_line
                 WHERE agency_id = NEW.agency_id
                   AND id = NEW.previous_line_id;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Missing correction predecessor'
                        USING ERRCODE = '23503';
                END IF;

                IF ROW(
                    prior.case_id,
                    prior.child_id,
                    prior.service_id,
                    prior.service_date,
                    prior.authorization_id,
                    prior.authorization_version,
                    prior.policy_id,
                    prior.policy_version,
                    prior.rate_id,
                    prior.rate_version
                ) IS DISTINCT FROM ROW(
                    NEW.case_id,
                    NEW.child_id,
                    NEW.service_id,
                    NEW.service_date,
                    NEW.authorization_id,
                    NEW.authorization_version,
                    NEW.policy_id,
                    NEW.policy_version,
                    NEW.rate_id,
                    NEW.rate_version
                ) THEN
                    RAISE EXCEPTION 'Correction binding mismatch'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER revenue_line_binding
                BEFORE INSERT ON revenue_line
                FOR EACH ROW EXECUTE FUNCTION
                eisc_validate_revenue_line();

            CREATE FUNCTION eisc_validate_revenue_revision()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            DECLARE
                last_revision integer;
                last_known timestamptz;
                predecessor text;
            BEGIN
                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:' || NEW.agency_id, 0));

                SELECT revision, created_at
                  INTO last_revision, last_known
                  FROM revenue_revision
                 WHERE agency_id = NEW.agency_id
                   AND line_id = NEW.line_id
                 ORDER BY revision DESC
                 LIMIT 1;

                IF NEW.revision <>
                    coalesce(last_revision, 0) + 1
                THEN
                    RAISE EXCEPTION 'Revenue revision conflict'
                        USING ERRCODE = '23514';
                END IF;

                IF last_known IS NOT NULL
                   AND NEW.created_at < last_known
                THEN
                    RAISE EXCEPTION 'Revenue chronology conflict'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW.revision = 1 THEN
                    SELECT previous_line_id
                      INTO predecessor
                      FROM revenue_line
                     WHERE agency_id = NEW.agency_id
                       AND id = NEW.line_id;

                    IF (
                        predecessor IS NULL
                        AND NEW.state <> 'Calculated'
                    ) OR (
                        predecessor IS NOT NULL
                        AND NEW.state <> 'CorrectionReview'
                    ) THEN
                        RAISE EXCEPTION 'Invalid initial revenue state'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER revenue_revision_order
                BEFORE INSERT ON revenue_revision
                FOR EACH ROW EXECUTE FUNCTION
                eisc_validate_revenue_revision();

            CREATE FUNCTION eisc_validate_unit_consumption()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            DECLARE
                target revenue_line%ROWTYPE;
                capacity integer;
                consumed bigint;
                revision_units integer;
                revision_state text;
            BEGIN
                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:' || NEW.agency_id, 0));

                SELECT *
                  INTO target
                  FROM revenue_line
                 WHERE agency_id = NEW.agency_id
                   AND id = NEW.line_id;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Revenue line not visible'
                        USING ERRCODE = '23503';
                END IF;

                IF target.previous_line_id IS NOT NULL THEN
                    RAISE EXCEPTION
                        'Correction review cannot consume units'
                        USING ERRCODE = '23514';
                END IF;

                SELECT units,state
                  INTO revision_units,revision_state
                  FROM revenue_revision
                 WHERE agency_id = NEW.agency_id
                   AND line_id = NEW.line_id
                   AND revision = NEW.revision;

                IF revision_state IS DISTINCT FROM 'Submitted'
                   OR revision_units IS DISTINCT FROM NEW.units
                THEN
                    RAISE EXCEPTION
                        'Consumption requires matching submission'
                        USING ERRCODE = '23514';
                END IF;

                SELECT balance_units
                  INTO capacity
                  FROM "authorization"
                 WHERE agency_id = target.agency_id
                   AND id = target.authorization_id
                   AND version = target.authorization_version
                   AND service_id = target.service_id
                   AND target.service_date
                       BETWEEN start_date AND end_date;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Authorization not applicable'
                        USING ERRCODE = '23514';
                END IF;

                -- Do not guess whether a historical balance
                -- already incorporates earlier financial records.
                IF EXISTS (
                    SELECT 1 FROM billing_line b
                    WHERE b.agency_id = target.agency_id
                      AND b.authorization_id =
                          target.authorization_id
                      AND b.authorization_version =
                          target.authorization_version
                      AND (
                          b.submission_id IS NOT NULL
                          OR b.paid_amount IS NOT NULL)
                      AND NOT EXISTS (
                          SELECT 1 FROM revenue_line r
                          WHERE r.agency_id = b.agency_id
                            AND r.id = b.id)
                ) THEN
                    RAISE EXCEPTION
                        'Legacy authorization balance requires reconciliation'
                        USING ERRCODE = '23514';
                END IF;

                SELECT coalesce(sum(u.units),0)
                  INTO consumed
                  FROM revenue_unit_consumption u
                  JOIN revenue_line r
                    ON r.agency_id = u.agency_id
                   AND r.id = u.line_id
                 WHERE r.agency_id = target.agency_id
                   AND r.authorization_id =
                       target.authorization_id
                   AND r.authorization_version =
                       target.authorization_version;

                IF consumed + NEW.units > capacity THEN
                    RAISE EXCEPTION
                        'Authorization balance exceeded'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER revenue_consumption_guard
                BEFORE INSERT ON revenue_unit_consumption
                FOR EACH ROW EXECUTE FUNCTION
                eisc_validate_unit_consumption();

            CREATE FUNCTION eisc_validate_revenue_payment()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:' || NEW.agency_id, 0));

                IF NOT EXISTS (
                    SELECT 1
                    FROM revenue_revision r
                    WHERE r.agency_id = NEW.agency_id
                      AND r.line_id = NEW.line_id
                      AND r.revision = NEW.revision
                      AND r.state = 'RemittanceRecorded'
                ) THEN
                    RAISE EXCEPTION 'Invalid payment revision'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM revenue_evidence e
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.case_id
                      AND e.service_id = NEW.service_id
                      AND e.id = NEW.evidence_id
                      AND e.kind = 'payment'
                ) THEN
                    RAISE EXCEPTION 'Payment evidence mismatch'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER revenue_payment_guard
                BEFORE INSERT ON revenue_payment
                FOR EACH ROW EXECUTE FUNCTION
                eisc_validate_revenue_payment();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE revenue_unit_consumption;
            DROP TABLE revenue_payment;
            DROP TABLE revenue_request;
            DROP TABLE revenue_revision;
            DROP TABLE revenue_line;
            DROP TABLE revenue_evidence;

            DROP FUNCTION eisc_validate_revenue_payment();
            DROP FUNCTION eisc_validate_unit_consumption();
            DROP FUNCTION eisc_validate_revenue_revision();
            DROP FUNCTION eisc_validate_revenue_line();

            DROP TRIGGER history_no_update_delete
                ON billing_line;

            DROP TRIGGER history_no_truncate
                ON billing_line;
            """);
    }
}
