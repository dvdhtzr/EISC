using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an administrator grant and end the three case assignments that closing
// needs. The runtime still cannot write any other assignment.
[DbContext(typeof(EiscDbContext))]
[Migration("20261222130000_CaseAccessAdministration")]
public sealed class CaseAccessAdministration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION eisc_case_access_view(p_agency text,p_case text,p_now timestamptz)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT jsonb_build_object('caseId',c.id,'status',c.status,'coordinatorId',c.assigned_coordinator_id,
                    'assignments',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',a.id,'accountId',a.agency_user_id,
                            'scope',a.scope,'startedAt',a."start",'endsAt',a."end",'approverId',a.approver_id)
                            ORDER BY a.scope,a."start",a.id),'[]'::jsonb)
                        FROM public.assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                          AND (a.role,a.scope) IN (('coordinator','transition'),('coordinator','staffing'),
                              ('supervisor','documents_review'))
                          AND a."start"<=p_now AND (a."end" IS NULL OR a."end">p_now)),
                    'reviewers',(SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb)
                        FROM public.user_account u
                        JOIN public.user_account owner ON owner.agency_id=u.agency_id AND owner.id=c.assigned_coordinator_id
                        WHERE u.agency_id=c.agency_id AND u.disabled_at IS NULL AND 'supervisor'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.person_id<>owner.person_id
                          AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=c.agency_id
                            AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role='coordinator'
                            AND (x."end" IS NULL OR x."end">p_now))))
                FROM public."case" c WHERE c.agency_id=p_agency AND c.id=p_case;
            $$;

            CREATE FUNCTION eisc_case_access_admin(p_actor text)
            RETURNS text LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_actor AND u.disabled_at IS NULL
                    AND 'admin'=ANY(u.roles) AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current administrator required' USING ERRCODE='42501'; END IF;
                RETURN a;
            END;
            $$;

            CREATE FUNCTION eisc_case_access_audit(p_agency text,p_actor text,p_action text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'administration',p_action,'case_assignment',
                    p_target,clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;

            CREATE FUNCTION eisc_case_access_read(p_actor text,p_case text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); result jsonb;
            BEGIN
                result:=public.eisc_case_access_view(a,p_case,clock_timestamp());
                IF result IS NULL THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_read',p_case,result);
                RETURN result;
            END;
            $$;

            CREATE FUNCTION eisc_case_access_grant(p_actor text,p_case text,p_id text,p_scope text,p_account text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; v_role text;
                c public."case"%ROWTYPE; retained public.assignment%ROWTYPE; assignment_key text;
            BEGIN
                v_role:=CASE WHEN p_scope IN ('transition','staffing') THEN 'coordinator'
                    WHEN p_scope='documents_review' THEN 'supervisor' END;
                IF v_role IS NULL OR p_id IS NULL OR p_id !~ '^[0-9a-f]{32}$'
                THEN RAISE EXCEPTION 'Unsupported case assignment' USING ERRCODE='22023'; END IF;
                assignment_key:='access-'||p_id;
                SELECT * INTO c FROM public."case" WHERE agency_id=a AND id=p_case FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case unavailable' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.user_account WHERE agency_id=a
                    AND id IN (p_actor,p_account,c.assigned_coordinator_id) FOR SHARE;
                PERFORM 1 FROM public.assignment WHERE agency_id=a AND case_id=p_case FOR SHARE;
                v_now:=clock_timestamp();

                -- An exact retry changes nothing, even after the assignment was ended.
                SELECT * INTO retained FROM public.assignment WHERE agency_id=a AND id=assignment_key;
                IF FOUND THEN
                    IF ROW(retained.case_id,retained.agency_user_id,retained.scope,retained.approver_id)
                        IS DISTINCT FROM ROW(p_case,p_account,p_scope,p_actor)
                    THEN RAISE EXCEPTION 'Conflicting case assignment request' USING ERRCODE='23505'; END IF;
                    RETURN public.eisc_case_access_view(a,p_case,v_now);
                END IF;

                IF c.status<>'open' THEN RAISE EXCEPTION 'Open case required' USING ERRCODE='23514'; END IF;
                -- Nobody approves their own access, and a coordinator cannot choose their own reviewer.
                IF EXISTS (SELECT 1 FROM public.user_account issuer JOIN public.user_account other
                    ON other.agency_id=issuer.agency_id AND other.person_id=issuer.person_id
                    WHERE issuer.agency_id=a AND issuer.id=p_actor AND other.id IN (p_account,c.assigned_coordinator_id))
                THEN RAISE EXCEPTION 'Independent administrator required' USING ERRCODE='42501'; END IF;
                IF v_role='supervisor' AND NOT coalesce(
                        public.eisc_case_access_view(a,p_case,v_now)->'reviewers' ? p_account,false)
                    OR v_role='coordinator' AND NOT EXISTS (SELECT 1 FROM public.user_account u
                        JOIN public.assignment e ON e.agency_id=u.agency_id AND e.agency_user_id=u.id AND e.case_id=p_case
                            AND e.role='coordinator' AND e.scope='events' AND e."start"<=v_now
                            AND (e."end" IS NULL OR e."end">v_now)
                        WHERE u.agency_id=a AND u.id=p_account AND u.id=c.assigned_coordinator_id
                          AND u.disabled_at IS NULL AND 'coordinator'=ANY(u.roles)
                          AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL)
                THEN RAISE EXCEPTION 'Eligible account required' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=a AND x.case_id=p_case
                    AND x.agency_user_id=p_account AND x.role=v_role AND x.scope=p_scope
                    AND (x."end" IS NULL OR x."end">v_now))
                THEN RAISE EXCEPTION 'Assignment already current' USING ERRCODE='23505'; END IF;

                INSERT INTO public.assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES(a,assignment_key,p_case,p_account,v_role,p_scope,v_now,p_actor,p_actor,v_now);
                PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_granted',assignment_key,
                    jsonb_build_object('case',p_case,'account',p_account,'role',v_role,'scope',p_scope));
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $$;

            CREATE FUNCTION eisc_case_access_end(p_actor text,p_case text,p_assignment text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); v_now timestamptz; x public.assignment%ROWTYPE;
            BEGIN
                SELECT * INTO x FROM public.assignment WHERE agency_id=a AND case_id=p_case AND id=p_assignment
                    AND (role,scope) IN (('coordinator','transition'),('coordinator','staffing'),
                        ('supervisor','documents_review')) FOR UPDATE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Case assignment unavailable' USING ERRCODE='42501'; END IF;
                v_now:=clock_timestamp();
                IF x."start">v_now THEN RAISE EXCEPTION 'Current assignment required' USING ERRCODE='23514'; END IF;
                IF x."end" IS NULL OR x."end">v_now THEN
                    UPDATE public.assignment SET "end"=v_now WHERE agency_id=a AND id=x.id;
                    PERFORM public.eisc_case_access_audit(a,p_actor,'case_access_ended',x.id,
                        jsonb_build_object('case',p_case,'account',x.agency_user_id,'role',x.role,'scope',x.scope));
                END IF;
                RETURN public.eisc_case_access_view(a,p_case,clock_timestamp());
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_case_access_view(text,text,timestamptz),eisc_case_access_admin(text),
                eisc_case_access_audit(text,text,text,text,jsonb),eisc_case_access_read(text,text),
                eisc_case_access_grant(text,text,text,text,text),eisc_case_access_end(text,text,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP FUNCTION eisc_case_access_end(text,text,text);
            DROP FUNCTION eisc_case_access_grant(text,text,text,text,text);
            DROP FUNCTION eisc_case_access_read(text,text);
            DROP FUNCTION eisc_case_access_audit(text,text,text,text,jsonb);
            DROP FUNCTION eisc_case_access_admin(text);
            DROP FUNCTION eisc_case_access_view(text,text,timestamptz);
            """);
}
