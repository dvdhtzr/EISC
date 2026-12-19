using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215100000_ReferralIdentityGuard")]
public sealed class ReferralIdentityGuard : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_referral_identity_clear(p_child text,p_referral date)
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
            REVOKE ALL ON FUNCTION eisc_referral_identity_clear(text,date) FROM PUBLIC;

            CREATE FUNCTION eisc_guard_referral_identity()
            RETURNS trigger LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF NOT eisc_is_application_runtime() THEN RETURN NEW; END IF;
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||NEW.agency_id,0));
                IF NEW.agency_id IS DISTINCT FROM current_setting('eisc.agency_id',true)
                    OR NOT eisc_referral_identity_clear(NEW.child_id,NEW.referral_date)
                THEN
                    RAISE EXCEPTION 'Referral identity requires independent resolution'
                        USING ERRCODE='23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER referral_identity_guard BEFORE INSERT ON "case"
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_referral_identity();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER referral_identity_guard ON "case";
            DROP FUNCTION eisc_guard_referral_identity();
            DROP FUNCTION eisc_referral_identity_clear(text,date);
            """);
    }
}
