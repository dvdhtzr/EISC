import type { Discipline } from './plan';

export type ChangeKind = 'frequency' | 'provider' | 'setting' | 'supplemental_evaluation';
export type ChangeStep = 'submitted' | 'pending' | 'returned' | 'denied' | 'approved' | 'family_informed';
export type ChangeStatus = 'requested' | 'submitted' | 'pending' | 'returned' | 'denied' | 'approved' | 'in_effect';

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
  waitingFor: 'plan_change_decision' | 'plan_change_rights' | 'plan_change_official' | 'plan_change_official_review' | 'plan_change_effective' | null;
  open: boolean;
  next: ChangeStep[];
  steps: ChangeStepRecord[];
  canEnterOfficial: boolean;
  official: OfficialChange | null;
}

export interface PlannedService {
  id: string;
  discipline: Discipline;
  frequency: string;
  minutes: number;
  mode: string;
  location: string;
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
  documents: { id: string; label: string; kind: 'family_plan' | 'authorization' }[];
  billingFlags: BillingFlag[];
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
  plan_change_official: 'Nothing changes until the official plan and authorization are entered.',
  plan_change_official_review: 'A supervisor compares the official plan and authorization with the request and the consent.',
  plan_change_effective: 'The official change is approved. Put it in effect on or after its date.'
};

export interface ChangeDocument { id: string; label: string; kind: 'family_plan' | 'authorization'; mediaType: string; openedByMe: boolean }

export interface OfficialChange {
  id: string;
  status: 'pending' | 'approved' | 'rejected';
  effectiveOn: string;
  frequency: string;
  weeklyVisits: number;
  minutes: number;
  mode: string;
  location: string;
  authorizationEndsOn: string;
  authorizationUnits: number;
  enteredBy: string;
  enteredAt: string;
  planDocument: ChangeDocument;
  authorizationDocument: ChangeDocument;
  consent: 'counts' | 'missing';
  canReview: boolean;
  canPutInEffect: boolean;
  review: { decision: 'approved' | 'rejected'; finding: string; by: string; at: string } | null;
  effect: { planVersion: number; authorizationVersion: number; by: string; at: string } | null;
}

export interface BillingFlag { lineId: string; serviceDate: string; reason: 'after_effective_date'; requestId: string; at: string }
