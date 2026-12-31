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
  document_save_reused: 'This was already saved with other content. Check the page, then try again.',
  document_case_closed: 'The case is closed. Its documents can be read and not changed.',
  document_already_filed: 'This file is already filed on this case, as another kind or for another request.',
  document_type_unsupported: 'This file is not a PDF, PNG or JPEG, or it is empty.',
  document_too_large: 'This file is larger than 16 MB. Choose a smaller one.',
  document_storage_unavailable: 'Documents are not available, because this installation has no document storage.',
  document_integrity_blocked:
    'Blocked. The stored file does not match its recorded fingerprint. Tell your administrator.',
  document_received_too_early: 'The document was received before the request was sent. Check both dates.',
  document_changed: 'The document or the case changed since you opened this page. Reload it, then decide again.',
  document_not_opened: 'Open the original first, also when you correct an earlier decision.',
  document_kind_mismatch: 'The request asks for another kind of document, so this one cannot complete it.',
  document_request_not_sent: 'Record when the request was sent first.',
  document_request_withdrawn: 'This request was withdrawn. Reload the page to see why.',
  document_request_completed: 'Another document already completed this request.',
  document_request_answered: 'A document was already filed for this request, so it cannot be withdrawn.',
  document_step_recorded: 'This step is already recorded. Reload the page to see it.',
  packet_file_known: 'This file is already filed in EISC, on this case or another one. Choose the right file.',
  packet_current_exists: 'This document is already filed. Reload the page, then file a new version of it.',
  packet_verified_elsewhere: 'This is already verified on the Evidence page, so it cannot be filed here.',
  packet_not_replaceable: 'A new version can be filed only after a supervisor decided on the current one. Reload the page.',
  packet_decided: 'Someone already decided on this document. Reload the page to see it.',
  packet_replaced: 'A newer version was filed. Reload the page, then review that one.',
  packet_requirement_changed: 'Someone else decided this in the meantime. Reload the page to see it.',
  packet_checklist_unverified: 'The submission checklist changed or is not verified. A supervisor must verify the current one first.',
  packet_checklist_unopened: 'Open the submission checklist first, then decide.',
  finding_recorded: 'This is already recorded with other content. A change needs a new version of the document.',
  finding_member_ineligible: 'A member of the team lost access to the case or is not verified. Reload the page, then choose again.',
  finding_team_incomplete: 'Choose the disciplines that the plan requires, and at least one evaluator with a qualification for each.',
  finding_team_missing: 'The evaluation team changed or is not recorded. Reload the page, then record the team first.',
  finding_access_incomplete: 'The answers do not fit together. Without an interpreter, the family and the evaluation need the same language.',
  finding_document_changed: 'A newer version was filed, or the team changed. Reload the page.',
  visit_id_reused: 'This visit was saved with other details. Reload the page and plan it again.',
  visit_evaluator_ineligible: 'This evaluator is not assigned to the case any more. Reload the page, then choose again.',
  visit_outcome_recorded: 'Another outcome is already recorded for this visit. It cannot be changed.',
  visit_not_started: 'The visit has not begun yet. Record that it took place afterwards.',
  report_details_recorded: 'Other details are already saved for this report. A change needs a new version of the report.',
  change_request_reused: 'This request was already saved with other details. Reload the page.',
  change_request_open: 'A request for this service is still waiting for a decision. Record its decision first.',
  change_no_plan: 'This case has no approved plan yet.',
  change_step_recorded: 'This step is already recorded with other details. It cannot be changed.',
  change_out_of_order: 'That step does not follow what is recorded. Reload the page to see the current state.',
  change_not_approved: 'The change is not approved yet. Record the approval first.',
  change_official_reused: 'This official change was already saved with other details. Reload the page.',
  change_official_open: 'An official change for this request is already entered. Reload the page to see it.',
  change_review_reused: 'This decision was already saved with other details. Reload the page.',
  change_reviewed: 'Another supervisor already decided on this change. Reload the page.',
  change_documents_not_opened: 'Open the official plan and the authorization before you decide.',
  change_consent_missing: 'The family has no signed consent for this service that counts today. It cannot be approved.',
  change_not_yet_effective: 'The change is not in effect yet. Put it in effect on or after its date.',
  change_plan_moved: 'The plan changed since this was entered. Reload the page.',
  review_not_booked: 'Book the review before you record that it was held.',
  review_step_reused: 'This review step was already saved with other details. Reload the page.',
  review_step_recorded: 'This step of the review is already recorded. Reload the page to see it.',
  report_reused: 'This request was already saved with other details. Reload the page.',
  report_received: 'This report is already recorded as received.',
  follow_up_reused: 'The follow-up was already saved with other details. Reload the page.',
  supplemental_event_reused: 'This step of the evaluation was already saved with other details. Reload the page.',
  supplemental_event_recorded: 'This step of the evaluation is already recorded. Reload the page.',
  supplemental_not_authorized: 'The evaluation has no approved authorization yet. Enter the authorization first.',
  supplemental_no_appointment: 'Record the appointment before the evaluation is done.',
  supplemental_authorization_reused: 'The authorization was already saved with other details. Reload the page.',
  supplemental_authorization_open: 'An authorization is already entered for this evaluation. Reload the page.',
  start_status_reused: 'This step of the start-status form was already saved with other details. Reload the page.',
  start_status_recorded: 'This step of the start-status form is already recorded. Reload the page.',
  start_status_no_draft: 'Record the draft before the filing.',
  start_status_no_first_visit: 'The form can be filed only after a verified first visit, and not before it.',
  leave_reused: 'The leave was already saved with other details. Reload the page.',
  missed_visit_reused: 'The missed visit was already saved with other details. Reload the page.',
  missed_visit_recorded: 'A missed visit is already recorded for this service on that day.',
  make_up_recorded: 'A make-up visit is already recorded for this missed visit. Reload the page.',
  transition_notice_reused: 'This notice was already saved with other details. Reload the page.',
  transition_objection_reused: 'This objection was already saved with other details. Reload the page.',
  transition_already_notified: 'The district was already notified, so an objection can no longer stop it. Record it as a note on the case.',
  resumption_reused: 'The resumption was already saved with other details. Reload the page.',
  submission_report_not_ready: 'This version is not ready. It must be the newest, verified, and have the conclusion of the team.',
  submission_out_of_order: 'That step does not follow what is recorded. Reload the page to see the current state.',
  submission_event_recorded: 'This step is already recorded with other details. It cannot be changed.',
  delivery_recorded: 'This delivery is already recorded with other details. It cannot be changed.',
  evidence_changed: 'The case or the evidence changed since you opened this review. Open the review again, then decide.',
  evidence_unavailable:
    'This can no longer be reviewed. The case may be closed, the task may have changed, or a newer version of the note exists.',
  evidence_document_unverified: 'First decide what this document is, on the Documents page. Then use it as evidence.',
  evidence_document_kind: 'Only a document that was verified as a health form can prove this.',
  evidence_time:
    'The time is not possible. It cannot be in the future or before the referral, and a visit must end after it starts, on the same day.',
  evidence_registered: 'This is already verified.',
  evidence_original_rejected: 'This document was already rejected for this. It needs another document.',
  evidence_health_source: 'Another signed health form is already verified for this case.',
  evidence_correction_ineligible:
    'The corrected note changes when the contact happened or who took part, so it cannot support the closed task.',
  evidence_receipt_mismatch:
    'The receipt does not match. Check the note fingerprint, the signer and the time, which must be after the note was written.',
  evidence_receipt_used: 'This receipt already proves the signature of another note.',
  evidence_signing_policy: 'No approved policy value covers this signing system on that date.',
  evidence_consent_scope: 'This date may reveal consent, so it needs the "Consent" assignment on this case.',
  person_not_found: 'EISC knows no verified person with exactly this name. Check the spelling in the document.',
  person_ambiguous: 'Several people have this name. Enter the person ID as well.',
  authority_document_person: 'This document does not name the person yet. Use "Name a person from a document" first.',
  referral_save_reused: 'This was already saved with other content. Check the page, then try again.',
  referral_changed: 'The referral or a similar record changed since you opened this page. Reload it, then decide again.',
  referral_not_opened: 'Open the original first, then decide.',
  referral_admitted: 'This referral was already admitted. Reload the page to see the case.',
  referral_already_verified: 'This referral is already verified. Put it on hold first if something must change.',
  referral_undecided_match:
    'Another referral has the same EI number and no decision yet. Put the wrong one on hold first.',
  referral_match_undecided: 'Say for each child with the same name and birth date whether it is this child.',
  referral_identity_conflict:
    'The identity conflicts with another record, so this referral cannot be admitted. Put it on hold and find out which record is wrong.',
  name_save_reused: 'This was already saved with other content. Check the page, then try again.',
  plan_save_reused: 'This was already saved with other content. Check the page, then try again.',
  plan_exists: 'This case already has a signed plan.',
  plan_pending: 'A plan is already waiting for a supervisor.',
  plan_document_unverified: 'A supervisor must verify this document as the family plan first.',
  plan_authorization_used: 'One of the authorization numbers is already used. Check it on the authorization.',
  plan_decided: 'This was already decided. Reload the page to see it.',
  authorization_document_unverified: 'A supervisor must verify this document as a service authorization first.',
  authorization_exists: 'This service already has an authorization. Reload the page to see it.',
  authorization_pending: 'An authorization for this service is already waiting for a supervisor.',
  offer_save_reused: 'This was already saved with other content. Check the page, then try again.',
  offer_plan_exists: 'This case has a plan now. Record the offer under Staffing.',
  offer_ended: 'This offer was already ended. Reload the page to see it.',
  consent_save_reused: 'This was already saved with other content. Check the page, then try again.',
  consent_pending: 'A consent for this service and purpose is already waiting for a supervisor.',
  consent_document_unverified: 'A supervisor must verify this document as a consent form first.',
  consent_signer_unverified: 'Nobody has verified that this person could sign for this service and purpose on that day, or the coordinator lost access to consent.',
  consent_refused: 'The family refused or withdrew this after the form was signed. A new signature is needed.',
  consent_current: 'A consent for this service and purpose still counts. Withdraw that consent instead.',
  consent_withdrawn: 'This consent was already withdrawn. Reload the page to see it.',
  consent_decided: 'This consent was already decided. Reload the page to see it.',
  assignment_save_reused: 'This was already saved with other content. Check the page, then try again.',
  assignment_checked: 'This assignment was already checked. Reload the page to see it.',
  assignment_facts_changed: 'The facts changed since you opened the page. Reload the page, compare them again, then record the check.',
  assignment_incomplete: 'Some facts are still missing. Record them first, or report a problem.',
  family_save_reused: 'This was already saved with other content. Check the page, then try again.',
  family_changed: 'Somebody changed this entry since you opened the page. Reload the page, then try again.',
  family_date_order: 'This date is before the start of an earlier entry. Check the date, or correct the earlier entry.',
  name_pending: 'Another correction of this name is waiting for a supervisor. Reload the page to see it.',
  name_document_unverified: 'This document is not verified. A supervisor must verify it under Documents first.',
  name_decided: 'Somebody already decided on this correction. Reload the page to see the decision.',
  name_changed: 'The name changed since this correction was proposed. Reject it and propose it again.',
  name_of_another_child:
    'Another child has this name and birth date, and no different EI number tells them apart. Reject the correction and find out who this is.',
  referral_policy_missing:
    'Not admitted. An approved policy value is missing for one of the four intake deadlines. A supervisor can propose it under Policy values.',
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
