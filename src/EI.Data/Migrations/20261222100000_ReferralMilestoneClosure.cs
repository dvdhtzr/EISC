using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// Lets the evaluation packet and day-45 tasks created at admission be closed
// against independently reviewed evidence, exactly as intake milestones are.
[DbContext(typeof(EiscDbContext))]
[Migration("20261222100000_ReferralMilestoneClosure")]
public sealed class ReferralMilestoneClosure : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE case_stage_evidence
                DROP CONSTRAINT case_stage_evidence_kind_check,
                DROP CONSTRAINT stage_evidence_visit_binding;
            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT case_stage_evidence_kind_check
                CHECK (kind IN (
                'signed_health_evidence',
                'written_opt_out',
                'verified_first_visit',
                'verified_change_request',
                'verified_prior_visit',
                'verified_cpse_notification',
                'verified_packet_transfer',
                'verified_ei_closure',
                'verified_initial_contact',
                'verified_initial_appointment',
                'verified_mde_packet',
                'verified_referral_day_45',
                'mde_submission_checklist',
                'mde_signed_evaluation_consent',
                'mde_eihub_summary',
                'mde_report',
                'mde_summary',
                'mde_telehealth_consent',
                'mde_delay_documentation',
                'mde_outside_evaluation',
                'mde_family_assessment',
                'screening_plan',
                'screening_consent',
                'screening_report',
                'diagnosed_condition_pathway',
                'evaluation_team_plan',
                'evaluation_access_plan'));
            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (((kind IN (
                'verified_first_visit',
                'verified_change_request',
                'verified_prior_visit',
                'verified_packet_transfer')
                AND (service_id IS NOT NULL) AND (event_id IS NOT NULL))
                OR (kind IN (
                'verified_cpse_notification',
                'verified_ei_closure',
                'verified_initial_contact',
                'verified_initial_appointment',
                'verified_mde_packet',
                'verified_referral_day_45')
                AND (service_id IS NULL) AND (event_id IS NOT NULL))
                OR (kind IN (
                'signed_health_evidence',
                'written_opt_out',
                'mde_submission_checklist',
                'mde_signed_evaluation_consent',
                'mde_eihub_summary',
                'mde_report',
                'mde_summary',
                'mde_telehealth_consent',
                'mde_delay_documentation',
                'mde_outside_evaluation',
                'mde_family_assessment',
                'screening_plan',
                'screening_consent',
                'screening_report',
                'diagnosed_condition_pathway',
                'evaluation_team_plan',
                'evaluation_access_plan')
                AND (service_id IS NULL))));

            -- Same independent review as the intake milestones. A plan meeting needs a
            -- live family contact; a packet submission is a filing without a participant.
            CREATE OR REPLACE FUNCTION public.eisc_intake_completion_review(p_task text, p_event text, p_actor text)
             RETURNS text
             LANGUAGE sql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
                SELECT CASE WHEN count(*)=1 THEN min(e.id) ELSE NULL END
                FROM public.task t
                JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.agency a ON a.id=t.agency_id
                JOIN public.event v ON v.agency_id=t.agency_id AND v.case_id=t.case_id AND v.id=p_event
                LEFT JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.participant_id
                JOIN public.case_stage_evidence e ON e.agency_id=t.agency_id AND e.case_id=t.case_id AND e.event_id=v.id
                JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                JOIN public.user_account u ON u.agency_id=e.agency_id AND u.id=e.reviewer_id
                JOIN public.user_account actor_account ON actor_account.agency_id=t.agency_id AND actor_account.id=p_actor
                WHERE t.agency_id=current_setting('eisc.agency_id',true)
                  AND t.id=p_task AND t.owner_id=p_actor AND t.status='open'
                  AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45') AND t.service_id IS NULL
                  AND c.status='open' AND c.assigned_coordinator_id=p_actor
                  AND actor_account.disabled_at IS NULL AND 'coordinator'=ANY(actor_account.roles)
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=p_actor AND x.role='coordinator'
                    AND x.scope='intake' AND x."start"<=clock_timestamp()
                    AND (x."end" IS NULL OR x."end">clock_timestamp()))
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=p_actor AND x.role='coordinator'
                    AND x.scope='events' AND x."start"<=clock_timestamp()
                    AND (x."end" IS NULL OR x."end">clock_timestamp()))
                  AND v.author_id=p_actor AND (t.kind='mde_packet' OR (v.kind='service_coordination' AND v.channel IN ('live_phone','in_person')))
                  AND (t.kind<>'mde_packet' OR (v.kind='filing' AND v.channel='filing'
                    AND v.participant_id IS NULL AND v.papone_json IS NOT NULL))
                  AND (t.kind='mde_packet' OR (p.kind='parent' AND p.verified_identity))
                  AND v.bt_effective_at<=clock_timestamp() AND v.st_known_at<=clock_timestamp()
                  AND (v.bt_effective_at AT TIME ZONE a.iana_tz)::date>=c.referral_date
                  AND (v.start_ts IS NULL OR (v.start_ts<=clock_timestamp() AND
                      (v.start_ts AT TIME ZONE a.iana_tz)::date=(v.bt_effective_at AT TIME ZONE a.iana_tz)::date))
                  AND (v.end_ts IS NULL OR v.end_ts<=clock_timestamp())
                  AND (v.start_ts IS NULL OR v.end_ts IS NULL OR v.end_ts>v.start_ts)
                  AND (t.kind='mde_packet' OR v.papone_json->'content'->>'participantId'=v.participant_id)
                  AND (t.kind='mde_packet' OR length(btrim(v.papone_json->'content'->>'participantResponse'))>0)
                  AND (t.kind='mde_packet' OR EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                      WHERE f->>'attributedTo'='parent'))
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                      WHERE f->>'id'='intake_'||t.kind AND f->>'attributedTo' IN ('osc',p_actor)
                        AND length(btrim(f->>'text'))>0)
                  AND NOT EXISTS (SELECT 1 FROM public.event successor WHERE successor.agency_id=v.agency_id
                    AND successor.case_id=v.case_id AND successor.prev_event_id=v.id)
                  AND e.kind='verified_'||t.kind AND e.service_id IS NULL
                  AND e.created_at>=v.st_known_at AND e.created_at<=clock_timestamp()
                  AND b.bucket='originals' AND b.superseded_at IS NULL
                  AND u.id<>p_actor AND u.person_id<>actor_account.person_id AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL
                  AND u.totp_secret IS NOT NULL AND 'supervisor'=ANY(u.roles)
                  AND EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=e.agency_id
                    AND x.case_id=e.case_id AND x.agency_user_id=u.id AND x.role='supervisor'
                    AND x.scope='documents_review' AND x.created_at<=e.created_at AND x."start"<=e.created_at
                    AND (x."end" IS NULL OR x."end">clock_timestamp()));
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_guard_intake_close_receipt()
             RETURNS trigger
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.task t WHERE t.agency_id=NEW.agency_id
                    AND t.id=NEW.task_id AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')) THEN
                    IF NOT EXISTS (SELECT 1 FROM public.task t WHERE t.agency_id=NEW.agency_id
                        AND t.id=NEW.task_id AND t.case_id=NEW.case_id)
                        OR NEW.stage_evidence_id IS NULL OR NEW.stage_evidence_id IS DISTINCT FROM
                            eisc_intake_completion_review(NEW.task_id,NEW.event_id,NEW.actor_id)
                        OR NEW.result_json->>'CaseId' IS DISTINCT FROM NEW.case_id
                        OR NEW.result_json->>'TaskId' IS DISTINCT FROM NEW.task_id
                        OR NEW.result_json->>'EvidenceEventId' IS DISTINCT FROM NEW.event_id
                        OR NEW.result_json->>'Status' IS DISTINCT FROM 'closed'
                        OR NEW.result_json->>'Version' IS DISTINCT FROM '2'
                        OR (NEW.result_json->>'ClosedAt')::timestamptz IS DISTINCT FROM NEW.created_at
                        OR NEW.created_at>clock_timestamp()
                    THEN RAISE EXCEPTION 'Exact independent intake review required' USING ERRCODE='23514'; END IF;
                END IF;
                RETURN NEW;
            END;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_require_intake_close_transition()
             RETURNS trigger
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
            AS $function$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.task t WHERE t.agency_id=NEW.agency_id
                    AND t.id=NEW.task_id AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                    AND (t.status<>'closed' OR t.closing_evidence_event_id IS DISTINCT FROM NEW.event_id))
                THEN RAISE EXCEPTION 'Intake receipt requires atomic task closure' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_guard_task_closure()
             RETURNS trigger
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public'
            AS $function$
            BEGIN
                -- Only the exact owner-only transition described by an immutable
                -- receipt inserted in this transaction by the restricted definer.
                IF OLD.owner_id IS DISTINCT FROM NEW.owner_id THEN
                    IF current_user=session_user OR NOT pg_has_role(session_user,'eisc_coverage_operator','MEMBER')
                        OR OLD.status<>'open' OR OLD.closing_evidence_event_id IS NOT NULL
                        OR (to_jsonb(OLD)-'owner_id') IS DISTINCT FROM (to_jsonb(NEW)-'owner_id')
                        OR NOT EXISTS(SELECT 1 FROM coordinator_permanent_reassignment r
                            WHERE r.agency_id=OLD.agency_id AND r.case_id=OLD.case_id
                            AND r.login_name=session_user AND r.transaction_id=txid_current()
                            AND r.previous_primary_id=OLD.owner_id AND r.target_id=NEW.owner_id
                            AND EXISTS(SELECT 1 FROM jsonb_array_elements(r.result_json->'tasks') w
                                WHERE w->'before'=to_jsonb(OLD) AND w->'after'=to_jsonb(NEW)))
                    THEN RAISE EXCEPTION 'Exact reassignment receipt required' USING ERRCODE='23514'; END IF;
                    RETURN NEW;
                END IF;
                IF OLD.kind NOT IN (
                       'coordinator_followup',
                       'confirm_first_visit',
                       'obtain_signed_health_evidence',
                       'initial_contact','initial_appointment','mde_packet','referral_day_45')
                   OR OLD.status <> 'open'
                   OR OLD.closing_evidence_event_id IS NOT NULL
                   OR NEW.status <> 'closed'
                   OR NEW.closing_evidence_event_id IS NULL
                   OR (
                       to_jsonb(OLD) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   ) IS DISTINCT FROM (
                       to_jsonb(NEW) -
                           ARRAY[
                               'status',
                               'closing_evidence_event_id'
                           ]
                   )
                THEN
                    RAISE EXCEPTION
                        'Invalid task closure transition'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM task_close_receipt r
                    LEFT JOIN case_stage_evidence e
                      ON e.agency_id = r.agency_id
                     AND e.id = r.stage_evidence_id
                    LEFT JOIN event v
                      ON v.agency_id = r.agency_id
                     AND v.case_id = r.case_id
                     AND v.id = r.event_id
                    WHERE r.agency_id = OLD.agency_id
                      AND r.case_id = OLD.case_id
                      AND r.task_id = OLD.id
                      AND r.actor_id = OLD.owner_id
                      AND r.event_id =
                          NEW.closing_evidence_event_id
                      AND (
                          (
                              OLD.kind = 'coordinator_followup'
                              AND r.stage_evidence_id IS NULL
                          )
                          OR (
                              OLD.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                              AND r.stage_evidence_id = eisc_intake_completion_review(
                                  OLD.id,r.event_id,r.actor_id)
                          )
                          OR (
                              e.case_id = OLD.case_id
                              AND e.event_id = r.event_id
                              AND e.blob_id = v.source_blob_id
                              AND (
                                  (
                                      OLD.kind =
                                          'confirm_first_visit'
                                      AND e.kind =
                                          'verified_first_visit'
                                      AND e.service_id =
                                          OLD.service_id
                                      AND v.kind = 'first_visit'
                                  )
                                  OR (
                                      OLD.kind =
                                          'obtain_signed_health_evidence'
                                      AND e.kind =
                                          'signed_health_evidence'
                                      AND e.service_id IS NULL
                                      AND v.kind =
                                          'signed_health_evidence_received'
                                  )
                              )
                          )
                      )
                )
                THEN
                    RAISE EXCEPTION
                        'Exact task closure evidence required'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_intake_operator_target(p_case text, p_task text, p_event text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz; target jsonb; version integer;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_runtime','MEMBER')
                THEN RAISE EXCEPTION 'Independent operator required' USING ERRCODE='42501'; END IF;
                SELECT * INTO m FROM public.mde_packet_principal WHERE login_name=session_user AND revoked_at IS NULL;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active operator binding required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',m.agency_id,true);
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||m.agency_id,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||m.agency_id,0));
                v_now:=clock_timestamp();
                PERFORM 1 FROM public.user_account u WHERE u.agency_id=m.agency_id AND u.id=m.actor_id
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                    AND 'supervisor'=ANY(u.roles) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.mde_packet_principal b WHERE b.login_name=session_user AND b.agency_id=m.agency_id
                    AND b.actor_id=m.actor_id AND b.revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Operator binding invalidated' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=p_case
                    AND x.agency_user_id=m.actor_id AND x.role='supervisor' AND x.scope='documents_review'
                    AND x.created_at<=v_now AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Explicit review scope required' USING ERRCODE='42501'; END IF;
                SELECT jsonb_build_object('caseId',c.id,'childId',c.child_id,'childName',child.display_name,
                    'taskId',t.id,'taskKind',t.kind,'dueAt',t.due_at,'eventId',v.id,'authorId',v.author_id,
                    'occurredAt',v.bt_effective_at,'knownAt',v.st_known_at,'channel',v.channel,
                    'participantId',p.id,'participantName',p.display_name,'facts',v.confirmed_facts,'note',v.papone_json)
                    INTO target
                FROM public.task t JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.agency a ON a.id=t.agency_id
                JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.event v ON v.agency_id=t.agency_id AND v.case_id=t.case_id AND v.id=p_event
                LEFT JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.participant_id
                JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=m.actor_id
                JOIN public.user_account author ON author.agency_id=t.agency_id AND author.id=v.author_id
                WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=p_task AND t.status='open'
                  AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45') AND t.service_id IS NULL
                  AND c.status='open' AND t.owner_id=c.assigned_coordinator_id AND t.owner_id=v.author_id
                  AND author.disabled_at IS NULL AND 'coordinator'=ANY(author.roles)
                  AND u.id<>author.id AND u.person_id<>author.person_id
                  AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=u.id AND x.role='coordinator'
                    AND x.scope IN ('events','intake') AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                  AND NOT EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                    WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=author.id AND x.role='coordinator'
                    AND x.scope=s.scope AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)))
                  AND (t.kind='mde_packet' OR (v.kind='service_coordination' AND v.channel IN ('live_phone','in_person')))
                  AND (t.kind<>'mde_packet' OR (v.kind='filing' AND v.channel='filing'
                    AND v.participant_id IS NULL AND v.papone_json IS NOT NULL))
                  AND (t.kind='mde_packet' OR (p.kind='parent' AND p.verified_identity)) AND v.bt_effective_at<=v_now AND v.st_known_at<=v_now
                  AND (v.bt_effective_at AT TIME ZONE a.iana_tz)::date>=c.referral_date
                  AND (v.start_ts IS NULL OR (v.start_ts<=v_now AND
                      (v.start_ts AT TIME ZONE a.iana_tz)::date=(v.bt_effective_at AT TIME ZONE a.iana_tz)::date))
                  AND (v.end_ts IS NULL OR v.end_ts<=v_now)
                  AND (v.start_ts IS NULL OR v.end_ts IS NULL OR v.end_ts>v.start_ts)
                  AND (t.kind='mde_packet' OR v.papone_json->'content'->>'participantId'=v.participant_id)
                  AND (t.kind='mde_packet' OR length(btrim(v.papone_json->'content'->>'participantResponse'))>0)
                  AND (t.kind='mde_packet' OR EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                      WHERE f->>'attributedTo'='parent'))
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                    WHERE f->>'id'='intake_'||t.kind AND f->>'attributedTo' IN ('osc',author.id)
                      AND length(btrim(f->>'text'))>0)
                  AND NOT EXISTS (SELECT 1 FROM public.event successor WHERE successor.agency_id=v.agency_id
                    AND successor.case_id=v.case_id AND successor.prev_event_id=v.id)
                FOR SHARE OF t,c,v,child,author;
                IF FOUND THEN PERFORM 1 FROM public.person p WHERE p.agency_id=m.agency_id
                    AND p.id=target->>'participantId' FOR SHARE; END IF;
                IF target IS NULL THEN RAISE EXCEPTION 'Current independent intake target unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(r.version),0) INTO version FROM public.intake_milestone_review r
                    WHERE r.agency_id=m.agency_id AND r.task_id=p_task AND r.event_id=p_event;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',target,
                    'targetHash',encode(sha256(convert_to(target::text,'UTF8')),'hex'),'reviewVersion',version);
            END;
            $function$;

            CREATE OR REPLACE FUNCTION public.eisc_intake_reconciliation_target(p_case text, p_task text, p_event text)
             RETURNS jsonb
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog', 'public', 'pg_temp'
             SET "TimeZone" TO 'UTC'
            AS $function$
            DECLARE m public.mde_packet_principal%ROWTYPE; v_now timestamptz; target jsonb; version integer;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname=session_user AND rolcanlogin
                    AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolbypassrls AND NOT rolreplication)
                    OR NOT pg_has_role(session_user,'eisc_packet_operator','MEMBER')
                    OR pg_has_role(session_user,'eisc_runtime','MEMBER')
                THEN RAISE EXCEPTION 'Independent operator required' USING ERRCODE='42501'; END IF;
                SELECT * INTO m FROM public.mde_packet_principal WHERE login_name=session_user AND revoked_at IS NULL;
                IF NOT FOUND THEN RAISE EXCEPTION 'Active operator binding required' USING ERRCODE='42501'; END IF;
                PERFORM set_config('eisc.agency_id',m.agency_id,true);
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:history:'||m.agency_id,0));
                PERFORM pg_advisory_xact_lock(hashtextextended('eisc:browser-auth:'||m.agency_id,0));
                v_now:=clock_timestamp();
                PERFORM 1 FROM public.user_account u WHERE u.agency_id=m.agency_id AND u.id=m.actor_id
                    AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL
                    AND 'supervisor'=ANY(u.roles) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current supervisor required' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.mde_packet_principal b WHERE b.login_name=session_user AND b.agency_id=m.agency_id
                    AND b.actor_id=m.actor_id AND b.revoked_at IS NULL FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Operator binding invalidated' USING ERRCODE='42501'; END IF;
                PERFORM 1 FROM public.assignment x WHERE x.agency_id=m.agency_id AND x.case_id=p_case
                    AND x.agency_user_id=m.actor_id AND x.role='supervisor' AND x.scope='documents_review'
                    AND x.created_at<=v_now AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now) FOR SHARE;
                IF NOT FOUND THEN RAISE EXCEPTION 'Explicit review scope required' USING ERRCODE='42501'; END IF;
                SELECT jsonb_build_object('caseId',c.id,'childId',c.child_id,'childName',child.display_name,
                    'taskId',t.id,'taskKind',t.kind,'dueAt',t.due_at,'closureReceiptId',r.id,
                    'originalEventId',original.id,'originalOccurredAt',original.bt_effective_at,
                    'originalStageEvidenceId',r.stage_evidence_id,'originalFacts',original.confirmed_facts,
                    'originalNote',original.papone_json,'eventId',v.id,'authorId',v.author_id,
                    'occurredAt',v.bt_effective_at,'knownAt',v.st_known_at,'channel',v.channel,
                    'participantId',p.id,'participantName',p.display_name,'facts',v.confirmed_facts,'note',v.papone_json,
                    'eligibleForVerification', coalesce(((t.kind='mde_packet' OR (v.kind='service_coordination' AND v.channel IN ('live_phone','in_person')))
                  AND (t.kind<>'mde_packet' OR (v.kind='filing' AND v.channel='filing'
                    AND v.participant_id IS NULL AND v.papone_json IS NOT NULL))
                  AND (t.kind='mde_packet' OR (p.kind='parent' AND p.verified_identity)) AND v.bt_effective_at<=v_now AND v.st_known_at<=v_now
                  AND (v.bt_effective_at AT TIME ZONE a.iana_tz)::date>=c.referral_date
                  AND (v.start_ts IS NULL OR (v.start_ts<=v_now AND
                      (v.start_ts AT TIME ZONE a.iana_tz)::date=(v.bt_effective_at AT TIME ZONE a.iana_tz)::date))
                  AND (v.end_ts IS NULL OR v.end_ts<=v_now)
                  AND (v.start_ts IS NULL OR v.end_ts IS NULL OR v.end_ts>v.start_ts)
                  AND (t.kind='mde_packet' OR v.papone_json->'content'->>'participantId'=v.participant_id)
                  AND (t.kind='mde_packet' OR length(btrim(v.papone_json->'content'->>'participantResponse'))>0)
                  AND (t.kind='mde_packet' OR EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                      WHERE f->>'attributedTo'='parent'))
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                    WHERE f->>'id'='intake_'||t.kind AND f->>'attributedTo' IN ('osc',author.id)
                      AND length(btrim(f->>'text'))>0)
                  AND v.bt_effective_at=original.bt_effective_at AND v.participant_id IS NOT DISTINCT FROM original.participant_id),false))
                    INTO target
                FROM public.task t JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.agency a ON a.id=t.agency_id
                JOIN public.person child ON child.agency_id=c.agency_id AND child.id=c.child_id
                JOIN public.task_close_receipt r ON r.agency_id=t.agency_id AND r.case_id=t.case_id AND r.task_id=t.id
                JOIN public.event original ON original.agency_id=r.agency_id AND original.case_id=r.case_id AND original.id=r.event_id
                JOIN public.event v ON v.agency_id=t.agency_id AND v.case_id=t.case_id AND v.id=p_event
                LEFT JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.participant_id
                JOIN public.user_account u ON u.agency_id=t.agency_id AND u.id=m.actor_id
                JOIN public.user_account author ON author.agency_id=t.agency_id AND author.id=v.author_id
                WHERE t.agency_id=m.agency_id AND t.case_id=p_case AND t.id=p_task AND t.status='closed' AND t.closing_evidence_event_id=r.event_id AND r.stage_evidence_id IS NOT NULL
                  AND t.kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45') AND t.service_id IS NULL
                  AND c.status='open' AND t.owner_id=c.assigned_coordinator_id AND t.owner_id=v.author_id
                  AND author.disabled_at IS NULL AND 'coordinator'=ANY(author.roles)
                  AND u.id<>author.id AND u.person_id<>author.person_id
                  AND NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=u.id AND x.role='coordinator'
                    AND x.scope IN ('events','intake') AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                  AND NOT EXISTS (SELECT 1 FROM (VALUES('events'),('intake')) s(scope)
                    WHERE NOT EXISTS (SELECT 1 FROM public.assignment x WHERE x.agency_id=t.agency_id
                    AND x.case_id=t.case_id AND x.agency_user_id=author.id AND x.role='coordinator'
                    AND x.scope=s.scope AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now)))
                  AND v.st_known_at<=v_now AND v.bt_effective_at<=v_now
                  AND v.id<>original.id AND EXISTS (
                    WITH RECURSIVE lineage(id,prev_event_id) AS (
                        SELECT v.id,v.prev_event_id
                        UNION
                        SELECT e.id,e.prev_event_id FROM public.event e JOIN lineage l ON e.id=l.prev_event_id
                        WHERE e.agency_id=t.agency_id AND e.case_id=t.case_id
                    ) SELECT 1 FROM lineage WHERE id=original.id)
                  AND NOT EXISTS (SELECT 1 FROM public.event successor WHERE successor.agency_id=v.agency_id
                    AND successor.case_id=v.case_id AND successor.prev_event_id=v.id)
                FOR SHARE OF t,c,r,original,v,child,author;
                IF NOT FOUND THEN RAISE EXCEPTION 'Current independent reconciliation target unavailable' USING ERRCODE='42501'; END IF;
                SELECT coalesce(max(r.version),0) INTO version FROM public.intake_milestone_reconciliation r
                    WHERE r.agency_id=m.agency_id AND r.task_id=p_task AND r.event_id=p_event;
                RETURN jsonb_build_object('agency',m.agency_id,'actor',m.actor_id,'target',target,
                    'targetHash',encode(sha256(convert_to(target::text,'UTF8')),'hex'),'reviewVersion',version);
            END;
            $function$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Referral milestone closures must be preserved.");
}
