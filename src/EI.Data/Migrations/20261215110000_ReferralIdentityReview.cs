using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215110000_ReferralIdentityReview")]
public sealed class ReferralIdentityReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Same trusted offline evidence-registration boundary as the referral.
            -- Runtime can consume, never register or change an identity review.
            CREATE TABLE referral_identity_review (
                agency_id text NOT NULL,
                evidence_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                reviewer_id text NOT NULL,
                blob_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('verified','hold')),
                reviewed_name text NOT NULL CHECK (btrim(reviewed_name)<>''),
                reviewed_birth_date date NOT NULL,
                ei_number text,
                distinct_peers jsonb NOT NULL DEFAULT '{}'::jsonb
                    CHECK (jsonb_typeof(distinct_peers)='object'),
                finding text NOT NULL CHECK (length(btrim(finding)) BETWEEN 1 AND 4000),
                created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY(agency_id,evidence_id,version),
                FOREIGN KEY(agency_id,evidence_id) REFERENCES referral_admission_evidence(agency_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                CHECK ((decision='verified' AND ei_number IS NOT NULL
                    AND ei_number ~ '^[A-Z0-9][A-Z0-9-]{0,99}$')
                    OR (decision='hold' AND ei_number IS NULL AND distinct_peers='{}'::jsonb))
            );
            ALTER TABLE referral_admission_receipt ADD COLUMN identity_review_version integer;
            ALTER TABLE referral_admission_receipt ADD CONSTRAINT referral_receipt_identity_review_fk
                FOREIGN KEY(agency_id,evidence_id,identity_review_version)
                REFERENCES referral_identity_review(agency_id,evidence_id,version);
            ALTER TABLE referral_identity_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE referral_identity_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON referral_identity_review
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON referral_identity_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON referral_identity_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_referral_identity_review()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||NEW.agency_id,0));
                IF NEW.version<>(SELECT coalesce(max(version),0)+1 FROM referral_identity_review
                    WHERE agency_id=NEW.agency_id AND evidence_id=NEW.evidence_id)
                THEN RAISE EXCEPTION 'Exact identity review version required' USING ERRCODE='23514'; END IF;
                NEW.created_at=clock_timestamp();
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER referral_identity_review_version BEFORE INSERT ON referral_identity_review
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_referral_identity_review();

            CREATE FUNCTION eisc_referral_identity_number(p_evidence text)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT r.ei_number
                FROM referral_admission_evidence e
                JOIN person p ON p.agency_id=e.agency_id AND p.id=e.child_id
                JOIN LATERAL (SELECT * FROM referral_identity_review q
                    WHERE q.agency_id=e.agency_id AND q.evidence_id=e.id
                    ORDER BY q.version DESC LIMIT 1) r ON true
                JOIN user_account u ON u.agency_id=r.agency_id AND u.id=r.reviewer_id
                JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                WHERE e.agency_id=current_setting('eisc.agency_id',true) AND e.id=p_evidence
                  AND r.decision='verified' AND r.reviewer_id<>e.coordinator_id
                  AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                  AND 'supervisor'=ANY(u.roles)
                  AND b.bucket='originals' AND b.superseded_at IS NULL
                  AND p.kind='child' AND p.verified_identity AND p.birth_date<=e.referral_date
                  AND r.reviewed_birth_date=p.birth_date AND r.reviewed_name=p.display_name
                  AND NOT EXISTS (SELECT 1 FROM "case" c WHERE c.agency_id=e.agency_id
                      AND c.child_id=e.child_id AND c.status<>'closed')
                  -- An official number cannot be reassigned to another child,
                  -- even if that child's case is closed. A known number for
                  -- the same child cannot be changed by a new referral.
                  AND NOT EXISTS (SELECT 1 FROM "case" c WHERE c.agency_id=e.agency_id
                      AND ((c.child_id<>e.child_id AND upper(btrim(c.ei_number))=r.ei_number)
                       OR (c.child_id=e.child_id AND c.ei_number IS NOT NULL
                           AND upper(btrim(c.ei_number))<>r.ei_number)))
                  -- Competing pending reviews of the same official number
                  -- are held too; the first caller must not win a conflict.
                  AND NOT EXISTS (SELECT 1 FROM referral_admission_evidence other
                      JOIN LATERAL (SELECT q.ei_number,q.decision FROM referral_identity_review q
                          WHERE q.agency_id=other.agency_id AND q.evidence_id=other.id
                          ORDER BY q.version DESC LIMIT 1) latest ON true
                      WHERE other.agency_id=e.agency_id AND other.child_id<>e.child_id
                        AND latest.decision='verified' AND latest.ei_number=r.ei_number)
                  -- Every ambiguous peer must be explicitly distinguished in
                  -- the review and have a matching existing official number.
                  AND NOT EXISTS (SELECT 1 FROM person peer
                      WHERE peer.agency_id=p.agency_id AND peer.id<>p.id AND peer.kind='child'
                        AND peer.birth_date=p.birth_date
                        AND lower(btrim(peer.display_name))=lower(btrim(p.display_name))
                        AND NOT EXISTS (SELECT 1 FROM "case" c
                            WHERE c.agency_id=peer.agency_id AND c.child_id=peer.id
                              AND peer.verified_identity AND c.ei_number IS NOT NULL
                              AND upper(btrim(c.ei_number))=(r.distinct_peers->>peer.id)
                              AND upper(btrim(c.ei_number))<>r.ei_number
                              AND NOT EXISTS (SELECT 1 FROM "case" d
                                  WHERE d.agency_id=c.agency_id AND d.child_id=c.child_id
                                    AND d.ei_number IS NOT NULL
                                    AND upper(btrim(d.ei_number))<>upper(btrim(c.ei_number)))) )
                  AND NOT EXISTS (SELECT 1 FROM jsonb_object_keys(r.distinct_peers) k(id)
                      WHERE NOT EXISTS (SELECT 1 FROM person peer WHERE peer.agency_id=p.agency_id
                          AND peer.id=k.id AND peer.id<>p.id AND peer.kind='child'
                          AND peer.birth_date=p.birth_date
                          AND lower(btrim(peer.display_name))=lower(btrim(p.display_name))));
            $$;
            REVOKE ALL ON FUNCTION eisc_referral_identity_number(text) FROM PUBLIC;

            CREATE OR REPLACE FUNCTION eisc_referral_identity_clear(p_child text,p_referral date)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM referral_admission_evidence e
                    WHERE e.agency_id=current_setting('eisc.agency_id',true)
                      AND e.child_id=p_child AND e.referral_date=p_referral
                      AND eisc_referral_identity_number(e.id) IS NOT NULL);
            $$;

            CREATE OR REPLACE FUNCTION eisc_guard_referral_case()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                -- Bootstrap and privileged fixture preparation
                -- precede runtime role provisioning.
                -- PostgreSQL superusers satisfy role-membership
                -- checks even without an explicit role grant.
                -- Administrative seed and migration operations
                -- must remain distinct from application runtime.
                IF EXISTS (
                    SELECT 1
                    FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                THEN
                    RETURN NEW;
                END IF;

                -- Bootstrap-safe role lookup. Once provisioned,
                -- nonprivileged runtime members must satisfy all
                -- verified referral and assignment checks below.
                IF NOT COALESCE(
                    pg_has_role(
                        current_user,
                        to_regrole('eisc_runtime')::oid,
                        'MEMBER'),
                    false)
                THEN
                    RETURN NEW;
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM referral_admission_evidence e
                    JOIN referral_admission_receipt r
                      ON r.agency_id = e.agency_id
                     AND r.evidence_id = e.id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.id
                      AND e.child_id = NEW.child_id
                      AND e.referral_date = NEW.referral_date
                      AND e.coordinator_id =
                          NEW.assigned_coordinator_id
                      AND r.actor_id = e.coordinator_id
                      AND r.actor_id = NEW.created_by
                      AND r.created_at = NEW.created_at
                      AND NEW.status = 'open'
                      AND NEW.ei_number IS NOT NULL
                      AND NEW.ei_number = eisc_referral_identity_number(e.id)
                      AND r.identity_review_version=(SELECT max(q.version)
                          FROM referral_identity_review q WHERE q.agency_id=e.agency_id AND q.evidence_id=e.id)
                )
                THEN
                    RAISE EXCEPTION
                        'Exact verified referral required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION eisc_guard_referral_case()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                -- Bootstrap and privileged fixture preparation
                -- precede runtime role provisioning.
                -- PostgreSQL superusers satisfy role-membership
                -- checks even without an explicit role grant.
                -- Administrative seed and migration operations
                -- must remain distinct from application runtime.
                IF EXISTS (
                    SELECT 1
                    FROM pg_roles
                    WHERE rolname = current_user
                      AND rolsuper
                )
                THEN
                    RETURN NEW;
                END IF;

                -- Bootstrap-safe role lookup. Once provisioned,
                -- nonprivileged runtime members must satisfy all
                -- verified referral and assignment checks below.
                IF NOT COALESCE(
                    pg_has_role(
                        current_user,
                        to_regrole('eisc_runtime')::oid,
                        'MEMBER'),
                    false)
                THEN
                    RETURN NEW;
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM referral_admission_evidence e
                    JOIN referral_admission_receipt r
                      ON r.agency_id = e.agency_id
                     AND r.evidence_id = e.id
                    WHERE e.agency_id = NEW.agency_id
                      AND e.case_id = NEW.id
                      AND e.child_id = NEW.child_id
                      AND e.referral_date = NEW.referral_date
                      AND e.coordinator_id =
                          NEW.assigned_coordinator_id
                      AND r.actor_id = e.coordinator_id
                      AND r.actor_id = NEW.created_by
                      AND r.created_at = NEW.created_at
                      AND NEW.status = 'open'
                      AND NEW.ei_number IS NULL
                )
                THEN
                    RAISE EXCEPTION
                        'Exact verified referral required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;
            CREATE OR REPLACE FUNCTION eisc_referral_identity_clear(p_child text,p_referral date)
            RETURNS boolean LANGUAGE sql STABLE
            SET search_path=pg_catalog,public,pg_temp
            AS $$
                SELECT EXISTS (
                    SELECT 1 FROM public.person p
                    WHERE p.agency_id=current_setting('eisc.agency_id',true)
                      AND p.id=p_child AND p.kind='child' AND p.verified_identity
                      AND p.birth_date IS NOT NULL AND p.birth_date<=p_referral
                      AND NULLIF(btrim(p.display_name),'') IS NOT NULL
                      AND NOT EXISTS (
                          SELECT 1 FROM public."case" c
                          WHERE c.agency_id=p.agency_id AND c.child_id=p.id
                            AND c.status<>'closed')
                      AND NOT EXISTS (
                          SELECT 1 FROM public.person other
                          WHERE other.agency_id=p.agency_id AND other.id<>p.id
                            AND other.kind='child' AND other.birth_date=p.birth_date
                            AND lower(btrim(other.display_name))=lower(btrim(p.display_name)))
                );
            $$;
            DROP FUNCTION eisc_referral_identity_number(text);
            ALTER TABLE referral_admission_receipt DROP CONSTRAINT referral_receipt_identity_review_fk;
            ALTER TABLE referral_admission_receipt DROP COLUMN identity_review_version;
            DROP TABLE referral_identity_review;
            DROP FUNCTION eisc_guard_referral_identity_review();
            """);
    }
}
