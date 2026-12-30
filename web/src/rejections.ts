import { ApiError } from './auth';

// Why the service refused a save. Nothing was recorded in any of these cases.
const reasons: Record<string, string> = {
  contact_already_corrected:
    'This note was already corrected, possibly in another window. Refresh, then correct the current version.',
  case_closed: 'The case is closed, so nothing new can be recorded on it.',
  task_already_closed: 'This task is already closed. Refresh to see the closing evidence.',
  commitment_changed:
    'The contact behind this follow-up was corrected and no longer states the same commitment. A supervisor must review it.',
  evidence_superseded:
    'The selected evidence was replaced by a newer version. Refresh and select the current one.',
  evidence_already_used: 'The selected evidence already closed another task.',
  independent_review_required:
    'A supervisor has not verified this evidence yet. The task stays open until they do.',
  first_visit_already_confirmed: 'The first visit for this service is already confirmed.',
  health_evidence_already_verified:
    'Signed health evidence is already verified. No follow-up is needed.',
  first_visit_task_exists: 'This service already has a first-visit task. Refresh to see it.',
  service_start_dates_missing:
    'The deadline cannot be calculated yet. Record the service-start dates for this service first.',
  supervision_case_changed:
    'The case changed, or its current records do not allow this. Refresh and review the case before trying again.',
  billing_line_changed:
    'The billing line changed, or no longer needs this. Refresh and review the current record.',
  billing_day_unavailable: 'This day is already calculated or billed, or has no billable activity.',
  billing_day_held: 'This day cannot be calculated yet. Refresh to see what is missing.',
  billing_attempt_unresolved:
    'The last delivery has no rejection, so a second one could create a double claim. Record its outcome first.',
  billing_reference_used: 'This reference is already recorded on another entry.',
  billing_decision_outdated:
    'The line changed after the supervisor decided. The supervisor must review the current record.',
  billing_correction_held:
    'The corrected day is still on hold. A supervisor must confirm the time of the corrected activity first.',
  billing_activity_changed: 'This activity was corrected. Refresh and review the current version.',
  billing_activity_confirmed: 'This activity is already confirmed.',
  billing_activity_unconfirmed: 'Confirm the time of both activities first.',
  billing_activity_incomplete: 'This activity has no complete start and end time. It must be corrected first.',
  billing_own_work: 'You recorded this work yourself. Another supervisor must review it.',
  billing_time_too_early: 'The time is earlier than the record it belongs to.',
  billing_reversal_too_large: 'The reversal is larger than the payments that are recorded.',
  policy_request_reused: 'This proposal was already saved with other content. Send it again as a new proposal.',
  policy_rule_id_used: 'This value belongs to another rule or signing system. Propose a separate value.',
  policy_value_changed:
    'Another version was approved after this was proposed. Withdraw this proposal and propose the change again.',
  policy_period_overlaps:
    'Another rule already covers some of these dates. Change that rule, or choose dates that do not overlap.',
  policy_proposal_decided: 'Someone already decided on this proposal. Reload the page to see the decision.',
  followup_already_assigned: 'The health-evidence follow-up is already assigned. Refresh to see it.'
};

export function rejectionReason(code: string | null | undefined): string | undefined {
  return code ? reasons[code] : undefined;
}

export function rejectionMessage(failure: ApiError): string {
  return rejectionReason(failure.code) ?? (
    failure.status === 403
      ? 'You do not have the assignment this needs.'
      : failure.status === 409
        ? 'The case changed since you opened it. Refresh, review the current records, then try again.'
        : 'Some entries were not accepted. Review them and try again.');
}
