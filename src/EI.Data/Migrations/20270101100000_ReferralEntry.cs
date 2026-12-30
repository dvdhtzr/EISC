using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets staff enter a referral in the browser, and a second person verify who the child is.
// The admission itself, its guards and the offline identity review stay as they were.
[DbContext(typeof(EiscDbContext))]
[Migration("20270101100000_ReferralEntry")]
public sealed class ReferralEntry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- What somebody typed from the referral document. It names no known child yet.
            CREATE TABLE referral_entry(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                child_name text NOT NULL,
                birth_date date NOT NULL,
                ei_number text NOT NULL CHECK (ei_number ~ '^[A-Z0-9][A-Z0-9-]{0,99}$'),
                referral_date date NOT NULL CHECK (referral_date>=birth_date),
                blob_id text NOT NULL,
                entered_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,blob_id) REFERENCES blob(agency_id,id),
                FOREIGN KEY(agency_id,entered_by) REFERENCES user_account(agency_id,id)
            );
            CREATE TABLE referral_entry_opening(
                agency_id text NOT NULL,
                id text NOT NULL,
                entry_id text NOT NULL,
                opened_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                FOREIGN KEY(agency_id,entry_id) REFERENCES referral_entry(agency_id,id),
                FOREIGN KEY(agency_id,opened_by) REFERENCES user_account(agency_id,id)
            );
            -- A verified referral has evidence for the admission, which names the child and the first coordinator.
            CREATE TABLE referral_entry_review(
                agency_id text NOT NULL,
                id text NOT NULL CHECK (id ~ '^[0-9a-f]{32}$'),
                entry_id text NOT NULL,
                version integer NOT NULL CHECK (version>0),
                decision text NOT NULL CHECK (decision IN ('verified','hold')),
                finding text NOT NULL,
                evidence_id text CHECK ((evidence_id IS NOT NULL)=(decision='verified')),
                request_hash text NOT NULL,
                reviewed_by text NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY(agency_id,id),
                UNIQUE(agency_id,entry_id,version),
                FOREIGN KEY(agency_id,entry_id) REFERENCES referral_entry(agency_id,id),
                FOREIGN KEY(agency_id,evidence_id) REFERENCES referral_admission_evidence(agency_id,id),
                FOREIGN KEY(agency_id,reviewed_by) REFERENCES user_account(agency_id,id)
            );
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['referral_entry','referral_entry_opening','referral_entry_review'] LOOP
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

            -- Evidence is never changed, so naming another coordinator before the admission needs a second
            -- record for the same child and day. The case itself still allows only one admission.
            ALTER TABLE referral_admission_evidence
                DROP CONSTRAINT referral_admission_evidence_agency_id_child_id_referral_dat_key;

            CREATE FUNCTION eisc_referral_entry_access(p_agency text,p_actor text,
                OUT person text,OUT is_supervisor boolean,OUT is_coordinator boolean,OUT today date)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                SELECT u.person_id,'supervisor'=ANY(u.roles),'coordinator'=ANY(u.roles),(clock_timestamp() AT TIME ZONE g.iana_tz)::date
                    INTO person,is_supervisor,is_coordinator,today
                FROM public.user_account u JOIN public.agency g ON g.id=u.agency_id
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.roles && ARRAY['supervisor','coordinator'];
                IF NOT FOUND THEN RAISE EXCEPTION 'Current coordinator or supervisor required' USING ERRCODE='42501'; END IF;
            END $$;

            CREATE FUNCTION eisc_referral_entry_latest(p_agency text,p_entry text)
            RETURNS public.referral_entry_review LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT r.* FROM public.referral_entry_review r WHERE r.agency_id=p_agency AND r.entry_id=p_entry
                ORDER BY r.version DESC LIMIT 1;
            $$;

            -- Known children, and referrals that nobody decided on, with this EI number or with this name and
            -- birth date. A child that this referral itself registered is not a match.
            CREATE FUNCTION eisc_referral_entry_matches(e public.referral_entry)
            RETURNS TABLE(kind text,id text,child_name text,birth_date date,ei_number text,has_open_case boolean,
                same_number boolean,same_details boolean) LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT m.* FROM (
                    SELECT 'child',p.id,p.display_name,p.birth_date,coalesce(known.number,pending.number),coalesce(known.is_open,false),
                        coalesce(coalesce(known.numbers,ARRAY[pending.number]) @> ARRAY[e.ei_number],false),
                        p.birth_date=e.birth_date AND lower(btrim(p.display_name))=lower(e.child_name)
                    FROM public.person p
                    LEFT JOIN LATERAL (SELECT max(upper(btrim(c.ei_number))) AS number,array_agg(upper(btrim(c.ei_number))) AS numbers,
                            bool_or(c.status<>'closed') AS is_open
                        FROM public."case" c WHERE c.agency_id=p.agency_id AND c.child_id=p.id HAVING count(*)>0) known ON true
                    LEFT JOIN LATERAL (SELECT q.ei_number AS number FROM public.referral_admission_evidence v
                        JOIN public.referral_identity_review q ON q.agency_id=v.agency_id AND q.evidence_id=v.id
                        WHERE v.agency_id=p.agency_id AND v.child_id=p.id ORDER BY q.created_at DESC LIMIT 1) pending ON true
                    WHERE p.agency_id=e.agency_id AND p.kind='child' AND p.id<>'child-'||e.id
                    UNION ALL
                    SELECT 'referral',o.id,o.child_name,o.birth_date,o.ei_number,false,o.ei_number=e.ei_number,
                        o.birth_date=e.birth_date AND lower(o.child_name)=lower(e.child_name)
                    FROM public.referral_entry o WHERE o.agency_id=e.agency_id AND o.id<>e.id
                      AND NOT EXISTS (SELECT 1 FROM public.referral_entry_review r WHERE r.agency_id=o.agency_id AND r.entry_id=o.id)
                ) m(kind,id,child_name,birth_date,ei_number,has_open_case,same_number,same_details)
                WHERE m.same_number OR m.same_details;
            $$;

            -- What a decision depends on: the referral, the decisions so far and the matches.
            CREATE FUNCTION eisc_referral_entry_state(e public.referral_entry)
            RETURNS text LANGUAGE sql STABLE SET search_path=pg_catalog,public,pg_temp SET TimeZone='UTC' AS $$
                SELECT encode(sha256(convert_to(jsonb_build_object('entry',to_jsonb(e),
                    'version',coalesce((public.eisc_referral_entry_latest(e.agency_id,e.id)).version,0),
                    'admitted',EXISTS (SELECT 1 FROM public.referral_admission_receipt a WHERE a.agency_id=e.agency_id
                        AND a.evidence_id=(public.eisc_referral_entry_latest(e.agency_id,e.id)).evidence_id),
                    'matches',(SELECT jsonb_agg(to_jsonb(m) ORDER BY m.kind,m.id) FROM public.eisc_referral_entry_matches(e) m))::text,'UTF8')),'hex');
            $$;

            -- A coordinator sees the referrals they entered or were named for, and never another child.
            CREATE FUNCTION eisc_referral_entry_view(p_agency text,p_actor text)
            RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE me record; v_rows jsonb;
            BEGIN
                SELECT * INTO me FROM public.eisc_referral_entry_access(p_agency,p_actor);
                SELECT coalesce(jsonb_agg(row_json ORDER BY rank,created_at DESC),'[]'::jsonb) INTO v_rows FROM (
                    SELECT e.created_at,CASE s.status WHEN 'waiting' THEN 0 WHEN 'conflict' THEN 0 WHEN 'verified' THEN 1 WHEN 'held' THEN 2 ELSE 3 END AS rank,
                        jsonb_build_object('id',e.id,'childName',e.child_name,'birthDate',e.birth_date,'eiNumber',e.ei_number,
                        'referralDate',e.referral_date,'mediaType',b.content_type,'enteredBy',e.entered_by,'enteredAt',e.created_at,
                        'status',s.status,'coordinatorId',v.coordinator_id,
                        'caseId',CASE WHEN s.status='admitted' AND (me.is_supervisor OR v.coordinator_id=p_actor) THEN v.case_id END,
                        'canAdmit',s.status='verified' AND me.is_coordinator AND v.coordinator_id=p_actor
                            AND public.eisc_referral_identity_number(v.id) IS NOT NULL,
                        'canReview',me.is_supervisor AND s.status<>'admitted' AND s.entered_person<>me.person,
                        'openedByMe',EXISTS (SELECT 1 FROM public.referral_entry_opening o
                            WHERE o.agency_id=p_agency AND o.entry_id=e.id AND o.opened_by=p_actor),
                        'state',CASE WHEN me.is_supervisor THEN public.eisc_referral_entry_state(e) END,
                        'matches',CASE WHEN me.is_supervisor AND s.status<>'admitted' THEN s.matches ELSE '[]'::jsonb END,
                        'reviews',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',r.id,'decision',r.decision,'finding',r.finding,
                            'by',r.reviewed_by,'at',r.created_at) ORDER BY r.version DESC),'[]'::jsonb)
                            FROM public.referral_entry_review r WHERE r.agency_id=p_agency AND r.entry_id=e.id)) AS row_json
                    FROM public.referral_entry e
                    JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                    CROSS JOIN LATERAL public.eisc_referral_entry_latest(p_agency,e.id) latest
                    LEFT JOIN public.referral_admission_evidence v ON v.agency_id=p_agency AND v.id=latest.evidence_id
                    LEFT JOIN public.referral_admission_receipt a ON a.agency_id=p_agency AND a.evidence_id=v.id
                    CROSS JOIN LATERAL (SELECT u.person_id AS entered_person,x.matches,CASE WHEN a.id IS NOT NULL THEN 'admitted'
                            WHEN latest.decision='verified' THEN 'verified' WHEN latest.decision='hold' THEN 'held'
                            WHEN x.conflict THEN 'conflict' ELSE 'waiting' END AS status
                        FROM public.user_account u CROSS JOIN (SELECT coalesce(bool_or(m.same_number
                                AND (m.kind='referral' OR m.has_open_case OR NOT m.same_details)),false) AS conflict,
                            coalesce(jsonb_agg(jsonb_build_object('kind',m.kind,'id',m.id,'childName',m.child_name,'birthDate',m.birth_date,
                                'eiNumber',m.ei_number,'hasOpenCase',m.has_open_case,'sameNumber',m.same_number,'sameDetails',m.same_details)
                                ORDER BY m.kind,m.child_name,m.id),'[]'::jsonb) AS matches FROM public.eisc_referral_entry_matches(e) m) x
                        WHERE u.agency_id=p_agency AND u.id=e.entered_by) s
                    WHERE e.agency_id=p_agency AND (me.is_supervisor OR e.entered_by=p_actor OR v.coordinator_id=p_actor)
                      AND (a.id IS NULL OR a.created_at>clock_timestamp()-interval '30 days')) x;
                RETURN jsonb_build_object('today',me.today,'referrals',v_rows,'coordinators',CASE WHEN me.is_supervisor THEN
                    (SELECT coalesce(jsonb_agg(u.id ORDER BY u.id),'[]'::jsonb) FROM public.user_account u WHERE u.agency_id=p_agency
                        AND 'coordinator'=ANY(u.roles) AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                        AND u.person_id<>me.person) ELSE '[]'::jsonb END);
            END $$;

            CREATE FUNCTION eisc_referral_entry_list(p_actor text)
            RETURNS jsonb LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT public.eisc_referral_entry_view(public.eisc_delegated_work_runtime_agency(),p_actor);
            $$;

            CREATE FUNCTION eisc_referral_entry_add(p_actor text,p_id text,p_name text,p_birth date,p_number text,p_referral date,
                p_hash text,p_length bigint,p_media text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_now timestamptz:=clock_timestamp();
                v_name text:=btrim(regexp_replace(p_name,'\s+',' ','g')); v_number text:=upper(btrim(p_number));
                retained record; source public.blob%ROWTYPE; v_blob text;
            BEGIN
                SELECT * INTO me FROM public.eisc_referral_entry_access(a,p_actor);
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(length(v_name),0) NOT BETWEEN 2 AND 200
                    OR coalesce(v_number,'') !~ '^[A-Z0-9][A-Z0-9-]{0,99}$' OR p_birth IS NULL OR p_referral IS NULL
                    OR p_birth>p_referral OR p_referral>me.today
                    OR coalesce(p_hash,'') !~ '^[0-9a-f]{64}$' OR p_length IS NULL OR p_length NOT BETWEEN 1 AND 16777216
                    OR coalesce(p_media,'') NOT IN ('application/pdf','image/png','image/jpeg')
                THEN RAISE EXCEPTION 'Invalid referral' USING ERRCODE='22023'; END IF;
                SELECT e.*,b.hash INTO retained FROM public.referral_entry e JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                    WHERE e.agency_id=a AND e.id=p_id;
                IF FOUND THEN
                    IF (retained.child_name,retained.birth_date,retained.ei_number,retained.referral_date,retained.hash,retained.entered_by)
                        IS DISTINCT FROM (v_name,p_birth,v_number,p_referral,p_hash,p_actor)
                    THEN RAISE EXCEPTION 'referral_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_referral_entry_view(a,p_actor);
                END IF;
                SELECT * INTO source FROM public.blob b WHERE b.agency_id=a AND b.bucket='originals' AND b.hash=p_hash;
                IF FOUND THEN
                    IF source.superseded_at IS NOT NULL OR source.length_bytes<>p_length OR source.content_type<>p_media
                    THEN RAISE EXCEPTION 'document_integrity_blocked' USING ERRCODE='23514'; END IF;
                    v_blob:=source.id;
                ELSE
                    v_blob:='referral-'||p_id;
                    INSERT INTO public.blob(agency_id,id,bucket,hash,length_bytes,content_type,created_by,created_at)
                    VALUES(a,v_blob,'originals',p_hash,p_length,p_media,p_actor,v_now);
                END IF;
                INSERT INTO public.referral_entry(agency_id,id,child_name,birth_date,ei_number,referral_date,blob_id,entered_by,created_at)
                VALUES(a,p_id,v_name,p_birth,v_number,p_referral,v_blob,p_actor,v_now);
                PERFORM public.eisc_document_audit(a,p_actor,'referral_entered','referral_entry',p_id,
                    jsonb_build_object('name',v_name,'birth',p_birth,'number',v_number,'referral',p_referral,'hash',p_hash));
                RETURN public.eisc_referral_entry_view(a,p_actor);
            END $$;

            -- Records the opening and says which file to serve, as for a case document.
            CREATE FUNCTION eisc_referral_entry_open(p_actor text,p_id text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; source public.blob%ROWTYPE;
            BEGIN
                SELECT * INTO me FROM public.eisc_referral_entry_access(a,p_actor);
                SELECT b.* INTO source FROM public.referral_entry e JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                    LEFT JOIN public.referral_admission_evidence v ON v.agency_id=a
                        AND v.id=(public.eisc_referral_entry_latest(a,e.id)).evidence_id
                    WHERE e.agency_id=a AND e.id=p_id AND (me.is_supervisor OR e.entered_by=p_actor OR v.coordinator_id=p_actor);
                IF NOT FOUND THEN RAISE EXCEPTION 'Referral unavailable' USING ERRCODE='42501'; END IF;
                INSERT INTO public.referral_entry_opening(agency_id,id,entry_id,opened_by,created_at)
                VALUES(a,replace(gen_random_uuid()::text,'-',''),p_id,p_actor,clock_timestamp());
                PERFORM public.eisc_document_audit(a,p_actor,'referral_opened','referral_entry',p_id,jsonb_build_object('hash',source.hash));
                RETURN jsonb_build_object('sha256',source.hash,'lengthBytes',source.length_bytes,'mediaType',source.content_type);
            END $$;

            CREATE FUNCTION eisc_referral_entry_decide(p_actor text,p_entry text,p_id text,p_state text,p_decision text,p_coordinator text,
                p_same text,p_different text[],p_finding text)
            RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; e public.referral_entry%ROWTYPE;
                latest public.referral_entry_review%ROWTYPE; retained public.referral_entry_review%ROWTYPE; v_now timestamptz:=clock_timestamp();
                v_finding text:=btrim(p_finding); v_different text[]:=coalesce(p_different,'{}'); v_hash text; v_child text; v_evidence text; v_peers jsonb;
            BEGIN
                SELECT * INTO me FROM public.eisc_referral_entry_access(a,p_actor);
                SELECT * INTO e FROM public.referral_entry x WHERE x.agency_id=a AND x.id=p_entry;
                -- Whoever entered the referral cannot verify it, whichever account they use.
                IF NOT FOUND OR NOT me.is_supervisor OR EXISTS (SELECT 1 FROM public.user_account u
                    WHERE u.agency_id=a AND u.id=e.entered_by AND u.person_id=me.person)
                THEN RAISE EXCEPTION 'Independent supervisor required' USING ERRCODE='42501'; END IF;
                IF coalesce(p_id,'') !~ '^[0-9a-f]{32}$' OR coalesce(p_decision,'') NOT IN ('verified','hold')
                    OR coalesce(length(v_finding),0) NOT BETWEEN 10 AND 500
                    OR (p_decision='verified')<>(p_coordinator IS NOT NULL)
                    OR (p_decision='hold' AND (p_same IS NOT NULL OR cardinality(v_different)>0))
                THEN RAISE EXCEPTION 'Invalid referral decision' USING ERRCODE='22023'; END IF;
                v_hash:=encode(sha256(convert_to(jsonb_build_object('entry',p_entry,'actor',p_actor,'state',p_state,'decision',p_decision,
                    'coordinator',p_coordinator,'same',p_same,'different',v_different,'finding',v_finding)::text,'UTF8')),'hex');
                SELECT * INTO retained FROM public.referral_entry_review r WHERE r.agency_id=a AND r.id=p_id;
                IF FOUND THEN
                    IF retained.request_hash<>v_hash THEN RAISE EXCEPTION 'referral_save_reused' USING ERRCODE='23514'; END IF;
                    RETURN public.eisc_referral_entry_view(a,p_actor);
                END IF;
                IF p_state IS DISTINCT FROM public.eisc_referral_entry_state(e)
                THEN RAISE EXCEPTION 'referral_changed' USING ERRCODE='23514'; END IF;
                IF NOT EXISTS (SELECT 1 FROM public.referral_entry_opening o WHERE o.agency_id=a AND o.entry_id=p_entry AND o.opened_by=p_actor)
                THEN RAISE EXCEPTION 'referral_not_opened' USING ERRCODE='23514'; END IF;
                latest:=public.eisc_referral_entry_latest(a,p_entry);
                IF EXISTS (SELECT 1 FROM public.referral_admission_receipt r WHERE r.agency_id=a AND r.evidence_id=latest.evidence_id)
                THEN RAISE EXCEPTION 'referral_admitted' USING ERRCODE='23514'; END IF;

                IF p_decision='hold' THEN
                    -- Stops an admission that was already prepared. Its evidence stays in the history.
                    INSERT INTO public.referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,decision,
                        reviewed_name,reviewed_birth_date,finding)
                    SELECT a,v.id,(SELECT coalesce(max(q.version),0)+1 FROM public.referral_identity_review q WHERE q.agency_id=a AND q.evidence_id=v.id),
                        p_actor,v.blob_id,'hold',p.display_name,p.birth_date,v_finding
                    FROM public.referral_admission_evidence v JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.child_id
                    WHERE v.agency_id=a AND v.id=latest.evidence_id;
                ELSE
                    IF latest.decision='verified' THEN RAISE EXCEPTION 'referral_already_verified' USING ERRCODE='23514'; END IF;
                    IF NOT EXISTS (SELECT 1 FROM public.user_account u WHERE u.agency_id=a AND u.id=p_coordinator AND 'coordinator'=ANY(u.roles)
                            AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL AND u.person_id<>me.person)
                        OR (p_same IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.eisc_referral_entry_matches(e) m
                            WHERE m.kind='child' AND m.id=p_same AND m.same_details))
                        OR EXISTS (SELECT 1 FROM unnest(v_different) d(id) WHERE d.id IS NULL OR d.id=p_same OR NOT EXISTS (
                            SELECT 1 FROM public.eisc_referral_entry_matches(e) m WHERE m.kind='child' AND m.id=d.id AND m.same_details))
                    THEN RAISE EXCEPTION 'Invalid referral decision' USING ERRCODE='22023'; END IF;
                    IF EXISTS (SELECT 1 FROM public.eisc_referral_entry_matches(e) m WHERE m.kind='referral' AND m.same_number)
                    THEN RAISE EXCEPTION 'referral_undecided_match' USING ERRCODE='23514'; END IF;
                    IF EXISTS (SELECT 1 FROM public.eisc_referral_entry_matches(e) m WHERE m.kind='child' AND m.same_details
                        AND m.id IS DISTINCT FROM p_same AND m.id<>ALL(v_different))
                    THEN RAISE EXCEPTION 'referral_match_undecided' USING ERRCODE='23514'; END IF;

                    v_child:=coalesce(p_same,'child-'||p_entry);
                    IF p_same IS NULL THEN
                        INSERT INTO public.person(agency_id,id,kind,verified_identity,display_name,birth_date,created_by,created_at)
                        VALUES(a,v_child,'child',true,e.child_name,e.birth_date,p_actor,v_now) ON CONFLICT DO NOTHING;
                    END IF;
                    v_evidence:='referral-'||p_id;
                    INSERT INTO public.referral_admission_evidence(agency_id,id,case_id,child_id,coordinator_id,reviewer_id,
                        referral_date,blob_id,created_by,created_at)
                    VALUES(a,v_evidence,'CASE-'||upper(left(p_id,12)),v_child,p_coordinator,p_actor,e.referral_date,e.blob_id,p_actor,v_now);
                    SELECT coalesce(jsonb_object_agg(m.id,m.ei_number),'{}'::jsonb) INTO v_peers
                        FROM public.eisc_referral_entry_matches(e) m WHERE m.kind='child' AND m.id=ANY(v_different) AND m.ei_number IS NOT NULL;
                    INSERT INTO public.referral_identity_review(agency_id,evidence_id,version,reviewer_id,blob_id,decision,
                        reviewed_name,reviewed_birth_date,ei_number,distinct_peers,finding)
                    SELECT a,v_evidence,1,p_actor,e.blob_id,'verified',p.display_name,p.birth_date,e.ei_number,v_peers,v_finding
                    FROM public.person p WHERE p.agency_id=a AND p.id=v_child;
                    -- The rules that the admission itself applies.
                    IF public.eisc_referral_identity_number(v_evidence) IS DISTINCT FROM e.ei_number
                    THEN RAISE EXCEPTION 'referral_identity_conflict' USING ERRCODE='23514'; END IF;
                END IF;
                INSERT INTO public.referral_entry_review(agency_id,id,entry_id,version,decision,finding,evidence_id,request_hash,reviewed_by,created_at)
                VALUES(a,p_id,p_entry,coalesce(latest.version,0)+1,p_decision,v_finding,v_evidence,v_hash,p_actor,v_now);
                PERFORM public.eisc_document_audit(a,p_actor,CASE p_decision WHEN 'verified' THEN 'referral_verified' ELSE 'referral_held' END,
                    'referral_entry',p_entry,jsonb_build_object('review',p_id,'request',v_hash));
                RETURN public.eisc_referral_entry_view(a,p_actor);
            END $$;

            -- The evidence that this coordinator may admit now, or already did.
            CREATE FUNCTION eisc_referral_entry_evidence(p_actor text,p_entry text)
            RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE a text:=public.eisc_delegated_work_runtime_agency(); me record; v_evidence text;
            BEGIN
                SELECT * INTO me FROM public.eisc_referral_entry_access(a,p_actor);
                SELECT v.id INTO v_evidence FROM public.referral_admission_evidence v WHERE v.agency_id=a AND v.coordinator_id=p_actor
                    AND v.id=(public.eisc_referral_entry_latest(a,p_entry)).evidence_id;
                IF NOT FOUND OR NOT me.is_coordinator THEN RAISE EXCEPTION 'Referral unavailable' USING ERRCODE='42501'; END IF;
                IF public.eisc_referral_identity_number(v_evidence) IS NULL AND NOT EXISTS (SELECT 1 FROM public.referral_admission_receipt r
                    WHERE r.agency_id=a AND r.evidence_id=v_evidence)
                THEN RAISE EXCEPTION 'referral_identity_conflict' USING ERRCODE='23514'; END IF;
                RETURN v_evidence;
            END $$;

            DO $$
            DECLARE v_old text:=pg_get_functiondef('eisc_case_export_more(text,text)'::regprocedure); v_new text;
            BEGIN
                v_new:=regexp_replace(v_old,';\s*\$function\$',$sql$
                UNION ALL SELECT x.section,x.id,x.record FROM (SELECT DISTINCT r.entry_id FROM public.referral_entry_review r
                        JOIN public.referral_admission_evidence v ON v.agency_id=r.agency_id AND v.id=r.evidence_id
                        WHERE v.agency_id=p_agency AND v.case_id=p_case) e
                    CROSS JOIN LATERAL (
                        SELECT 'referral_entry',t.id,to_jsonb(t) FROM public.referral_entry t WHERE t.agency_id=p_agency AND t.id=e.entry_id
                        UNION ALL SELECT 'referral_entry_opening',t.id,to_jsonb(t) FROM public.referral_entry_opening t
                            WHERE t.agency_id=p_agency AND t.entry_id=e.entry_id
                        UNION ALL SELECT 'referral_entry_review',t.id,to_jsonb(t) FROM public.referral_entry_review t
                            WHERE t.agency_id=p_agency AND t.entry_id=e.entry_id) x(section,id,record);
            $function$ $sql$);
                IF v_new=v_old THEN RAISE EXCEPTION 'The case export has an unexpected definition'; END IF;
                EXECUTE v_new;
            END $$;

            DO $$
            DECLARE f regprocedure;
            BEGIN
                FOR f IN SELECT p.oid::regprocedure FROM pg_proc p WHERE p.pronamespace='public'::regnamespace
                    AND p.proname LIKE 'eisc\_referral\_entry\_%' LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
                END LOOP;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
