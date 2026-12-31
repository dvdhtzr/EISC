import type { Discipline } from './plan';

export type ChangeKind = 'frequency' | 'provider' | 'setting' | 'supplemental_evaluation';
export type ChangeStep = 'submitted' | 'pending' | 'returned' | 'denied' | 'approved' | 'family_informed';
export type ChangeStatus = 'requested' | 'submitted' | 'pending' | 'returned' | 'denied' | 'approved';

export interface ChangeStepRecord {
  step: ChangeStep;
  occurredOn: string;
  reference: string | null;
  note: string | null;
  rightsFollowUp: string | null;
  by: string;
  at: string;
}

export interface ChangeRequest {
  id: string;
  kind: ChangeKind;
  serviceId: string | null;
  discipline: Discipline;
  planVersion: number;
  askedBy: string;
  askedOn: string;
  reason: string;
  currentDelivery: string;
  requested: string;
  weeklyVisits: number | null;
  familyPriority: string;
  wantedFrom: string;
  enteredBy: string;
  enteredAt: string;
  status: ChangeStatus;
  waitingFor: 'plan_change_decision' | 'plan_change_rights' | 'plan_change_official' | null;
  open: boolean;
  next: ChangeStep[];
  steps: ChangeStepRecord[];
}

export interface PlannedService {
  id: string;
  discipline: Discipline;
  frequency: string;
  minutes: number;
  mode: string;
  authorization: { id: string; version: number; startsOn: string; endsOn: string; units: number } | null;
}

export interface PlanChanges {
  caseId: string;
  hasAccess: boolean;
  childName: string;
  isOpen: boolean;
  today: string;
  records: boolean;
  plan: { id: string; version: number; effectiveFrom: string; effectiveTo: string | null } | null;
  services: PlannedService[];
  requests: ChangeRequest[];
}

export const kinds: Record<ChangeKind, string> = {
  frequency: 'Visits a week', provider: 'Another provider', setting: 'Another place or way of visiting',
  supplemental_evaluation: 'A supplemental evaluation'
};

export const steps: Record<ChangeStep, string> = {
  submitted: 'Submitted for review', pending: 'Pending', returned: 'Returned', denied: 'Denied', approved: 'Approved',
  family_informed: 'Family told about the decision'
};

export const actions: Record<ChangeStep, string> = {
  submitted: 'Record the submission', pending: 'Record that it is pending', returned: 'Record the return', denied: 'Record the denial',
  approved: 'Record the approval', family_informed: 'Record telling the family'
};

export const waiting: Record<NonNullable<ChangeRequest['waitingFor']>, string> = {
  plan_change_decision: 'Waiting for a decision.',
  plan_change_rights: 'Tell the family about the decision and their rights.',
  plan_change_official: 'Nothing changes until the official plan and authorization are entered.'
};
