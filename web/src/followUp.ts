import type { Discipline } from './plan';

export type ReviewKind = 'six_month' | 'annual';
export type ReviewStatus = 'held' | 'booked' | 'late' | 'due' | 'later';
export type WithdrawalAction = 'provider_told' | 'visits_stopped' | 'family_told';

export interface PlanReview {
  planId: string;
  kind: ReviewKind;
  dueOn: string;
  bookedOn: string | null;
  heldOn: string | null;
  status: ReviewStatus;
  steps: { step: 'booked' | 'held'; occurredOn: string; note: string | null; by: string; at: string }[];
}

export interface ProgressReport {
  id: string;
  serviceId: string;
  discipline: Discipline;
  askedOf: string;
  askedOn: string;
  reason: string;
  enteredBy: string;
  status: 'asked' | 'received';
  receivedOn: string | null;
  receivedNote: string | null;
}

export interface Withdrawal {
  consentId: string;
  serviceId: string;
  discipline: Discipline;
  purpose: string;
  withdrawnOn: string;
  recordedOn: string;
  followUp: { doneOn: string; actions: WithdrawalAction[]; note: string; by: string; at: string } | null;
}

export interface PlanFollowUp {
  caseId: string;
  hasAccess: boolean;
  childName: string;
  isOpen: boolean;
  today: string;
  records: boolean;
  followsConsent: boolean;
  plan: { id: string; version: number; effectiveFrom: string; effectiveTo: string | null } | null;
  services: { id: string; discipline: Discipline }[];
  reviews: PlanReview[];
  reports: ProgressReport[];
  withdrawals: Withdrawal[];
}

export const reviewKinds: Record<ReviewKind, string> = { six_month: 'Six-month review', annual: 'Yearly review' };

export const reviewStatus: Record<ReviewStatus, string> = {
  held: 'Held', booked: 'Booked', late: 'Late: book it now', due: 'Due: book it', later: 'Not due yet'
};

export const withdrawalActions: Record<WithdrawalAction, string> = {
  provider_told: 'The provider was told', visits_stopped: 'Visits were stopped', family_told: 'The family was told what happens next'
};
