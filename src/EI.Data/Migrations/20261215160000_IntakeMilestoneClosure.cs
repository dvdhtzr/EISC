using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

[DbContext(typeof(EiscDbContext))]
[Migration("20261215160000_IntakeMilestoneClosure")]
public sealed class IntakeMilestoneClosure : Migration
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
                    'mde_submission_checklist',
                    'mde_signed_evaluation_consent',
                    'mde_eihub_summary',
                    'mde_report',
                    'mde_summary',
                    'mde_telehealth_consent',
                    'mde_delay_documentation',
                    'mde_outside_evaluation',
                    'mde_family_assessment'));

            ALTER TABLE case_stage_evidence
                ADD CONSTRAINT stage_evidence_visit_binding
                CHECK (
                    (
                        kind IN (
                            'verified_first_visit',
                            'verified_change_request',
                            'verified_prior_visit',
                            'verified_packet_transfer')
                        AND service_id IS NOT NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN (
                            'verified_cpse_notification',
                            'verified_ei_closure',
                            'verified_initial_contact',
                            'verified_initial_appointment')
                        AND service_id IS NULL
                        AND event_id IS NOT NULL
                    )
                    OR (
                        kind IN (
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
                            'mde_family_assessment')
                        AND service_id IS NULL
                    )
                );

            -- An independently registered review must name the current exact report.
            -- The occurrence date is never replaced by review or closure time.
            CREATE FUNCTION eisc_intake_completion_review(p_task text,p_event text,p_actor text)
            RETURNS text LANGUAGE sql VOLATILE SET search_path=pg_catalog,public,pg_temp AS $$
                SELECT CASE WHEN count(*)=1 THEN min(e.id) ELSE NULL END
                FROM public.task t
                JOIN public."case" c ON c.agency_id=t.agency_id AND c.id=t.case_id
                JOIN public.agency a ON a.id=t.agency_id
                JOIN public.event v ON v.agency_id=t.agency_id AND v.case_id=t.case_id AND v.id=p_event
                JOIN public.person p ON p.agency_id=v.agency_id AND p.id=v.participant_id
                JOIN public.case_stage_evidence e ON e.agency_id=t.agency_id AND e.case_id=t.case_id AND e.event_id=v.id
                JOIN public.blob b ON b.agency_id=e.agency_id AND b.id=e.blob_id
                JOIN public.user_account u ON u.agency_id=e.agency_id AND u.id=e.reviewer_id
                JOIN public.user_account actor_account ON actor_account.agency_id=t.agency_id AND actor_account.id=p_actor
                WHERE t.agency_id=current_setting('eisc.agency_id',true)
                  AND t.id=p_task AND t.owner_id=p_actor AND t.status='open'
                  AND t.kind IN ('initial_contact','initial_appointment') AND t.service_id IS NULL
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
                  AND v.author_id=p_actor AND v.kind='service_coordination' AND v.channel IN ('live_phone','in_person')
                  AND p.kind='parent' AND p.verified_identity
                  AND v.bt_effective_at<=clock_timestamp() AND v.st_known_at<=clock_timestamp()
                  AND (v.bt_effective_at AT TIME ZONE a.iana_tz)::date>=c.referral_date
                  AND (v.start_ts IS NULL OR (v.start_ts<=clock_timestamp() AND
                      (v.start_ts AT TIME ZONE a.iana_tz)::date=(v.bt_effective_at AT TIME ZONE a.iana_tz)::date))
                  AND (v.end_ts IS NULL OR v.end_ts<=clock_timestamp())
                  AND (v.start_ts IS NULL OR v.end_ts IS NULL OR v.end_ts>v.start_ts)
                  AND v.papone_json->'content'->>'participantId'=v.participant_id
                  AND length(btrim(v.papone_json->'content'->>'participantResponse'))>0
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.confirmed_facts) f
                      WHERE f->>'attributedTo'='parent')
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
            $$;
            REVOKE ALL ON FUNCTION eisc_intake_completion_review(text,text,text) FROM PUBLIC;

            CREATE FUNCTION eisc_guard_intake_close_receipt()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.task t WHERE t.agency_id=NEW.agency_id
                    AND t.id=NEW.task_id AND t.kind IN ('initial_contact','initial_appointment')) THEN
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
            $$;
            CREATE TRIGGER intake_close_receipt_guard BEFORE INSERT ON task_close_receipt
                FOR EACH ROW EXECUTE FUNCTION eisc_guard_intake_close_receipt();
            CREATE FUNCTION eisc_require_intake_close_transition()
            RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM public.task t WHERE t.agency_id=NEW.agency_id
                    AND t.id=NEW.task_id AND t.kind IN ('initial_contact','initial_appointment')
                    AND (t.status<>'closed' OR t.closing_evidence_event_id IS DISTINCT FROM NEW.event_id))
                THEN RAISE EXCEPTION 'Intake receipt requires atomic task closure' USING ERRCODE='23514'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE CONSTRAINT TRIGGER intake_close_transition_guard AFTER INSERT ON task_close_receipt
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION eisc_require_intake_close_transition();
            CREATE OR REPLACE FUNCTION eisc_guard_task_closure()
            RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, public
            AS $$
            BEGIN
                IF OLD.kind NOT IN (
                       'coordinator_followup',
                       'confirm_first_visit',
                       'obtain_signed_health_evidence',
                       'initial_contact','initial_appointment')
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
                              OLD.kind IN ('initial_contact','initial_appointment')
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
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Reviewed intake history must be preserved.");
}
