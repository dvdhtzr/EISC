export type VisitState = 'planned' | 'uncertain' | 'cancelled' | 'completed';
export type Place = 'home' | 'telehealth' | 'center' | 'community';

export interface Visit {
  id: string;
  start: string;
  minutes: number;
  place: Place;
  evaluatorId: string;
  plannedBy: string;
  plannedAt: string;
  state: VisitState;
  canCancel: boolean;
  canComplete: boolean;
  outcome: null | { outcome: 'cancelled' | 'completed'; cancelledBy: Canceller | null; note: string; by: string; at: string };
}

export type Canceller = 'family' | 'agency' | 'evaluator';

export interface Measurement { domain: string; instrument: string; unit: string }

export interface ReportDetails {
  childName: string;
  birthDate: string;
  evaluatedOn: string;
  ageMonths: number | null;
  measurements: Measurement[];
  by: string;
  at: string;
}

export interface Report {
  documentId: string;
  kind: string;
  filedAt: string;
  status: 'waiting' | 'verified' | 'rejected';
  canEnter: boolean;
  details: ReportDetails | null;
}

export type FlagKind = 'child_name' | 'birth_date' | 'evaluation_date' | 'age' | 'instrument' | 'unit';

export interface Flag { kind: FlagKind; subject: string | null; documents: { id: string; kind: string; value: string }[] }

export interface Visits {
  caseId: string;
  childName: string;
  isOpen: boolean;
  plans: boolean;
  evaluates: boolean;
  reviews: boolean;
  evaluators: string[];
  counts: Record<VisitState, number>;
  visits: Visit[];
  // Only evaluators and supervisors see what the reports say.
  reports: Report[] | null;
  flags: Flag[] | null;
}

export const places: Record<Place, string> = { home: 'At home', telehealth: 'By telehealth', center: 'At a center', community: 'In the community' };

export const states: Record<VisitState, string> = {
  planned: 'Planned', uncertain: 'Uncertain', cancelled: 'Cancelled', completed: 'Completed'
};

export const cancellers: Record<Canceller, string> = { family: 'The family', agency: 'The agency', evaluator: 'The evaluator' };

export const flagLabels: Record<FlagKind, string> = {
  child_name: 'Name of the child', birth_date: 'Birth date', evaluation_date: 'Date of the evaluation', age: 'Age',
  instrument: 'Instruments', unit: 'Unit of a result'
};
