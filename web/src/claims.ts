import type { Discipline } from './plan';

export type EvaluationKind = 'core' | 'supplemental';
export type HoldOwner = 'coordinator' | 'supervisor' | 'admin';

export interface ClaimHold { code: string; who: HoldOwner }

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
}

export interface ClaimableEvaluation {
  evaluation: EvaluationKind;
  requestId: string | null;
  discipline: Discipline | null;
  visits: { completed: number; cancelled: number; open: number } | null;
  completed: boolean;
  claimId: string | null;
}

export interface Claims {
  caseId: string;
  childName: string;
  isOpen: boolean;
  today: string;
  evaluators: ClaimEvaluator[];
  evaluations: ClaimableEvaluation[];
  claims: EvaluationClaim[];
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
  payer_route_unknown: "The child's insurance is not recorded for the day of service."
};

export const holdLabel = (hold: ClaimHold) =>
  `${holdLabels[hold.code] ?? hold.code} Who acts: ${ownerLabels[hold.who]}.`;
