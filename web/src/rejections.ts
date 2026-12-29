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
