using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EI.Data.Migrations;

public partial class AdministrativeIdentityFunctions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION eisc_admin_create_account(
                p_agency text, p_actor text, p_target text, p_username text,
                p_role text, p_argon2_hash text, p_totp_secret text)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=public AS $$
            BEGIN
                PERFORM set_config('eisc.agency_id',p_agency,false);
                IF NOT EXISTS (SELECT 1 FROM user_account WHERE agency_id=p_agency AND id=p_actor AND 'admin'=ANY(roles) AND disabled_at IS NULL)
                   OR p_role NOT IN ('admin','coordinator','evaluator','supervisor','biller','privacy_lead')
                   OR p_target !~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'
                   OR p_username !~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'
                THEN RAISE EXCEPTION 'administration not authorized or invalid account' USING ERRCODE='42501'; END IF;
                IF EXISTS (SELECT 1 FROM user_account WHERE agency_id=p_agency AND (id=p_target OR username=p_username)) THEN RETURN false; END IF;
                INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
                VALUES(p_agency,'AUTH-PERSON-'||p_target,'staff',false,p_username,p_actor,clock_timestamp());
                INSERT INTO user_account(agency_id,id,person_id,username,argon2_hash,totp_secret,roles,created_by,created_at)
                VALUES(p_agency,p_target,'AUTH-PERSON-'||p_target,p_username,p_argon2_hash,p_totp_secret,ARRAY[p_role],p_actor,clock_timestamp());
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,md5(random()::text||clock_timestamp()::text),p_actor,'administration','browser_account_provisioned','user_account',p_target,clock_timestamp(),encode(sha256(convert_to(p_target||p_username,'UTF8')),'hex'),p_actor,clock_timestamp());
                RETURN true;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_admin_reenroll_account(
                p_agency text, p_actor text, p_target text, p_username text,
                p_argon2_hash text, p_totp_secret text)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=public AS $$
            BEGIN
                PERFORM set_config('eisc.agency_id',p_agency,false);
                IF NOT EXISTS (SELECT 1 FROM user_account WHERE agency_id=p_agency AND id=p_actor AND 'admin'=ANY(roles) AND disabled_at IS NULL)
                THEN RAISE EXCEPTION 'administration not authorized' USING ERRCODE='42501'; END IF;
                UPDATE user_account SET argon2_hash=p_argon2_hash,totp_secret=p_totp_secret,disabled_at=NULL
                WHERE agency_id=p_agency AND id=p_target AND username=p_username;
                IF NOT FOUND THEN RETURN false; END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,md5(random()::text||clock_timestamp()::text),p_actor,'administration','browser_credentials_reenrolled','user_account',p_target,clock_timestamp(),encode(sha256(convert_to(p_target||p_username,'UTF8')),'hex'),p_actor,clock_timestamp());
                RETURN true;
            END $$;

            REVOKE ALL ON FUNCTION eisc_admin_create_account(text,text,text,text,text,text,text) FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_admin_reenroll_account(text,text,text,text,text,text) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION eisc_admin_create_account(text,text,text,text,text,text,text), eisc_admin_reenroll_account(text,text,text,text,text,text) TO eisc_runtime;

            CREATE OR REPLACE FUNCTION eisc_admin_set_disabled(
                p_agency text, p_actor text, p_target text, p_disabled boolean)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=public AS $$
            BEGIN
                PERFORM set_config('eisc.agency_id',p_agency,false);
                IF current_setting('eisc.agency_id',true) IS DISTINCT FROM p_agency
                   OR NOT EXISTS (SELECT 1 FROM user_account WHERE agency_id=p_agency AND id=p_actor AND 'admin'=ANY(roles) AND disabled_at IS NULL)
                THEN RAISE EXCEPTION 'administration not authorized' USING ERRCODE='42501'; END IF;
                UPDATE user_account SET disabled_at=CASE WHEN p_disabled THEN COALESCE(disabled_at,clock_timestamp()) ELSE NULL END
                WHERE agency_id=p_agency AND id=p_target;
                IF NOT FOUND THEN RETURN false; END IF;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,md5(random()::text||clock_timestamp()::text),p_actor,'administration','account_enabled_disabled','user_account',p_target,clock_timestamp(),encode(sha256(convert_to(p_target||p_disabled::text,'UTF8')),'hex'),p_actor,clock_timestamp());
                RETURN true;
            END $$;

            CREATE OR REPLACE FUNCTION eisc_admin_revoke_sessions(
                p_agency text, p_actor text, p_target text)
            RETURNS integer LANGUAGE plpgsql SECURITY DEFINER SET search_path=public AS $$
            DECLARE n integer;
            BEGIN
                PERFORM set_config('eisc.agency_id',p_agency,false);
                IF current_setting('eisc.agency_id',true) IS DISTINCT FROM p_agency
                   OR NOT EXISTS (SELECT 1 FROM user_account WHERE agency_id=p_agency AND id=p_actor AND 'admin'=ANY(roles) AND disabled_at IS NULL)
                THEN RAISE EXCEPTION 'administration not authorized' USING ERRCODE='42501'; END IF;
                UPDATE browser_session SET revoked_at=clock_timestamp() WHERE agency_id=p_agency AND actor_id=p_target AND revoked_at IS NULL;
                GET DIAGNOSTICS n = ROW_COUNT;
                INSERT INTO audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,md5(random()::text||clock_timestamp()::text),p_actor,'administration','sessions_revoked','user_account',p_target,clock_timestamp(),encode(sha256(convert_to(p_target||n::text,'UTF8')),'hex'),p_actor,clock_timestamp());
                RETURN n;
            END $$;
            REVOKE ALL ON FUNCTION eisc_admin_set_disabled(text,text,text,boolean) FROM PUBLIC;
            REVOKE ALL ON FUNCTION eisc_admin_revoke_sessions(text,text,text) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION eisc_admin_set_disabled(text,text,text,boolean), eisc_admin_revoke_sessions(text,text,text) TO eisc_runtime;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP FUNCTION eisc_admin_set_disabled(text,text,text,boolean); DROP FUNCTION eisc_admin_revoke_sessions(text,text,text);");
}
