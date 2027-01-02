import type { Discipline } from './plan';

export type EvaluationKind = 'core' | 'supplemental';
export type HoldOwner = 'coordinator' | 'supervisor' | 'admin';

export interface ClaimHold { code: string; who: HoldOwner }

export type ClaimState = 'held' | 'ready' | 'approved' | 'changed' | 'released' | 'submitted' | 'withdrawn'
  | 'late' | 'needs_correction' | 'remittance_recorded' | 'paid';
export type ClaimNext = 'clear_holds' | 'approve' | 'release' | 'submit' | 'record_relief' | 'record_outcome' | 'correct'
  | 'confirm_remittance' | 'none';

export type PayerOutcome = 'rejected' | 'accepted' | 'denied' | 'partly_paid' | 'paid' | 'corrected';

// The filing limit of a claim: the day it must be submitted by, and any relief the biller recorded.
export interface ClaimFiling {
  today: string;
  dayLimit: string | null;
  limit: string | null;
  daysLeft: number | null;
  reliefDays: number | null;
  relief: { id: string; documentation: string; noticeSentOn: string; acknowledgedOn: string; acknowledgment: string; recordedBy: string } | null;
  holds: ('filing_limit_passed' | 'relief_limit_passed')[];
}

// What the payer decided and paid after the submission. A remittance counts once a supervisor confirms it.
export interface ClaimPayments {
  latest: PayerOutcome | null;
  latestId: string | null;
  needsCorrection: boolean;
  outcomes: {
    id: string; outcome: PayerOutcome; decidedOn: string; reference: string; reasons: { code: string; text: string }[];
    responsible: 'coordinator' | 'supervisor' | 'biller' | null; missing: string | null; correction: string | null; recordedBy: string;
  }[];
  remittances: {
    id: string; paidOn: string; amount: number; allowed: number | null; reference: string; postedBy: string;
    confirmation: { by: string; sourceReference: string } | null;
    deposit: { id: string; bankReference: string; depositedOn: string } | null;
  }[];
  expected: number | null;
  paid: number;
  outstanding: number | null;
  waiting: number;
}

// Where a claim stands: a supervisor approves it, and its biller releases it and records its submission.
export interface ClaimProgress {
  state: ClaimState;
  next: ClaimNext;
  who: HoldOwner | 'biller' | null;
  changedSinceApproval: boolean;
  approval: { by: string; at: string; amount: number; note: string | null } | null;
  release: { by: string; at: string } | null;
  submission: { by: string; at: string; submittedOn: string; reference: string } | null;
  filing: ClaimFiling;
  payments: ClaimPayments;
}

export interface QueuedClaim {
  caseId: string;
  kind: 'evaluation' | 'visit';
  claimId: string;
  name: string;
  serviceOn: string | null;
  amount: number | null;
  state: ClaimState;
  next: ClaimNext;
  who: HoldOwner | 'biller' | null;
}

export const stateLabels: Record<ClaimState, string> = {
  held: 'Held', ready: 'Ready for approval', approved: 'Approved', changed: 'Changed since its approval',
  released: 'Released', submitted: 'Submitted', withdrawn: 'Withdrawn', late: 'Past its filing limit',
  needs_correction: 'Needs a correction', remittance_recorded: 'Remittance to confirm', paid: 'Paid'
};

const nextLabels: Record<ClaimNext, string> = {
  clear_holds: 'Clear the holds', approve: 'Approve', release: 'Release', submit: 'Record the submission',
  record_relief: 'Record filing relief', record_outcome: "Record the payer's decision", correct: 'Record the correction',
  confirm_remittance: 'Confirm the remittance', none: 'Nothing'
};

export const outcomeLabels: Record<PayerOutcome, string> = {
  rejected: 'Rejected', accepted: 'Accepted', denied: 'Denied', partly_paid: 'Partly paid', paid: 'Paid', corrected: 'Corrected'
};

export const nextLabel = (next: ClaimNext, who: QueuedClaim['who']) =>
  next === 'none' ? nextLabels.none : `${nextLabels[next]}: ${who === 'biller' ? 'the biller' : ownerLabels[who ?? 'coordinator']}`;

export interface ClaimEvaluator { accountId: string; name: string; enrolled?: boolean }

