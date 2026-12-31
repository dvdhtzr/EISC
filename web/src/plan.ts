export type Discipline = 'speech' | 'special_instruction' | 'physical_therapy' | 'occupational_therapy' | 'service_coordination';
export type Mode = 'home' | 'community' | 'facility' | 'telehealth' | 'coordination';

export interface FirstAuthorization { number: string; startsOn: string; endsOn: string; units: number }

export interface PlanService {
  discipline: Discipline;
  // The family's answer. A declined service is kept here and never becomes a service of the case.
  accepted: boolean;
  weeklyVisits: number | null;
  minutes: number;
  mode: Mode;
  location: string | null;
  authorization: FirstAuthorization | null;
}

export interface PlanContent {
  documentId: string;
  signedOn: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  outcomes: string[];
  services: PlanService[];
}

export interface PlanEntry extends Omit<PlanContent, 'documentId'> {
  id: string;
  status: 'pending' | 'approved' | 'rejected';
  document: { id: string; label: string; mediaType: string; openedByMe: boolean };
  enteredBy: string;
  enteredAt: string;
  canReview: boolean;
  review: { finding: string; by: string; at: string; planId: string | null; planVersion: number | null } | null;
}

export interface LateAuthorization extends FirstAuthorization {
  id: string;
  status: 'pending' | 'approved' | 'rejected';
  serviceId: string;
  discipline: Discipline;
  document: PlanEntry['document'];
  enteredBy: string;
  enteredAt: string;
  canReview: boolean;
  review: { finding: string; by: string; at: string } | null;
}

/** What a therapist or agency offered before the plan. It is a report and never becomes a service. */
export interface EarlyOffer {
  id: string;
  offeredBy: string;
  discipline: Discipline;
  weeklyVisits: number;
  minutes: number | null;
  mode: Mode | null;
  offeredOn: string;
  source: string;
  note: string | null;
  enteredBy: string;
  enteredAt: string;
  canEnd: boolean;
  ended: { reason: 'withdrawn' | 'mistake'; note: string; by: string; at: string } | null;
}

export interface CasePlan {
  caseId: string;
  childName: string | null;
  isOpen: boolean;
  today: string;
  referralDate: string;
  hasAccess: boolean;
  hasPlan: boolean;
  canEnter: boolean;
  documents: { id: string; label: string }[];
  entries: PlanEntry[];
  // Services without an authorization, and what was entered for them after the plan.
  waiting: { id: string; discipline: Discipline }[];
  authorizationDocuments: { id: string; label: string }[];
  authorizations: LateAuthorization[];
  canOffer: boolean;
  offers: EarlyOffer[];
}

export const planStatus = { pending: 'Waiting for a supervisor', approved: 'Approved', rejected: 'Rejected' };

export const disciplines: Record<Discipline, string> = {
  speech: 'Speech therapy', special_instruction: 'Special instruction', physical_therapy: 'Physical therapy',
  occupational_therapy: 'Occupational therapy', service_coordination: 'Service coordination'
};

export const places: Record<Exclude<Mode, 'coordination'>, string> = {
  home: 'At home', community: 'Daycare or another community place', facility: 'At a facility', telehealth: 'By video'
};

export const describeOffer = ({ weeklyVisits, minutes, mode }: EarlyOffer) => [
  `${weeklyVisits} ${weeklyVisits === 1 ? 'visit' : 'visits'} a week offered`, minutes && `${minutes} minutes`,
  mode && mode !== 'coordination' && places[mode].toLowerCase()
].filter(Boolean).join(', ');

export function describeService({ discipline, weeklyVisits, minutes, mode, location }: PlanService) {
  if (discipline === 'service_coordination') return `As authorized, in units of ${minutes} minutes`;
  return `${weeklyVisits} ${weeklyVisits === 1 ? 'visit' : 'visits'} a week, ${minutes} minutes, ${
    mode === 'coordination' ? '' : places[mode].toLowerCase()}${location ? ` (${location})` : ''}`;
}
