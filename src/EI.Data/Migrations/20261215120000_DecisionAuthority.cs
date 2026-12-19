using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215120000_DecisionAuthority")]
public sealed class DecisionAuthority : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE decision_authority_review (
                agency_id text NOT NULL,
                case_id text NOT NULL,
                person_id text NOT NULL,
                service_id text NOT NULL,
                purpose text NOT NULL CHECK (length(btrim(purpose)) BETWEEN 1 AND 200),
                version integer NOT NULL CHECK (version>0),
                relationship text NOT NULL CHECK (relationship IN
                    ('parent','guardian','foster_caregiver','other_caregiver','authorized_representative','unknown')),
                decision text NOT NULL CHECK (decision IN ('authorized','hold','revoked')),
                effective_from timestamptz NOT NULL,
                effective_to timestamptz,
                reviewer_id text NOT NULL,
                blob_id text NOT NULL,
                finding text NOT NULL CHECK (length(btrim(finding)) BETWEEN 1 AND 4000),
                created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY(agency_id,case_id,person_id,service_id,purpose,version),
                FOREIGN KEY(agency_id,case_id) REFERENCES "case"(agency_id,id),
                FOREIGN KEY(agency_id,person_id) REFERENCES person(agency_id,id),
                FOREIGN KEY(agency_id,service_id) REFERENCES service(agency_id,id),
                FOREIGN KEY(agency_id,reviewer_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                CHECK (effective_to IS NULL OR effective_to>effective_from),
                CHECK (decision<>'authorized' OR relationship<>'unknown')
            );
            ALTER TABLE decision_authority_review ENABLE ROW LEVEL SECURITY;
            ALTER TABLE decision_authority_review FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON decision_authority_review
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON decision_authority_review
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON decision_authority_review
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();

            CREATE FUNCTION eisc_guard_decision_authority_review()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||NEW.agency_id,0));
                NEW.created_at=clock_timestamp();
                IF NEW.version<>(SELECT coalesce(max(version),0)+1 FROM decision_authority_review r
                    WHERE r.agency_id=NEW.agency_id AND r.case_id=NEW.case_id AND r.person_id=NEW.person_id
                      AND r.service_id=NEW.service_id AND r.purpose=NEW.purpose)
                    OR NOT EXISTS (SELECT 1 FROM service s WHERE s.agency_id=NEW.agency_id
                        AND s.id=NEW.service_id AND s.case_id=NEW.case_id)
                    OR NOT EXISTS (SELECT 1 FROM person p WHERE p.agency_id=NEW.agency_id
                        AND p.id=NEW.person_id AND p.verified_identity AND p.kind<>'child')
                    OR NOT EXISTS (SELECT 1 FROM user_account u JOIN assignment a
                        ON a.agency_id=u.agency_id AND a.agency_user_id=u.id
                        WHERE u.agency_id=NEW.agency_id AND u.id=NEW.reviewer_id
                        AND u.person_id<>NEW.person_id AND u.disabled_at IS NULL
                        AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                        AND 'supervisor'=ANY(u.roles) AND a.case_id=NEW.case_id
                        AND a.role='supervisor' AND a.scope='documents_review'
                        AND a."start"<=NEW.created_at AND (a."end" IS NULL OR a."end">NEW.created_at))
                    OR NOT EXISTS (SELECT 1 FROM blob b WHERE b.agency_id=NEW.agency_id
                        AND b.id=NEW.blob_id AND b.bucket='originals' AND b.superseded_at IS NULL)
                THEN RAISE EXCEPTION 'Independent case decision-authority evidence required' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER decision_authority_review_guard BEFORE INSERT ON decision_authority_review
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_decision_authority_review();

            -- Only newly admitted referrals are gated in this increment. Historical
            -- cases need an explicit evidence reconciliation, not inferred authority.
            CREATE FUNCTION eisc_requires_decision_authority(p_case text)
            RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM referral_admission_receipt r
                    JOIN referral_admission_evidence e ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                    WHERE e.agency_id=current_setting('eisc.agency_id',true) AND e.case_id=p_case);
            $$;
            CREATE FUNCTION eisc_decision_authority_version(p_case text,p_person text,p_service text,
                p_purpose text,p_signed timestamptz,p_known timestamptz,p_actor text)
            RETURNS integer LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT r.version FROM (SELECT * FROM decision_authority_review q
                    WHERE q.agency_id=current_setting('eisc.agency_id',true) AND q.case_id=p_case
                      AND q.person_id=p_person AND q.service_id=p_service AND q.purpose=p_purpose
                      AND q.created_at<=p_known ORDER BY q.version DESC LIMIT 1) r
                JOIN person p ON p.agency_id=r.agency_id AND p.id=r.person_id
                JOIN user_account u ON u.agency_id=r.agency_id AND u.id=r.reviewer_id
                JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                WHERE r.decision='authorized' AND p.verified_identity AND p.kind<>'child'
                  AND p_signed<=p_known AND r.effective_from<=p_signed
                  AND (r.effective_to IS NULL OR r.effective_to>p_known)
                  AND r.reviewer_id<>p_actor AND u.person_id<>p_person AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND 'supervisor'=ANY(u.roles)
                  AND b.bucket='originals' AND b.superseded_at IS NULL
                  AND EXISTS (SELECT 1 FROM user_account actor
                      WHERE actor.agency_id=r.agency_id AND actor.id=p_actor
                      AND actor.disabled_at IS NULL AND actor.argon2_hash IS NOT NULL
                      AND actor.totp_secret IS NOT NULL AND 'coordinator'=ANY(actor.roles))
                  AND (SELECT count(DISTINCT a.scope) FROM assignment a WHERE a.agency_id=r.agency_id
                      AND a.case_id=r.case_id AND a.agency_user_id=p_actor AND a.role='coordinator'
                      AND a.scope IN ('events','consents') AND a."start"<=p_known
                      AND (a."end" IS NULL OR a."end">p_known))=2
                  AND EXISTS (SELECT 1 FROM assignment a WHERE a.agency_id=r.agency_id
                      AND a.case_id=r.case_id AND a.agency_user_id=r.reviewer_id
                      AND a.role='supervisor' AND a.scope='documents_review'
                      AND a."start"<=p_known AND (a."end" IS NULL OR a."end">p_known));
            $$;
            REVOKE ALL ON FUNCTION eisc_decision_authority_version(text,text,text,text,timestamptz,timestamptz,text) FROM PUBLIC;
            ALTER TABLE case_document_receipt ADD COLUMN decision_authority_version integer
                CHECK (decision_authority_version>0);

            CREATE FUNCTION eisc_guard_consent_authority()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v integer; now_at timestamptz;
            BEGIN
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolsuper)
                    OR NOT coalesce(pg_has_role(current_user,to_regrole('eisc_runtime')::oid,'MEMBER'),false)
                THEN RETURN NEW; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||NEW.agency_id,0));
                IF NOT eisc_requires_decision_authority(NEW.case_id) THEN RETURN NEW; END IF;
                now_at=clock_timestamp();
                IF NEW.revoked_at IS NOT NULL THEN
                    -- A withdrawal is not a new grant. It may only narrow the exact latest consent.
                    IF NEW.revoked_at>now_at OR NOT EXISTS (SELECT 1 FROM consent c
                        WHERE c.agency_id=NEW.agency_id AND c.case_id=NEW.case_id AND c.id=NEW.id
                        AND c.version=NEW.version-1 AND c.revoked_at IS NULL AND c.signer_id=NEW.signer_id
                        AND c.service_id=NEW.service_id AND c.purpose=NEW.purpose AND c.signed_at=NEW.signed_at
                        AND c.recipients=NEW.recipients AND c.fields=NEW.fields AND c.channel=NEW.channel
                        AND NOT EXISTS (SELECT 1 FROM consent newer WHERE newer.agency_id=c.agency_id
                            AND newer.id=c.id AND newer.version>c.version))
                    THEN RAISE EXCEPTION 'Exact consent withdrawal required' USING ERRCODE='23514'; END IF;
                    RETURN NEW;
                END IF;
                v=eisc_decision_authority_version(NEW.case_id,NEW.signer_id,NEW.service_id,
                    NEW.purpose,NEW.signed_at,now_at,NEW.created_by);
                IF v IS NULL OR NOT EXISTS (SELECT 1 FROM case_document_receipt r
                    JOIN case_document_evidence e ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                    WHERE e.agency_id=NEW.agency_id AND e.case_id=NEW.case_id AND e.kind='consent'
                      AND e.record_id=NEW.id AND e.version=NEW.version AND r.case_id=NEW.case_id
                      AND r.actor_id=NEW.created_by AND r.created_at=NEW.created_at
                      AND r.decision_authority_version=v)
                THEN RAISE EXCEPTION 'Verified decision authority required' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER decision_authority_guard BEFORE INSERT ON consent
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_consent_authority();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER decision_authority_guard ON consent;
            DROP FUNCTION eisc_guard_consent_authority();
            ALTER TABLE case_document_receipt DROP COLUMN decision_authority_version;
            DROP FUNCTION eisc_decision_authority_version(text,text,text,text,timestamptz,timestamptz,text);
            DROP FUNCTION eisc_requires_decision_authority(text);
            DROP TABLE decision_authority_review;
            DROP FUNCTION eisc_guard_decision_authority_review();
            """);
    }
}
