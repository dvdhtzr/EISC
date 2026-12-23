using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an administrator manage accounts. The administrator never receives a
// usable credential: the account holder replaces the temporary password and
// enrolls their own authenticator before the account becomes active.
[DbContext(typeof(EiscDbContext))]
[Migration("20261223100000_AccountAdministration")]
public sealed class AccountAdministration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- At most one open setup for each account. The audit history, not
            -- this table, records what happened.
            CREATE TABLE account_setup(
                agency_id text NOT NULL,
                actor_id text NOT NULL,
                temporary_hash text NOT NULL CHECK (temporary_hash LIKE '$argon2id$%'),
                issued_by text NOT NULL,
                issued_at timestamptz NOT NULL,
                expires_at timestamptz NOT NULL CHECK (expires_at>issued_at),
                challenge_hash text CHECK (challenge_hash ~ '^[0-9a-f]{64}$'),
                challenge_expires_at timestamptz,
                pending_secret text CHECK (pending_secret LIKE 'totp-v1:%'),
                PRIMARY KEY(agency_id,actor_id),
                UNIQUE(agency_id,challenge_hash),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,issued_by) REFERENCES user_account(agency_id,id),
                CHECK (num_nulls(challenge_hash,challenge_expires_at,pending_secret) IN (0,3))
            );
            ALTER TABLE account_setup ENABLE ROW LEVEL SECURITY;
            ALTER TABLE account_setup FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON account_setup
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            REVOKE ALL ON account_setup FROM PUBLIC;

            CREATE FUNCTION eisc_account_audit(p_agency text,p_actor text,p_purpose text,p_action text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,p_purpose,p_action,'user_account',
                    p_target,clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;

            CREATE FUNCTION eisc_account_role_allowed(p_role text)
            RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog,pg_temp AS $$
                SELECT coalesce(p_role IN ('admin','coordinator','evaluator','supervisor','biller','privacy_lead'),false);
            $$;

            CREATE FUNCTION eisc_account_view(p_agency text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('agencyId',p_agency,'accounts',coalesce(jsonb_agg(jsonb_build_object(
                    'accountId',u.id,'username',u.username,'roles',u.roles,'createdAt',u.created_at,'disabledAt',u.disabled_at,
                    'status',CASE WHEN u.disabled_at IS NULL THEN 'active'
                        WHEN s.expires_at>clock_timestamp() THEN 'awaiting_setup'
                        WHEN s.expires_at IS NOT NULL THEN 'setup_expired'
                        WHEN u.argon2_hash IS NULL OR u.totp_secret IS NULL THEN 'no_credentials' ELSE 'disabled' END,
                    'setupExpiresAt',s.expires_at,
                    'activeSessions',(SELECT count(*) FROM public.browser_session b WHERE b.agency_id=u.agency_id
                        AND b.actor_id=u.id AND b.revoked_at IS NULL AND b.absolute_expires_at>clock_timestamp()
                        AND b.last_seen_at+interval '30 minutes'>clock_timestamp()),
                    'openCases',(SELECT count(*) FROM public."case" c WHERE c.agency_id=u.agency_id
                        AND c.assigned_coordinator_id=u.id AND c.status='open')) ORDER BY u.username),'[]'::jsonb))
                FROM public.user_account u
                LEFT JOIN public.account_setup s ON s.agency_id=u.agency_id AND s.actor_id=u.id
                -- Workflow identities are not people and are not managed here.
                WHERE u.agency_id=p_agency AND NOT EXISTS (
                    SELECT 1 FROM unnest(u.roles) r WHERE NOT public.eisc_account_role_allowed(r));
            $$;

            -- Locks and returns an account that p_actor may change.
            CREATE FUNCTION eisc_account_target(p_agency text,p_actor text,p_target text)
            RETURNS public.user_account LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE u public.user_account%ROWTYPE;
            BEGIN
                SELECT * INTO u FROM public.user_account WHERE agency_id=p_agency AND id=p_target FOR UPDATE;
                IF NOT FOUND OR EXISTS (SELECT 1 FROM unnest(u.roles) r WHERE NOT public.eisc_account_role_allowed(r))
                THEN RAISE EXCEPTION 'Account unavailable' USING ERRCODE='42501'; END IF;
                -- Administrators cannot change their own access, so one active administrator always remains.
                IF u.person_id=(SELECT person_id FROM public.user_account WHERE agency_id=p_agency AND id=p_actor)
                THEN RAISE EXCEPTION 'Independent administrator required' USING ERRCODE='42501'; END IF;
                RETURN u;
            END;
            $$;

            CREATE FUNCTION eisc_account_open_setup(p_agency text,p_actor text,p_target text,p_temporary_hash text)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.account_setup(agency_id,actor_id,temporary_hash,issued_by,issued_at,expires_at)
                SELECT p_agency,p_target,p_temporary_hash,p_actor,t,t+interval '24 hours' FROM (SELECT clock_timestamp() t) x
                ON CONFLICT (agency_id,actor_id) DO UPDATE SET temporary_hash=excluded.temporary_hash,
                    issued_by=excluded.issued_by,issued_at=excluded.issued_at,expires_at=excluded.expires_at,
                    challenge_hash=NULL,challenge_expires_at=NULL,pending_secret=NULL;
            $$;

            CREATE FUNCTION eisc_account_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN RETURN public.eisc_account_view(public.eisc_case_access_admin(p_actor)); END;
            $$;

            CREATE FUNCTION eisc_account_history(p_actor text,p_before bigint)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); result jsonb;
            BEGIN
                SELECT jsonb_build_object('entries',coalesce(jsonb_agg(jsonb_build_object('sequence',e.sequence,'at',e."at",
                    'actorId',e.actor_id,'action',e.action,'targetKind',e.target_kind,'targetId',e.target_id,
                    'recordedBy',e.created_by) ORDER BY e.sequence DESC),'[]'::jsonb)) INTO result
                FROM (SELECT * FROM public.audit_event WHERE agency_id=a
                    AND target_kind IN ('user_account','case_assignment','emergency_grant') AND purpose<>'authentication'
                    AND (p_before IS NULL OR sequence<p_before) ORDER BY sequence DESC LIMIT 50) e;
                RETURN result;
            END;
            $$;

            CREATE FUNCTION eisc_account_create(p_actor text,p_target text,p_username text,p_role text,p_temporary_hash text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz:=clock_timestamp(); v_person text;
            BEGIN
                IF NOT public.eisc_account_role_allowed(p_role)
                    OR coalesce(p_target,'') !~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'
                    OR coalesce(p_username,'') !~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'
                THEN RAISE EXCEPTION 'Invalid account' USING ERRCODE='22023'; END IF;
                v_person:='AUTH-PERSON-'||p_target;
                IF EXISTS (SELECT 1 FROM public.user_account WHERE agency_id=a AND (id=p_target OR username=p_username))
                    OR EXISTS (SELECT 1 FROM public.person WHERE agency_id=a AND id=v_person)
                THEN RAISE EXCEPTION 'Account already exists' USING ERRCODE='23505'; END IF;

                INSERT INTO public.person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
                VALUES(a,v_person,'staff',false,p_username,p_actor,v_now);
                INSERT INTO public.user_account(agency_id,id,person_id,username,roles,disabled_at,created_by,created_at)
                VALUES(a,p_target,v_person,p_username,ARRAY[p_role],v_now,p_actor,v_now);
                PERFORM public.eisc_account_open_setup(a,p_actor,p_target,p_temporary_hash);
                PERFORM public.eisc_account_audit(a,p_actor,'administration','account_created',p_target,
                    jsonb_build_object('username',p_username,'role',p_role));
                RETURN public.eisc_account_view(a);
            END;
            $$;

            CREATE FUNCTION eisc_account_reset(p_actor text,p_target text,p_temporary_hash text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); u public.user_account%ROWTYPE;
            BEGIN
                u:=public.eisc_account_target(a,p_actor,p_target);
                -- Existing triggers end sessions, challenges, coverage and emergency grants.
                UPDATE public.user_account SET argon2_hash=NULL,totp_secret=NULL,
                    disabled_at=coalesce(disabled_at,clock_timestamp()) WHERE agency_id=a AND id=u.id;
                PERFORM public.eisc_account_open_setup(a,p_actor,u.id,p_temporary_hash);
                PERFORM public.eisc_account_audit(a,p_actor,'administration','account_credentials_reset',u.id,'{}');
                RETURN public.eisc_account_view(a);
            END;
            $$;

            CREATE FUNCTION eisc_account_set_disabled(p_actor text,p_target text,p_disabled boolean)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); u public.user_account%ROWTYPE; v_cancelled integer:=0;
            BEGIN
                IF p_disabled IS NULL THEN RAISE EXCEPTION 'Invalid account status' USING ERRCODE='22023'; END IF;
                u:=public.eisc_account_target(a,p_actor,p_target);
                IF p_disabled THEN
                    DELETE FROM public.account_setup WHERE agency_id=a AND actor_id=u.id;
                    GET DIAGNOSTICS v_cancelled=ROW_COUNT;
                ELSIF u.argon2_hash IS NULL OR u.totp_secret IS NULL THEN
                    RAISE EXCEPTION 'Account setup required' USING ERRCODE='23514';
                END IF;
                IF (u.disabled_at IS NOT NULL)<>p_disabled OR v_cancelled>0 THEN
                    UPDATE public.user_account SET disabled_at=CASE WHEN p_disabled
                        THEN coalesce(disabled_at,clock_timestamp()) END WHERE agency_id=a AND id=u.id;
                    PERFORM public.eisc_account_audit(a,p_actor,'administration',
                        CASE WHEN p_disabled THEN 'account_disabled' ELSE 'account_enabled' END,u.id,'{}');
                END IF;
                RETURN public.eisc_account_view(a);
            END;
            $$;

            CREATE FUNCTION eisc_account_set_role(p_actor text,p_target text,p_role text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); u public.user_account%ROWTYPE;
            BEGIN
                IF NOT public.eisc_account_role_allowed(p_role)
                THEN RAISE EXCEPTION 'Invalid account role' USING ERRCODE='22023'; END IF;
                u:=public.eisc_account_target(a,p_actor,p_target);
                IF u.roles IS DISTINCT FROM ARRAY[p_role] THEN
                    -- Work must be handed over first, or cases would lose their coordinator or reviewer.
                    IF EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.agency_user_id=u.id
                            AND (x."end" IS NULL OR x."end">clock_timestamp()))
                        OR EXISTS (SELECT 1 FROM public."case" c WHERE c.agency_id=a
                            AND c.assigned_coordinator_id=u.id AND c.status='open')
                    THEN RAISE EXCEPTION 'Current case assignments' USING ERRCODE='23514'; END IF;
                    UPDATE public.user_account SET roles=ARRAY[p_role] WHERE agency_id=a AND id=u.id;
                    PERFORM public.eisc_account_audit(a,p_actor,'administration','account_role_changed',u.id,
                        jsonb_build_object('from',u.roles,'to',p_role));
                END IF;
                RETURN public.eisc_account_view(a);
            END;
            $$;

            CREATE FUNCTION eisc_account_end_sessions(p_actor text,p_target text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); u public.user_account%ROWTYPE; v_ended integer;
            BEGIN
                u:=public.eisc_account_target(a,p_actor,p_target);
                UPDATE public.browser_auth_challenge SET consumed_at=greatest(clock_timestamp(),created_at)
                    WHERE agency_id=a AND actor_id=u.id AND consumed_at IS NULL;
                UPDATE public.browser_session SET revoked_at=greatest(clock_timestamp(),created_at)
                    WHERE agency_id=a AND actor_id=u.id AND revoked_at IS NULL;
                GET DIAGNOSTICS v_ended=ROW_COUNT;
                PERFORM public.eisc_account_audit(a,p_actor,'administration','account_sessions_ended',u.id,
                    jsonb_build_object('ended',v_ended));
                RETURN public.eisc_account_view(a);
            END;
            $$;

            -- Called for the account holder, who proved the temporary password and an authenticator code.
            CREATE FUNCTION eisc_account_complete_setup(p_challenge_hash text,p_password_hash text)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=current_setting('eisc.agency_id',true); s public.account_setup%ROWTYPE;
            BEGIN
                IF coalesce(a,'')='' OR p_password_hash IS NULL OR p_password_hash NOT LIKE '$argon2id$%'
                THEN RAISE EXCEPTION 'Invalid account setup' USING ERRCODE='22023'; END IF;
                DELETE FROM public.account_setup WHERE agency_id=a AND challenge_hash=p_challenge_hash
                    AND challenge_expires_at>clock_timestamp() AND expires_at>clock_timestamp() RETURNING * INTO s;
                IF NOT FOUND THEN RETURN false; END IF;
                UPDATE public.user_account SET argon2_hash=p_password_hash,totp_secret=s.pending_secret,disabled_at=NULL
                    WHERE agency_id=a AND id=s.actor_id;
                PERFORM public.eisc_account_audit(a,s.actor_id,'account_setup','account_setup_completed',s.actor_id,'{}');
                RETURN true;
            END;
            $$;

            REVOKE ALL ON FUNCTION eisc_account_audit(text,text,text,text,text,jsonb),eisc_account_role_allowed(text),
                eisc_account_view(text),eisc_account_target(text,text,text),eisc_account_open_setup(text,text,text,text),
                eisc_account_list(text),eisc_account_history(text,bigint),eisc_account_create(text,text,text,text,text),
                eisc_account_reset(text,text,text),eisc_account_set_disabled(text,text,boolean),
                eisc_account_set_role(text,text,text),eisc_account_end_sessions(text,text),
                eisc_account_complete_setup(text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP FUNCTION eisc_account_complete_setup(text,text);
            DROP FUNCTION eisc_account_end_sessions(text,text);
            DROP FUNCTION eisc_account_set_role(text,text,text);
            DROP FUNCTION eisc_account_set_disabled(text,text,boolean);
            DROP FUNCTION eisc_account_reset(text,text,text);
            DROP FUNCTION eisc_account_create(text,text,text,text,text);
            DROP FUNCTION eisc_account_history(text,bigint);
            DROP FUNCTION eisc_account_list(text);
            DROP FUNCTION eisc_account_open_setup(text,text,text,text);
            DROP FUNCTION eisc_account_target(text,text,text);
            DROP FUNCTION eisc_account_view(text);
            DROP FUNCTION eisc_account_role_allowed(text);
            DROP FUNCTION eisc_account_audit(text,text,text,text,text,jsonb);
            DROP TABLE account_setup;
            """);
}
