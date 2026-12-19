using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215130000_ConsentCurrentAuthority")]
public sealed class ConsentCurrentAuthority : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Independently registering authority for a historical case enrolls
            -- that case in the new-grant boundary. Existing receipts are not altered.
            CREATE OR REPLACE FUNCTION eisc_requires_decision_authority(p_case text)
            RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM referral_admission_receipt r
                    JOIN referral_admission_evidence e ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                    WHERE e.agency_id=current_setting('eisc.agency_id',true) AND e.case_id=p_case)
                    OR EXISTS (SELECT 1 FROM decision_authority_review r
                        WHERE r.agency_id=current_setting('eisc.agency_id',true) AND r.case_id=p_case);
            $$;
            REVOKE ALL ON FUNCTION eisc_requires_decision_authority(text) FROM PUBLIC;

            CREATE FUNCTION eisc_consent_authority_status(p_case text,p_id text,p_version integer,
                p_actor text,p_role text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true);
                    now_at timestamptz:=clock_timestamp();
                    c consent%ROWTYPE;
                    bound integer;
            BEGIN
                -- No record existence, person identity or reviewer details for a
                -- caller without both the primary and the separate consent scope.
                IF p_role NOT IN ('coordinator','evaluator') OR NOT EXISTS (
                    SELECT 1 FROM user_account u WHERE u.agency_id=a AND u.id=p_actor
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL
                    AND u.totp_secret IS NOT NULL AND p_role=ANY(u.roles))
                    OR (SELECT count(DISTINCT s.scope) FROM assignment s
                        WHERE s.agency_id=a AND s.case_id=p_case AND s.agency_user_id=p_actor
                        AND s.role=p_role AND s.scope IN ('consents',
                            CASE WHEN p_role='coordinator' THEN 'events' ELSE 'evaluation' END)
                        AND s."start"<=now_at AND (s."end" IS NULL OR s."end">now_at))<>2
                THEN RETURN 'restricted'; END IF;

                SELECT * INTO c FROM consent s WHERE s.agency_id=a AND s.case_id=p_case
                    AND s.id=p_id AND s.version=p_version AND s.created_at<=now_at;
                IF NOT FOUND THEN RETURN 'review_required'; END IF;
                IF EXISTS (SELECT 1 FROM consent n WHERE n.agency_id=a AND n.id=c.id
                    AND n.version>c.version AND n.created_at<=now_at)
                THEN RETURN 'superseded'; END IF;
                IF c.revoked_at IS NOT NULL THEN RETURN 'withdrawn'; END IF;

                SELECT r.decision_authority_version INTO bound
                    FROM case_document_receipt r JOIN case_document_evidence e
                        ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                    JOIN blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                    WHERE r.agency_id=a AND r.case_id=c.case_id AND e.case_id=c.case_id
                        AND e.kind='consent' AND e.record_id=c.id AND e.version=c.version
                        AND r.actor_id=c.created_by AND r.created_at=c.created_at
                        AND r.created_at<=now_at AND e.payload=(to_jsonb(c)-ARRAY['agency_id','created_at','created_by'])
                        AND b.id=c.evidence_blob_id AND b.bucket='originals' AND b.superseded_at IS NULL;
                IF bound IS NULL THEN RETURN 'review_required'; END IF;
                -- Authority changes never silently rebind a historical consent.
                IF NOT EXISTS (SELECT 1 FROM decision_authority_review r
                    JOIN person p ON p.agency_id=r.agency_id AND p.id=r.person_id
                    JOIN user_account u ON u.agency_id=r.agency_id AND u.id=r.reviewer_id
                    JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                    JOIN service s ON s.agency_id=r.agency_id AND s.id=r.service_id
                    WHERE r.agency_id=a AND r.case_id=c.case_id AND r.person_id=c.signer_id
                        AND r.service_id=c.service_id AND r.purpose=c.purpose AND r.version=bound
                        AND r.decision='authorized' AND r.created_at<=c.created_at
                        AND r.effective_from<=c.signed_at AND c.signed_at<=now_at
                        AND (r.effective_to IS NULL OR r.effective_to>now_at)
                        AND p.verified_identity AND p.kind<>'child' AND s.case_id=c.case_id
                        AND r.reviewer_id<>c.created_by AND u.person_id<>c.signer_id
                        AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                        AND 'supervisor'=ANY(u.roles) AND b.bucket='originals' AND b.superseded_at IS NULL
                        AND EXISTS (SELECT 1 FROM assignment s2 WHERE s2.agency_id=a
                            AND s2.case_id=c.case_id AND s2.agency_user_id=r.reviewer_id
                            AND s2.role='supervisor' AND s2.scope='documents_review'
                            AND s2."start"<=now_at AND (s2."end" IS NULL OR s2."end">now_at))
                        AND NOT EXISTS (SELECT 1 FROM decision_authority_review n WHERE n.agency_id=a
                            AND n.case_id=r.case_id AND n.person_id=r.person_id AND n.service_id=r.service_id
                            AND n.purpose=r.purpose AND n.version>r.version AND n.created_at<=now_at))
                THEN RETURN 'review_required'; END IF;
                RETURN 'authority_current';
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_consent_authority_status(text,text,integer,text,text) FROM PUBLIC;

            -- The application checks the full transfer rules; the insert guard
            -- independently prevents recording a transfer without current authority.
            CREATE FUNCTION eisc_guard_transfer_authority()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF NEW.operation<>'record_packet_transfer' OR NOT eisc_is_application_runtime()
                THEN RETURN NEW; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||NEW.agency_id,0));
                IF (SELECT count(*) FROM consent c JOIN event v ON v.agency_id=c.agency_id
                    AND v.case_id=c.case_id AND v.id=NEW.event_id
                    WHERE c.agency_id=NEW.agency_id AND c.case_id=NEW.case_id
                    AND c.service_id=NEW.service_id AND c.purpose='cpse_transition'
                    AND c.signed_at<=v.bt_effective_at
                    AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                        WHERE f->>'id'='consent:'||c.id||':'||c.version::text)
                    AND eisc_consent_authority_status(c.case_id,c.id,c.version,NEW.actor_id,'coordinator')='authority_current')<>1
                THEN RAISE EXCEPTION 'Current verified decision authority required for transfer' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER completion_authority_guard BEFORE INSERT ON case_completion_action
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_transfer_authority();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER completion_authority_guard ON case_completion_action;
            DROP FUNCTION eisc_guard_transfer_authority();
            DROP FUNCTION eisc_consent_authority_status(text,text,integer,text,text);
            CREATE OR REPLACE FUNCTION eisc_requires_decision_authority(p_case text)
            RETURNS boolean LANGUAGE sql STABLE SECURITY INVOKER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT EXISTS (SELECT 1 FROM referral_admission_receipt r
                    JOIN referral_admission_evidence e ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                    WHERE e.agency_id=current_setting('eisc.agency_id',true) AND e.case_id=p_case);
            $$;
            GRANT EXECUTE ON FUNCTION eisc_requires_decision_authority(text) TO PUBLIC;
            """);
    }
}
