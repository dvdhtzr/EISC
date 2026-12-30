using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets an administrator or supervisor propose a policy value, and a supervisor
// who is another person approve it. Only an approval adds a policy_rule version.
[DbContext(typeof(EiscDbContext))]
[Migration("20261230160000_PolicyValueApproval")]
public sealed class PolicyValueApproval : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE policy_proposal(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                rule_id text NOT NULL,
                -- The newest version when this was proposed, or 0 for a new rule.
                base_version integer NOT NULL CHECK (base_version>=0),
                jurisdiction text NOT NULL,
                activity text NOT NULL,
                source_doc_id text NOT NULL CHECK (length(source_doc_id) BETWEEN 1 AND 200),
                section text NOT NULL CHECK (length(section) BETWEEN 1 AND 200),
                effective_from date NOT NULL,
                effective_to date CHECK (effective_to>=effective_from),
                rule_json jsonb NOT NULL CHECK (jsonb_typeof(rule_json)='object'),
                basis text NOT NULL CHECK (basis IN ('invented','agency_approved')),
                proposed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,proposed_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE policy_proposal_decision(
                agency_id text NOT NULL,
                proposal_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('approved','declined','withdrawn')),
                reason text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
                rule_version integer,
                decided_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,proposal_id),
                CHECK ((decision='approved')=(rule_version IS NOT NULL)),
                FOREIGN KEY(agency_id,proposal_id) REFERENCES policy_proposal(agency_id,id),
                FOREIGN KEY(agency_id,decided_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['policy_proposal','policy_proposal_decision'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
                    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
                    EXECUTE format('CREATE POLICY tenant_scope ON %I USING (agency_id=current_setting(''eisc.agency_id'',true))
                        WITH CHECK (agency_id=current_setting(''eisc.agency_id'',true))',t);
                    EXECUTE format('CREATE TRIGGER history_no_update_delete BEFORE UPDATE OR DELETE ON %I
                        FOR EACH ROW EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('CREATE TRIGGER history_no_truncate BEFORE TRUNCATE ON %I
                        FOR EACH STATEMENT EXECUTE FUNCTION eisc_reject_history_change()',t);
                    EXECUTE format('REVOKE ALL ON %I FROM PUBLIC',t);
                END LOOP;
            END $$;

            -- The person behind a current account that has one of these roles.
            CREATE FUNCTION eisc_policy_person(p_agency text,p_actor text,p_roles text[])
            RETURNS text LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_person text;
            BEGIN
                SELECT u.person_id INTO v_person FROM public.user_account u
                    WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL AND u.roles && p_roles
                      AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current policy role required' USING ERRCODE='42501'; END IF;
                RETURN v_person;
            END $$;

            -- EISC needs exactly one rule for an activity and date. Signing systems
            -- are separate values, so there it is one rule for each system.
            CREATE FUNCTION eisc_policy_check(p public.policy_proposal)
            RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.policy_rule r WHERE r.agency_id=p.agency_id AND r.id=p.rule_id
                    AND (r.activity<>p.activity OR r.rule_json->'system' IS DISTINCT FROM p.rule_json->'system'))
                THEN RAISE EXCEPTION 'policy_rule_id_used' USING ERRCODE='23514'; END IF;
                IF p.base_version<>(SELECT coalesce(max(r.version),0) FROM public.policy_rule r
                    WHERE r.agency_id=p.agency_id AND r.id=p.rule_id)
                THEN RAISE EXCEPTION 'policy_value_changed' USING ERRCODE='23514'; END IF;
                IF EXISTS (SELECT 1 FROM public.policy_rule r WHERE r.agency_id=p.agency_id AND r.activity=p.activity
                    AND r.id<>p.rule_id AND r.rule_json->'system' IS NOT DISTINCT FROM p.rule_json->'system'
                    AND daterange(r.effective_from,r.effective_to,'[]') && daterange(p.effective_from,p.effective_to,'[]'))
                THEN RAISE EXCEPTION 'policy_period_overlaps' USING ERRCODE='23514'; END IF;
            END $$;

            CREATE FUNCTION eisc_policy_audit(p_agency text,p_actor text,p_action text,p_target text,p_detail jsonb)
            RETURNS void LANGUAGE sql SET search_path=pg_catalog,public,pg_temp AS $$
                INSERT INTO public.audit_event(agency_id,id,actor_id,purpose,action,target_kind,target_id,"at",request_hash,created_by,created_at)
                VALUES(p_agency,replace(gen_random_uuid()::text,'-',''),p_actor,'administration',p_action,'policy_proposal',
                    p_target,clock_timestamp(),encode(sha256(convert_to(p_detail::text,'UTF8')),'hex'),p_actor,clock_timestamp());
            $$;

            CREATE FUNCTION eisc_policy_view(p_agency text,p_actor text)
            RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                WITH today AS (SELECT (clock_timestamp() AT TIME ZONE a.iana_tz)::date AS d FROM public.agency a WHERE a.id=p_agency),
                me AS (SELECT u.person_id,u.roles FROM public.user_account u WHERE u.agency_id=p_agency AND u.id=p_actor),
                proposal AS (
                    SELECT p.*,d.decision,d.reason,d.rule_version,d.decided_by,d.created_at AS decided_at,
                        jsonb_build_object('id',p.id,'ruleId',p.rule_id,'baseVersion',p.base_version,'jurisdiction',p.jurisdiction,
                            'activity',p.activity,'source',p.source_doc_id,'section',p.section,'effectiveFrom',p.effective_from,
                            'effectiveTo',p.effective_to,'value',p.rule_json,'basis',p.basis,'proposedBy',p.proposed_by,
                            'proposedAt',p.created_at) AS shown
                    FROM public.policy_proposal p LEFT JOIN public.policy_proposal_decision d
                        ON d.agency_id=p.agency_id AND d.proposal_id=p.id
                    WHERE p.agency_id=p_agency
                )
                SELECT jsonb_build_object('today',(SELECT d FROM today),
                    'rules',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'version',r.version,'jurisdiction',r.jurisdiction,
                            'activity',r.activity,'source',r.source_doc_id,'section',r.section,'effectiveFrom',r.effective_from,
                            'effectiveTo',r.effective_to,'value',r.rule_json,'createdBy',r.created_by,'createdAt',r.created_at,
                            'basis',p.basis,'proposedBy',p.proposed_by,'reason',p.reason,
                            -- The newest version that covers a day applies on that day.
                            'status',CASE
                                WHEN today.d BETWEEN r.effective_from AND coalesce(r.effective_to,'infinity')
                                    AND NOT EXISTS (SELECT 1 FROM public.policy_rule n WHERE n.agency_id=r.agency_id AND n.id=r.id
                                        AND n.version>r.version AND today.d BETWEEN n.effective_from AND coalesce(n.effective_to,'infinity'))
                                THEN 'in_effect'
                                WHEN r.effective_from>today.d AND NOT EXISTS (SELECT 1 FROM public.policy_rule n
                                    WHERE n.agency_id=r.agency_id AND n.id=r.id AND n.version>r.version
                                      AND n.effective_from<=r.effective_from
                                      AND coalesce(n.effective_to,'infinity')>=coalesce(r.effective_to,'infinity'))
                                THEN 'upcoming' ELSE 'earlier' END)
                            ORDER BY r.activity,r.id,r.version DESC),'[]'::jsonb)
                        FROM today CROSS JOIN public.policy_rule r LEFT JOIN proposal p
                            ON p.rule_id=r.id AND p.rule_version=r.version WHERE r.agency_id=p_agency),
                    'proposals',(SELECT coalesce(jsonb_agg(p.shown||jsonb_build_object(
                            'canDecide','supervisor'=ANY(me.roles) AND u.person_id<>me.person_id,
                            'canWithdraw',u.person_id=me.person_id) ORDER BY p.created_at,p.id),'[]'::jsonb)
                        FROM proposal p CROSS JOIN me JOIN public.user_account u ON u.agency_id=p.agency_id AND u.id=p.proposed_by
                        WHERE p.decision IS NULL),
                    'decisions',(SELECT coalesce(jsonb_agg(p.shown||jsonb_build_object('decision',p.decision,'reason',p.reason,
                            'version',p.rule_version,'decidedBy',p.decided_by,'decidedAt',p.decided_at)
                            ORDER BY p.decided_at DESC,p.id),'[]'::jsonb)
                        FROM proposal p WHERE p.decision IS NOT NULL));
            $$;

            CREATE FUNCTION eisc_policy_list(p_actor text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency();
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin','supervisor']);
                RETURN public.eisc_policy_view(a,p_actor);
            END $$;

            CREATE FUNCTION eisc_policy_propose(p_actor text,p_id text,p_rule text,p_activity text,p_source text,p_section text,
                p_from date,p_to date,p_basis text,p_value jsonb)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); p public.policy_proposal%ROWTYPE;
                retained public.policy_proposal%ROWTYPE; newest public.policy_rule%ROWTYPE;
            BEGIN
                PERFORM public.eisc_policy_person(a,p_actor,ARRAY['admin','supervisor']);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_rule,'') !~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'
                    OR coalesce(p_activity,'') NOT IN ('initial_contact','initial_appointment','mde_packet','referral_day_45',
                        'nyc_service_start','state_service_start','transition','service_coordination_billing',
                        'service_coordination_rate','papone_external_signing')
                    OR coalesce(length(btrim(p_source)),0) NOT BETWEEN 1 AND 200
                    OR coalesce(length(btrim(p_section)),0) NOT BETWEEN 1 AND 200
                    OR p_from IS NULL OR p_to<p_from OR coalesce(p_basis,'') NOT IN ('invented','agency_approved')
                    OR p_value IS NULL OR jsonb_typeof(p_value)<>'object'
                THEN RAISE EXCEPTION 'Invalid policy proposal' USING ERRCODE='22023'; END IF;

                SELECT * INTO newest FROM public.policy_rule r WHERE r.agency_id=a AND r.id=p_rule ORDER BY r.version DESC LIMIT 1;
                p:=ROW(a,p_id,p_rule,coalesce(newest.version,0),coalesce(newest.jurisdiction,
                    CASE p_activity WHEN 'state_service_start' THEN 'NYS' ELSE 'NYC' END),p_activity,btrim(p_source),
                    btrim(p_section),p_from,p_to,p_value,p_basis,p_actor,clock_timestamp());

                SELECT * INTO retained FROM public.policy_proposal WHERE agency_id=a AND id=p_id;
                IF FOUND THEN
                    IF (to_jsonb(retained)-ARRAY['base_version','jurisdiction','created_at'])
                        IS DISTINCT FROM (to_jsonb(p)-ARRAY['base_version','jurisdiction','created_at'])
                    THEN RAISE EXCEPTION 'policy_request_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_policy_view(a,p_actor);
                END IF;

                PERFORM public.eisc_policy_check(p);
                INSERT INTO public.policy_proposal SELECT p.*;
                PERFORM public.eisc_policy_audit(a,p_actor,'policy_value_proposed',p_id,to_jsonb(p));
                RETURN public.eisc_policy_view(a,p_actor);
            END $$;

            CREATE FUNCTION eisc_policy_decide(p_actor text,p_id text,p_decision text,p_reason text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); v_person text; v_reason text:=btrim(p_reason);
                p public.policy_proposal%ROWTYPE; d public.policy_proposal_decision%ROWTYPE; v_same boolean;
                v_now timestamptz:=clock_timestamp();
            BEGIN
                v_person:=public.eisc_policy_person(a,p_actor,
                    CASE WHEN p_decision='withdrawn' THEN ARRAY['admin','supervisor'] ELSE ARRAY['supervisor'] END);
                IF coalesce(p_decision,'') NOT IN ('approved','declined','withdrawn')
                    OR coalesce(length(v_reason),0) NOT BETWEEN 10 AND 500
                THEN RAISE EXCEPTION 'Invalid policy decision' USING ERRCODE='22023'; END IF;
                SELECT * INTO p FROM public.policy_proposal WHERE agency_id=a AND id=p_id;
                IF NOT FOUND THEN RAISE EXCEPTION 'Policy proposal unavailable' USING ERRCODE='42501'; END IF;
                -- People are compared, not accounts, so a second account does not help.
                v_same:=v_person=(SELECT u.person_id FROM public.user_account u WHERE u.agency_id=a AND u.id=p.proposed_by);
                IF v_same IS DISTINCT FROM (p_decision='withdrawn')
                THEN RAISE EXCEPTION 'Another person must decide' USING ERRCODE='42501'; END IF;

                SELECT * INTO d FROM public.policy_proposal_decision WHERE agency_id=a AND proposal_id=p_id;
                IF FOUND THEN
                    IF (d.decision,d.reason,d.decided_by) IS DISTINCT FROM (p_decision,v_reason,p_actor)
                    THEN RAISE EXCEPTION 'policy_proposal_decided' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_policy_view(a,p_actor);
                END IF;

                IF p_decision='approved' THEN
                    PERFORM public.eisc_policy_check(p);
                    INSERT INTO public.policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,
                        effective_from,effective_to,rule_json,created_by,created_at)
                    VALUES(a,p.rule_id,p.base_version+1,p.jurisdiction,p.activity,p.source_doc_id,p.section,
                        p.effective_from,p.effective_to,p.rule_json,p_actor,v_now);
                END IF;
                INSERT INTO public.policy_proposal_decision(agency_id,proposal_id,decision,reason,rule_version,decided_by,created_at)
                VALUES(a,p_id,p_decision,v_reason,CASE WHEN p_decision='approved' THEN p.base_version+1 END,p_actor,v_now);
                PERFORM public.eisc_policy_audit(a,p_actor,'policy_value_'||p_decision,p_id,
                    jsonb_build_object('proposal',to_jsonb(p),'reason',v_reason));
                RETURN public.eisc_policy_view(a,p_actor);
            END $$;

            -- The reviewer export also shows who proposed and approved each rule
            -- that the records of the case name.
            ALTER FUNCTION eisc_case_export_records(text,text) RENAME TO eisc_case_export_case_records;
            CREATE FUNCTION eisc_case_export_records(p_actor text,p_case text)
            RETURNS TABLE(section text,record_id text,record jsonb) LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
            #variable_conflict use_column
            DECLARE a text:=public.eisc_case_export_authorize(p_actor,p_case);
            BEGIN
                RETURN QUERY
                WITH known AS MATERIALIZED (
                    SELECT * FROM public.eisc_case_export_case_records(p_actor,p_case)
                ), named AS MATERIALIZED (
                    SELECT DISTINCT v#>>'{}' AS value FROM known k
                    CROSS JOIN LATERAL jsonb_path_query(k.record,'$.**') v WHERE jsonb_typeof(v)='string'
                ), decided AS MATERIALIZED (
                    SELECT p.id,to_jsonb(p) AS proposal,to_jsonb(d) AS decision,p.proposed_by,d.decided_by
                    FROM public.policy_proposal p JOIN public.policy_proposal_decision d
                        ON d.agency_id=p.agency_id AND d.proposal_id=p.id
                    WHERE p.agency_id=a AND d.decision='approved' AND EXISTS (SELECT 1 FROM named n
                        -- Deadlines name their rule as policy:<rule>:<version>:<section>.
                        WHERE n.value=p.rule_id OR n.value LIKE '%policy:'||replace(p.rule_id,'_','\_')||':%')
                ), accounts AS MATERIALIZED (
                    SELECT u.* FROM public.user_account u WHERE u.agency_id=a
                      AND u.id IN (SELECT proposed_by FROM decided UNION SELECT decided_by FROM decided)
                )
                SELECT * FROM known
                UNION ALL SELECT 'policy_proposal',x.id,x.proposal FROM decided x
                UNION ALL SELECT 'policy_proposal_decision',x.id,x.decision FROM decided x
                UNION ALL SELECT 'account',u.id,jsonb_build_object('id',u.id,'person_id',u.person_id,
                    'roles',u.roles,'disabled_at',u.disabled_at,'created_at',u.created_at) FROM accounts u
                    WHERE NOT EXISTS (SELECT 1 FROM known k WHERE k.section='account' AND k.record_id=u.id)
                UNION ALL SELECT 'person',p.id,to_jsonb(p) FROM public.person p
                    WHERE p.agency_id=a AND p.id IN (SELECT person_id FROM accounts)
                      AND NOT EXISTS (SELECT 1 FROM known k WHERE k.section='person' AND k.record_id=p.id);
            END $$;

            REVOKE ALL ON FUNCTION eisc_policy_person(text,text,text[]),eisc_policy_check(public.policy_proposal),
                eisc_policy_audit(text,text,text,text,jsonb),eisc_policy_view(text,text),eisc_policy_list(text),
                eisc_policy_propose(text,text,text,text,text,text,date,date,text,jsonb),
                eisc_policy_decide(text,text,text,text),eisc_case_export_records(text,text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
