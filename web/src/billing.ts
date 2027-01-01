import type { LineDeposit, LineMoney } from './deposits';
import type { LineAuthority } from './billingAuthority';
import type { OutcomeView } from './payerOutcomes';
import type { FilingClock, ReleaseCheck } from './releaseChecks';

export interface RevenueLine {
  lineId: string; caseId: string; serviceId: string;
  revision: number; state: string; serviceDate: string;
  computedMinutes: number; countedMinutes: number;
  units: number | null; amount: number | null;
  traceCount: number; holdReasons: string[];
  submissionId: string | null; submittedAmount: number | null;
  paidAmount: number; paymentCount: number; remainingUnits: number | null;
  previousLineId: string | null; correctedAmount: number | null;
  correctionDifference: number | null; originalPaidAmount: number | null;
  paidDifference: number | null;
}

export interface BillingDetail {
  line: RevenueLine;
  policyId: string; policyVersion: number;
  rateId: string; rateVersion: number;
  knownAsOf: string; timeZone: string; currency: string;
  trace: { eventId: string; disposition: string;
    observedMinutes: number; countedMinutes: number }[];
  sourceEntries: {
    id: string;
    kind: string;
    channel: string;
    authorId: string;
    start: string | null;
    end: string | null;
    previousEventId: string | null;
    sourceBlobId: string | null;
    recordedMinutes: number | null;
  }[];
  calculationHolds: { eventId: string; reason: string }[];
  registeredEvidence: { id: string; kind: string; sourceBlobId: string;
    eventId: string | null; effectiveAt: string; createdAt: string;
    amount: number | null }[];
  nextStep: string;
  netPaidAmount: number; reversedAmount: number; difference: number | null;
  correctionLineId: string | null;
  transfers: { attemptId: string; destination: string; status: TransferStatus;
    receiptReference: string | null; reason: string | null; knownAt: string }[];
  payments: { remittanceId: string; amount: number; effectiveAt: string;
    knownAt: string; evidenceId: string }[];
  reversals: { reversalId: string; amount: number; reason: string;
    effectiveAt: string; knownAt: string; evidenceId: string }[];
  resolution: { disposition: string; reason: string; knownAt: string; evidenceId: string } | null;
  references: Record<string, { reference: string | null; note: string | null; reviewerId: string }>;
  history: { revision: number; operation: string; state: string; at: string; actorId: string }[];
  auditExport: { id: string; at: string; actorId: string; includesLastChange: boolean } | null;
  authority: LineAuthority;
  checks: ReleaseCheck[];
  filing: FilingClock;
  outcomes: OutcomeView;
  money: LineMoney;
  deposits: LineDeposit[];
}

export type TransferStatus = 'Prepared' | 'Sent' | 'Received' | 'Rejected' | 'ReconciliationRequired';

export interface BillingOverviewLine {
  lineId: string; caseId: string; serviceId: string; serviceDate: string;
  revision: number; state: string; units: number | null; amount: number | null;
  submissionId: string | null; submittedAmount: number | null;
  paidAmount: number; reversedAmount: number; difference: number | null;
  previousLineId: string | null; correctionLineId: string | null; nextStep: string;
}

export interface BillingCandidate {
  caseId: string; day: string; activities: number; confirmed: number;
  recordedMinutes: number; serviceIds: string[]; holds: string[];
}

export interface BillingResult {
  line: RevenueLine; outcome: string; reason: string | null;
}

export type BillingOperation = 'refresh' | 'validate' | 'hold' | 'release' | 'correct'
  | 'submit' | 'post_payment' | 'reconcile' | 'transfer' | 'reverse' | 'close';

export const money = (value: number | null, currency = 'USD') => value === null ? '-' :
  new Intl.NumberFormat('en-US', { style: 'currency', currency }).format(value);

export const lineLink = (lineId: string) => `/billing/lines/${encodeURIComponent(lineId)}`;

const states: Record<string, string> = {
  RemittanceRecorded: 'Payment recorded', ReconciliationReview: 'Payment difference',
  CorrectionReview: 'Correction review'
};
export const stateLabel = (state: string) => states[state] ?? state;

const steps: Record<string, string> = {
  resolve_calculation: 'Resolve the calculation holds, then refresh',
  await_eligibility: 'Supervisor: approve eligibility',
  validate: 'Validate eligibility', release: 'Release',
  await_submission_approval: 'Supervisor: approve submission',
  submit: 'Record submission', record_delivery: 'Record the delivery to the payer',
  await_receipt: 'Payer: confirm receipt', deliver_again: 'Deliver again',
  resolve_delivery: 'Find out whether the claim arrived',
  await_remittance: 'Payer: remittance', post_payment: 'Post payment',
  reconcile: 'Reconcile', await_decision: 'Supervisor: decide on the difference',
  reverse: 'Record reversal', correct: 'Record correction', close: 'Close the review',
  none: 'Nothing open'
};
export const stepLabel = (step: string) => steps[step] ?? step;

const evidenceKinds: Record<string, string> = {
  interval: 'Activity time confirmed', allocation: 'Single-child allocation confirmed',
  duplicate_resolution: 'Duplicate resolved', eligibility: 'Eligibility approved', release_check: 'Release check', route_review: 'Route review',
  submission: 'Submission approved', payment: 'Remittance confirmed',
  reversal: 'Reversal confirmed', adjustment: 'Difference decided',
  correction: 'Signed correction confirmed', opening_balance: 'Opening balance'
};
export const evidenceLabel = (kind: string) => evidenceKinds[kind] ?? kind;

export const dispositionLabel = (value: string) => value === 'difference_accepted'
  ? 'Accept the difference' : value === 'settled_with_payer' ? 'Settled with the payer' : value;

export const billingPath = (lineId: string) =>
  `/api/workspace/billing/lines/${encodeURIComponent(lineId)}`;