// What a claim is worth and what holds it, worked out from the records as they are now.
export interface EvaluationClaimFacts {
  completed: boolean;
  serviceOn?: string;
  zip?: string | null;
  modes?: string[];
  evaluators?: ClaimEvaluator[];
  rate?: { id: string; version: number } | null;
  baseAmount?: number | null;
  modifier?: { id: string; version: number; percent: number; applies: boolean } | null;
  amount?: number | null;
  holds?: ClaimHold[];
}

export interface EvaluationClaim {
  id: string;
  evaluation: EvaluationKind;
  requestId: string | null;
  evaluatorId: string | null;
  openedBy: string;
  openedAt: string;
  facts: EvaluationClaimFacts;
  withdrawal: { reason: string; by: string; at: string } | null;
  progress: ClaimProgress;
}

export interface ClaimableEvaluation {
  evaluation: EvaluationKind;
  requestId: string | null;
  discipline: Discipline | null;
  visits: { completed: number; cancelled: number; open: number } | null;
  completed: boolean;
  claimId: string | null;
}

// What a claim for one delivered visit is worth and what holds it.
export interface VisitClaimFacts {
  serviceOn: string;
  discipline: Discipline;
  mode: string;
  minutes: number;
  authorizedMinutes: number;
  authorizedMode: string;
  zip: string | null;
  provider: { id: string; name: string; providerNumber: string; enrolled: boolean };
  authorization: { id: string; version: number; startsOn: string; endsOn: string; units: number; position: number } | null;
  caregiverLogRequired: boolean;
  rate: { id: string; version: number } | null;
  baseAmount: number | null;
  modifier: { id: string; version: number; percent: number; applies: boolean } | null;
  amount: number | null;
  holds: ClaimHold[];
}

export interface VisitClaim {
  id: string;
  visitId: string;
  openedBy: string;
  openedAt: string;
  facts: VisitClaimFacts;
  withdrawal: { reason: string; by: string; at: string } | null;
  progress: ClaimProgress;
}

export interface ClaimableVisit {
  id: string;
  serviceId: string;
  discipline: Discipline;
  source: 'session_note' | 'parent';
  visitedOn: string;
  startsAt: string | null;
  minutes: number | null;
  mode: string | null;
  reportedBy: string | null;
  provider: string | null;
  withdrawn: boolean;
  claimId: string | null;
}

export interface Claims {
  caseId: string;
  childName: string;
  isOpen: boolean;
  actingAs: 'biller' | 'supervisor';
  today: string;
  evaluators: ClaimEvaluator[];
  evaluations: ClaimableEvaluation[];
  claims: EvaluationClaim[];
  visits: ClaimableVisit[];
  visitClaims: VisitClaim[];
}

export const ownerLabels: Record<HoldOwner, string> = {
  coordinator: 'the coordinator', supervisor: 'a supervisor', admin: 'an administrator'
};

const holdLabels: Record<string, string> = {
  evaluation_report_not_accepted: 'The evaluation report is not accepted yet.',
  evaluation_visit_open: 'A visit of the evaluation has no outcome yet.',
  supplemental_authorization_required: 'The authorization of this evaluation is not approved.',
  evaluation_rate_required: 'No evaluation rate is approved for the day of service.',
  rendering_enrollment_required: 'An evaluator is not enrolled to render services on the day of service.',
  billing_entity_required: 'No billing entity is recorded for the day of service.',
  billing_agreement_required: 'No billing agreement is recorded for the day of service.',
  billing_enrollment_required: 'The agency is not enrolled with the payer route of the child.',
  payer_route_unknown: "The child's insurance is not recorded for the day of service.",
  delivered_visit_withdrawn: 'The visit was withdrawn after the claim was opened.',
  authorization_required: 'The service has no authorization.',
  visit_outside_authorization: 'The visit is outside the period of the authorization.',
  authorization_units_used: 'The authorization has no unit left for this visit.',
  visit_shorter_than_authorized: 'The visit is shorter than the authorized minutes.',
  visit_place_differs: 'The visit was delivered another way than the plan authorizes.',
  session_note_not_verified: 'The session note is not verified yet.',
  caregiver_log_required: 'The visit rate needs a caregiver log, and none is recorded.',
  caregiver_log_not_verified: 'The caregiver log is not verified yet.',
  visit_rate_required: 'No visit rate is approved for this service on the day of the visit.',
  provider_not_enrolled: 'The provider is not on the provider records for the day of the visit.'
};

export const holdLabel = (hold: ClaimHold) =>
  `${holdLabels[hold.code] ?? hold.code} Who acts: ${ownerLabels[hold.who]}.`;
