export type OutcomeKind = 'rejected' | 'accepted' | 'denied' | 'partly_paid' | 'paid' | 'corrected';
export type Responsible = 'coordinator' | 'supervisor' | 'biller';

export interface ReasonCode { code: string; text: string }

export interface PayerOutcome {
  id: string; attemptId: string; outcome: OutcomeKind; decidedOn: string; reference: string;
  reasons: ReasonCode[]; responsible: Responsible | null; missing: string | null;
  corrects: string | null; correction: string | null; note: string | null; recordedBy: string; at: string;
}

// The payer's decisions on a line and what they allow next.
export interface OutcomeView {
  attemptId: string | null;
  received: boolean;
  latest: OutcomeKind | null;
  resend: 'blocked' | 'corrected' | null;
  outcomes: PayerOutcome[];
  denialId: string | null;
  routeReviewable: boolean;
  routeReview: { id: string; outcomeId: string; route: string; reference: string; note: string | null;
    reviewerId: string; at: string } | null;
}

export const outcomeLabels: Record<OutcomeKind, string> = {
  rejected: 'Rejected', accepted: 'Accepted', denied: 'Denied', partly_paid: 'Partly paid', paid: 'Paid',
  corrected: 'Corrected'
};

export const responsibleLabels: Record<Responsible, string> = {
  coordinator: 'The coordinator', supervisor: 'The supervisor', biller: 'The biller'
};

// A rejection, denial or partial payment keeps the payer's codes and names who must supply what is missing.
export const needsReasons = (kind: OutcomeKind | '') =>
  kind === 'rejected' || kind === 'denied' || kind === 'partly_paid';
