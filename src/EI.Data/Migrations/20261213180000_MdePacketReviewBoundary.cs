using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261213180000_MdePacketReviewBoundary")]
public sealed class MdePacketReviewBoundary : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- A trusted offline operator binds a dedicated database
            -- login to exactly one clinical account.
            -- No ordinary application principal can alter this map.

            CREATE TABLE mde_packet_principal (
                login_name name PRIMARY KEY,
                agency_id text NOT NULL,
                actor_id text NOT NULL,
                created_at timestamptz NOT NULL
                    DEFAULT clock_timestamp(),
                revoked_at timestamptz NULL,
                FOREIGN KEY (agency_id,actor_id)
                    REFERENCES user_account(agency_id,id)
            );

            CREATE UNIQUE INDEX mde_packet_active_principal
                ON mde_packet_principal(agency_id,actor_id)
                WHERE revoked_at IS NULL;

            CREATE TABLE mde_packet_intake (
                agency_id text NOT NULL,
                id text NOT NULL,
                case_id text NOT NULL,
                kind text NOT NULL,
                blob_id text NOT NULL,
                previous_id text NULL,
                submitted_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (agency_id,id),

                UNIQUE (agency_id,case_id,kind,id),
                UNIQUE (agency_id,previous_id),
                UNIQUE (agency_id,blob_id),

                FOREIGN KEY (agency_id,case_id)
                    REFERENCES "case"(agency_id,id),

                FOREIGN KEY (agency_id,blob_id)
                    REFERENCES blob(agency_id,id),

                FOREIGN KEY (agency_id,submitted_by)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,case_id,kind,previous_id)
                    REFERENCES mde_packet_intake(
                        agency_id,case_id,kind,id),

                CHECK (id ~ '^[0-9a-f]{32}$'),
                CHECK (previous_id IS DISTINCT FROM id),

                CHECK (kind IN (
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'signed_health_evidence',
                    'mde_report',
                    'mde_summary'))
            );

            CREATE UNIQUE INDEX mde_packet_one_root
                ON mde_packet_intake(agency_id,case_id,kind)
                WHERE previous_id IS NULL;

            CREATE TABLE mde_packet_review (
                agency_id text NOT NULL,
                intake_id text NOT NULL,
                reviewer_id text NOT NULL,
                decision text NOT NULL,
                reason text NOT NULL,
                reviewed_hash text NOT NULL,
                evidence_id text NULL,
                created_at timestamptz NOT NULL,

                PRIMARY KEY (agency_id,intake_id),
                UNIQUE (agency_id,evidence_id),

                FOREIGN KEY (agency_id,intake_id)
                    REFERENCES mde_packet_intake(agency_id,id),

                FOREIGN KEY (agency_id,reviewer_id)
                    REFERENCES user_account(agency_id,id),

                FOREIGN KEY (agency_id,evidence_id)
                    REFERENCES case_stage_evidence(agency_id,id),

                CHECK (decision IN ('verified','rejected')),
                CHECK (char_length(reason) BETWEEN 12 AND 500),
                CHECK (reason=btrim(reason)),
                CHECK (reviewed_hash ~ '^[0-9a-f]{64}$'),

                CHECK (
                    (decision='verified' AND evidence_id IS NOT NULL)
                    OR
                    (decision='rejected' AND evidence_id IS NULL)
                )
            );

            DO $$
            DECLARE
                relation_name text;
            BEGIN
                FOREACH relation_name IN ARRAY ARRAY[
                    'mde_packet_intake','mde_packet_review']
                LOOP
                    EXECUTE format(
                        'ALTER TABLE public.%I
                         ENABLE ROW LEVEL SECURITY',relation_name);

                    EXECUTE format(
                        'ALTER TABLE public.%I
                         FORCE ROW LEVEL SECURITY',relation_name);

                    EXECUTE format(
                        'CREATE POLICY tenant_scope ON public.%I
                         USING (
                            agency_id=current_setting(
                                ''eisc.agency_id'',true))
                         WITH CHECK (
                            agency_id=current_setting(
                                ''eisc.agency_id'',true))',
                        relation_name);

                    EXECUTE format(
                        'CREATE TRIGGER history_no_update_delete
                         BEFORE UPDATE OR DELETE ON public.%I
                         FOR EACH ROW EXECUTE FUNCTION
                         public.eisc_reject_history_change()',
                        relation_name);

                    EXECUTE format(
                        'CREATE TRIGGER history_no_truncate
                         BEFORE TRUNCATE ON public.%I
                         FOR EACH STATEMENT EXECUTE FUNCTION
                         public.eisc_reject_history_change()',
                        relation_name);
                END LOOP;
            END;
            $$;

            -- Account lifecycle changes permanently invalidate
            -- existing offline principal bindings. A fresh binding
            -- and dedicated login require an operator action.

            CREATE FUNCTION eisc_mde_packet_invalidate_principal()
            RETURNS trigger
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            BEGIN
                IF ROW(
                    OLD.disabled_at,OLD.roles,OLD.argon2_hash,
                    OLD.totp_secret,OLD.username,OLD.person_id
                ) IS DISTINCT FROM ROW(
                    NEW.disabled_at,NEW.roles,NEW.argon2_hash,
                    NEW.totp_secret,NEW.username,NEW.person_id
                )
                THEN
                    UPDATE public.mde_packet_principal
                    SET revoked_at=clock_timestamp()
                    WHERE agency_id=OLD.agency_id
                      AND actor_id=OLD.id
                      AND revoked_at IS NULL;
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER mde_packet_principal_invalidation
                AFTER UPDATE ON user_account
                FOR EACH ROW EXECUTE FUNCTION
                    eisc_mde_packet_invalidate_principal();

            -- Internal authorization helper. The actor and agency
            -- originate from session_user, never the request body.
            -- Not callable by either runtime or operator logins.

            CREATE FUNCTION eisc_mde_packet_context(
                p_case text,p_kind text,p_review boolean)
            RETURNS public.mde_packet_principal
            LANGUAGE plpgsql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                required_role text;
                required_scope text;
                v_packet_now timestamptz;
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname=session_user
                      AND rolcanlogin
                      AND NOT rolsuper
                      AND NOT rolcreatedb
                      AND NOT rolcreaterole
                      AND NOT rolbypassrls
                      AND NOT rolreplication
                )
                OR NOT pg_has_role(
                    session_user,'eisc_packet_operator','MEMBER')
                OR pg_has_role(
                    session_user,'eisc_runtime','MEMBER')
                THEN
                    RAISE EXCEPTION 'Packet principal denied'
                        USING ERRCODE='42501';
                END IF;

                SELECT * INTO m
                FROM public.mde_packet_principal
                WHERE login_name=session_user
                  AND revoked_at IS NULL;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Active packet binding required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM set_config(
                    'eisc.agency_id',m.agency_id,true);

                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:history:'||m.agency_id,0));

                PERFORM pg_advisory_xact_lock(
                    hashtextextended(
                        'eisc:browser-auth:'||m.agency_id,0));

                v_packet_now:=clock_timestamp();

                required_role:=CASE WHEN p_review
                    THEN 'supervisor' ELSE 'evaluator' END;

                required_scope:=CASE WHEN p_review
                    THEN 'documents_review' ELSE 'evaluation' END;

                PERFORM 1 FROM public.user_account u
                WHERE u.agency_id=m.agency_id
                  AND u.id=m.actor_id
                  AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL
                  AND required_role=ANY(u.roles)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Current clinical role required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.mde_packet_principal p
                WHERE p.login_name=session_user
                  AND p.agency_id=m.agency_id
                  AND p.actor_id=m.actor_id
                  AND p.revoked_at IS NULL
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Packet binding invalidated'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind IS NULL OR p_kind NOT IN (
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'signed_health_evidence',
                    'mde_report',
                    'mde_summary')
                THEN
                    RAISE EXCEPTION 'Invalid packet classification'
                        USING ERRCODE='22023';
                END IF;

                PERFORM 1 FROM public."case" c
                WHERE c.agency_id=m.agency_id
                  AND c.id=p_case AND c.status='open'
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Open case required'
                        USING ERRCODE='42501';
                END IF;

                PERFORM 1 FROM public.assignment a
                WHERE a.agency_id=m.agency_id
                  AND a.case_id=p_case
                  AND a.agency_user_id=m.actor_id
                  AND a.role=required_role
                  AND a.scope=required_scope
                  AND a."start"<=v_packet_now
                  AND (a."end" IS NULL OR a."end">v_packet_now)
                FOR SHARE;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Explicit packet assignment required'
                        USING ERRCODE='42501';
                END IF;

                IF p_kind='mde_signed_evaluation_consent'
                THEN
                    PERFORM 1 FROM public.assignment a
                    WHERE a.agency_id=m.agency_id
                      AND a.case_id=p_case
                      AND a.agency_user_id=m.actor_id
                      AND a.role=required_role
                      AND a.scope='consents'
                      AND a."start"<=v_packet_now
                      AND (a."end" IS NULL OR a."end">v_packet_now)
                    FOR SHARE;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Separate consent scope required'
                            USING ERRCODE='42501';
                    END IF;
                END IF;

                RETURN m;
            END;
            $$;

            CREATE FUNCTION eisc_mde_packet_audit(
                p_agency text,p_actor text,p_action text,
                p_id text,p_payload jsonb)
            RETURNS void
            LANGUAGE sql
            SET search_path=pg_catalog,public,pg_temp
            AS $$
                INSERT INTO public.audit_event(
                    agency_id,id,actor_id,purpose,action,
                    target_kind,target_id,"at",
                    request_hash,created_by,created_at)
                VALUES (
                    p_agency,
                    replace(gen_random_uuid()::text,'-',''),
                    p_actor,'evaluation',p_action,
                    'mde_packet_document',p_id,
                    clock_timestamp(),
                    encode(sha256(convert_to(
                        p_payload::text,'UTF8')),'hex'),
                    p_actor,clock_timestamp())
            $$;

            -- Admission can be checked before transferring bytes.
            -- Receive repeats authorization in its own transaction.

            CREATE FUNCTION eisc_mde_packet_admit(
                p_case text,p_kind text)
            RETURNS boolean
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            BEGIN
                PERFORM public.eisc_mde_packet_context(
                    p_case,p_kind,false);
                RETURN true;
            END;
            $$;

            CREATE FUNCTION eisc_mde_packet_receive(
                p_case text,p_kind text,p_id text,
                p_previous text,p_hash text,p_length bigint,
                p_media text)
            RETURNS text
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                retained public.mde_packet_intake%ROWTYPE;
                new_blob text;
                v_packet_now timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(
                    p_case,p_kind,false);

                IF p_id IS NULL
                   OR p_id !~ '^[0-9a-f]{32}$'
                   OR p_hash IS NULL
                   OR p_hash !~ '^[0-9a-f]{64}$'
                   OR p_length IS NULL
                   OR p_length NOT BETWEEN 1 AND 16777216
                   OR p_media IS NULL
                   OR p_media NOT IN (
                       'application/pdf','image/png','image/jpeg')
                THEN
                    RAISE EXCEPTION 'Invalid packet document'
                        USING ERRCODE='22023';
                END IF;

                SELECT * INTO retained
                FROM public.mde_packet_intake
                WHERE agency_id=m.agency_id AND id=p_id;

                IF FOUND THEN
                    IF retained.case_id=p_case
                       AND retained.kind=p_kind
                       AND retained.submitted_by=m.actor_id
                       AND retained.previous_id
                           IS NOT DISTINCT FROM p_previous
                       AND EXISTS (
                           SELECT 1 FROM public.blob b
                           WHERE b.agency_id=m.agency_id
                             AND b.id=retained.blob_id
                             AND b.hash=p_hash
                             AND b.length_bytes=p_length
                             AND b.content_type=p_media
                       )
                    THEN
                        RETURN retained.id;
                    END IF;

                    RAISE EXCEPTION 'Conflicting document request'
                        USING ERRCODE='23505';
                END IF;

                IF p_previous IS NULL THEN
                    -- Legacy registered documents cannot be
                    -- silently replaced by an unrelated new root.
                    IF EXISTS (
                        SELECT 1 FROM public.case_stage_evidence e
                        WHERE e.agency_id=m.agency_id
                          AND e.case_id=p_case AND e.kind=p_kind
                    ) THEN
                        RAISE EXCEPTION
                            'Existing registration requires reconciliation'
                            USING ERRCODE='23514';
                    END IF;
                ELSE
                    -- A predecessor must be in the same case and
                    -- classification and have a recorded disposition.
                    IF NOT EXISTS (
                        SELECT 1
                        FROM public.mde_packet_intake p
                        JOIN public.mde_packet_review r
                          ON r.agency_id=p.agency_id
                         AND r.intake_id=p.id
                        WHERE p.agency_id=m.agency_id
                          AND p.case_id=p_case
                          AND p.kind=p_kind
                          AND p.id=p_previous
                    )
                    OR EXISTS (
                        SELECT 1
                        FROM public.mde_packet_intake s
                        WHERE s.agency_id=m.agency_id
                          AND s.previous_id=p_previous
                    ) THEN
                        RAISE EXCEPTION
                            'Invalid correction predecessor'
                            USING ERRCODE='23514';
                    END IF;
                END IF;

                v_packet_now:=clock_timestamp();
                new_blob:='mde-'||p_id;

                INSERT INTO public.blob(
                    agency_id,id,bucket,hash,length_bytes,
                    content_type,created_by,created_at)
                VALUES (
                    m.agency_id,new_blob,'originals',
                    p_hash,p_length,p_media,
                    m.actor_id,v_packet_now);

                INSERT INTO public.mde_packet_intake(
                    agency_id,id,case_id,kind,blob_id,
                    previous_id,submitted_by,created_at)
                VALUES (
                    m.agency_id,p_id,p_case,p_kind,
                    new_blob,p_previous,m.actor_id,v_packet_now);

                PERFORM public.eisc_mde_packet_audit(
                    m.agency_id,m.actor_id,
                    'mde_document_received',p_id,
                    jsonb_build_object(
                        'caseId',p_case,'kind',p_kind,
                        'hash',p_hash,'previousId',p_previous));

                RETURN p_id;
            END;
            $$;

            -- Source metadata is disclosed only to an independent,
            -- currently assigned supervisor. The next package
            -- retrieves and verifies the exact local object bytes.

            CREATE FUNCTION eisc_mde_packet_source(
                p_case text,p_kind text,p_id text)
            RETURNS jsonb
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                result jsonb;
            BEGIN
                m:=public.eisc_mde_packet_context(
                    p_case,p_kind,true);

                SELECT jsonb_build_object(
                    'id',p.id,
                    'caseId',p.case_id,
                    'kind',p.kind,
                    'blobId',b.id,
                    'bucket',b.bucket,
                    'hash',b.hash,
                    'lengthBytes',b.length_bytes,
                    'contentType',b.content_type,
                    'previousId',p.previous_id,
                    'submittedBy',p.submitted_by,
                    'createdAt',p.created_at)
                INTO result
                FROM public.mde_packet_intake p
                JOIN public.blob b
                  ON b.agency_id=p.agency_id
                 AND b.id=p.blob_id
                WHERE p.agency_id=m.agency_id
                  AND p.case_id=p_case
                  AND p.kind=p_kind
                  AND p.id=p_id
                  AND p.submitted_by<>m.actor_id
                  AND b.bucket='originals'
                  AND b.superseded_at IS NULL;

                IF result IS NULL THEN
                    RAISE EXCEPTION 'Independent source unavailable'
                        USING ERRCODE='42501';
                END IF;

                PERFORM public.eisc_mde_packet_audit(
                    m.agency_id,m.actor_id,
                    'mde_document_source_read',p_id,result);

                RETURN result;
            END;
            $$;

            CREATE FUNCTION eisc_mde_packet_decide(
                p_case text,p_kind text,p_id text,
                p_hash text,p_decision text,p_reason text)
            RETURNS text
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path=pg_catalog,public,pg_temp
            SET eisc.agency_id=''
            AS $$
            DECLARE
                m public.mde_packet_principal%ROWTYPE;
                document public.mde_packet_intake%ROWTYPE;
                retained public.mde_packet_review%ROWTYPE;
                new_evidence text;
                v_packet_now timestamptz;
            BEGIN
                m:=public.eisc_mde_packet_context(
                    p_case,p_kind,true);

                IF p_decision IS NULL
                   OR p_decision NOT IN ('verified','rejected')
                   OR p_reason IS NULL
                   OR char_length(btrim(p_reason))
                        NOT BETWEEN 12 AND 500
                   OR p_hash IS NULL
                   OR p_hash !~ '^[0-9a-f]{64}$'
                THEN
                    RAISE EXCEPTION 'Invalid review decision'
                        USING ERRCODE='22023';
                END IF;

                SELECT p.* INTO document
                FROM public.mde_packet_intake p
                JOIN public.blob b
                  ON b.agency_id=p.agency_id
                 AND b.id=p.blob_id
                WHERE p.agency_id=m.agency_id
                  AND p.case_id=p_case
                  AND p.kind=p_kind
                  AND p.id=p_id
                  AND p.submitted_by<>m.actor_id
                  AND b.hash=p_hash
                  AND b.bucket='originals'
                  AND b.superseded_at IS NULL;

                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Independent review denied'
                        USING ERRCODE='42501';
                END IF;

                SELECT * INTO retained
                FROM public.mde_packet_review
                WHERE agency_id=m.agency_id
                  AND intake_id=p_id;

                IF FOUND THEN
                    IF retained.reviewer_id=m.actor_id
                       AND retained.reviewed_hash=p_hash
                       AND retained.decision=p_decision
                       AND retained.reason=btrim(p_reason)
                    THEN
                        RETURN retained.decision;
                    END IF;

                    RAISE EXCEPTION 'Review is already recorded'
                        USING ERRCODE='23505';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public.mde_packet_intake p
                    WHERE p.agency_id=m.agency_id
                      AND p.previous_id=p_id
                ) THEN
                    RAISE EXCEPTION 'Review current document version'
                        USING ERRCODE='23514';
                END IF;

                v_packet_now:=clock_timestamp();
                new_evidence:=NULL;

                IF p_decision='verified' THEN
                    new_evidence:='mde-review-'||p_id;

                    INSERT INTO public.case_stage_evidence(
                        agency_id,id,case_id,kind,blob_id,
                        event_id,service_id,reviewer_id,
                        created_by,created_at)
                    VALUES (
                        m.agency_id,new_evidence,p_case,p_kind,
                        document.blob_id,NULL,NULL,m.actor_id,
                        m.actor_id,v_packet_now);
                END IF;

                INSERT INTO public.mde_packet_review(
                    agency_id,intake_id,reviewer_id,
                    decision,reason,reviewed_hash,
                    evidence_id,created_at)
                VALUES (
                    m.agency_id,p_id,m.actor_id,
                    p_decision,btrim(p_reason),p_hash,
                    new_evidence,v_packet_now);

                PERFORM public.eisc_mde_packet_audit(
                    m.agency_id,m.actor_id,
                    'mde_document_'||p_decision,p_id,
                    jsonb_build_object(
                        'hash',p_hash,
                        'decision',p_decision,
                        'evidenceId',new_evidence,
                        'reason',btrim(p_reason)));

                RETURN p_decision;
            END;
            $$;

            -- PostgreSQL grants EXECUTE to PUBLIC by default.
            -- Explicitly remove it from every new function.

            REVOKE ALL ON FUNCTION
                eisc_mde_packet_invalidate_principal(),
                eisc_mde_packet_context(text,text,boolean),
                eisc_mde_packet_audit(text,text,text,text,jsonb),
                eisc_mde_packet_admit(text,text),
                eisc_mde_packet_receive(
                    text,text,text,text,text,bigint,text),
                eisc_mde_packet_source(text,text,text),
                eisc_mde_packet_decide(
                    text,text,text,text,text,text)
            FROM PUBLIC;

            REVOKE ALL ON
                mde_packet_principal,
                mde_packet_intake,
                mde_packet_review
            FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM mde_packet_intake)
                   OR EXISTS (SELECT 1 FROM mde_packet_review)
                   OR EXISTS (SELECT 1 FROM mde_packet_principal)
                THEN
                    RAISE EXCEPTION
                        'Retained packet history prohibits downgrade';
                END IF;
            END;
            $$;

            DROP TRIGGER mde_packet_principal_invalidation
                ON user_account;

            DROP FUNCTION eisc_mde_packet_decide(
                text,text,text,text,text,text);

            DROP FUNCTION eisc_mde_packet_source(text,text,text);

            DROP FUNCTION eisc_mde_packet_receive(
                text,text,text,text,text,bigint,text);

            DROP FUNCTION eisc_mde_packet_admit(text,text);

            DROP FUNCTION eisc_mde_packet_audit(
                text,text,text,text,jsonb);

            DROP FUNCTION eisc_mde_packet_context(
                text,text,boolean);

            DROP FUNCTION eisc_mde_packet_invalidate_principal();

            DROP TABLE mde_packet_review;
            DROP TABLE mde_packet_intake;
            DROP TABLE mde_packet_principal;
            """);
    }
}
