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
    eventId: string | null; effectiveAt: string; createdAt: string }[];
}

export interface BillingResult {
  line: RevenueLine; outcome: string; reason: string | null;
}

export type BillingOperation = 'refresh' | 'validate' | 'hold' | 'release' | 'correct';

export const billingPath = (lineId: string) =>
  `/api/workspace/billing/lines/${encodeURIComponent(lineId)}`;
