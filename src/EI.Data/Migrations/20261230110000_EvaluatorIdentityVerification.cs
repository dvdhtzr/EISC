using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an administrator record that they checked who an evaluator is. Reviewed
// evaluation teams accept only evaluators whose identity is verified.
[DbContext(typeof(EiscDbContext))]
[Migration("20261230110000_EvaluatorIdentityVerification")]
public sealed class EvaluatorIdentityVerification : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- Who checked an identity and how. The newest row for a person applies.
            CREATE TABLE identity_verification(
                sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                agency_id text NOT NULL,
                person_id text NOT NULL,
                actor_id text NOT NULL,
                verified boolean NOT NULL,
                basis text NOT NULL CHECK (length(basis) BETWEEN 10 AND 500),
                recorded_by text NOT NULL,
                recorded_at timestamptz NOT NULL,
                FOREIGN KEY(agency_id,person_id) REFERENCES person(agency_id,id),
                FOREIGN KEY(agency_id,actor_id) REFERENCES user_account(agency_id,id),
                FOREIGN KEY(agency_id,recorded_by) REFERENCES user_account(agency_id,id)
            );
            CREATE INDEX identity_verification_person ON identity_verification(agency_id,person_id,sequence);
            ALTER TABLE identity_verification ENABLE ROW LEVEL SECURITY;
            ALTER TABLE identity_verification FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_scope ON identity_verification
                USING (agency_id=current_setting('eisc.agency_id',true))
                WITH CHECK (agency_id=current_setting('eisc.agency_id',true));
            CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON identity_verification
                FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change();
            CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON identity_verification
                FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change();
            REVOKE ALL ON identity_verification FROM PUBLIC;

            CREATE OR REPLACE FUNCTION eisc_account_view(p_agency text)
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
                        AND c.assigned_coordinator_id=u.id AND c.status='open'),
                    'identity',jsonb_build_object('verified',p.verified_identity,'checkedBy',i.recorded_by,
                        'checkedAt',i.recorded_at,'basis',i.basis)) ORDER BY u.username),'[]'::jsonb))
                FROM public.user_account u
                JOIN public.person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                LEFT JOIN public.account_setup s ON s.agency_id=u.agency_id AND s.actor_id=u.id
                LEFT JOIN LATERAL (SELECT * FROM public.identity_verification x WHERE x.agency_id=u.agency_id
                    AND x.person_id=u.person_id ORDER BY x.sequence DESC LIMIT 1) i ON true
                -- Workflow identities are not people and are not managed here.
                WHERE u.agency_id=p_agency AND NOT EXISTS (
                    SELECT 1 FROM unnest(u.roles) r WHERE NOT public.eisc_account_role_allowed(r));
            $$;

            -- p_verified=false withdraws a verification that was recorded by mistake.
            CREATE FUNCTION eisc_account_verify_identity(p_actor text,p_target text,p_verified boolean,p_basis text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_case_access_admin(p_actor); u public.user_account%ROWTYPE;
                p public.person%ROWTYPE; v_basis text:=btrim(p_basis);
            BEGIN
                IF p_verified IS NULL OR v_basis IS NULL OR length(v_basis) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid identity check' USING ERRCODE='22023'; END IF;
                u:=public.eisc_account_target(a,p_actor,p_target);
                SELECT * INTO p FROM public.person WHERE agency_id=a AND id=u.person_id FOR UPDATE;
                IF p.kind<>'staff' OR NOT 'evaluator'=ANY(u.roles) OR p.verified_identity=p_verified
                THEN RAISE EXCEPTION 'Identity check not applicable' USING ERRCODE='23514'; END IF;
                UPDATE public.person SET verified_identity=p_verified WHERE agency_id=a AND id=p.id;
                INSERT INTO public.identity_verification(agency_id,person_id,actor_id,verified,basis,recorded_by,recorded_at)
                VALUES(a,p.id,u.id,p_verified,v_basis,p_actor,clock_timestamp());
                PERFORM public.eisc_account_audit(a,p_actor,'administration',
                    CASE WHEN p_verified THEN 'account_identity_verified' ELSE 'account_identity_withdrawn' END,u.id,
                    jsonb_build_object('person',p.id,'basis',v_basis));
                RETURN public.eisc_account_view(a);
            END;
            $$;
            REVOKE ALL ON FUNCTION eisc_account_verify_identity(text,text,boolean,text) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Identity verification history must be retained.");
}
