import type { Discipline } from './plan';

export type StartStep = 'draft' | 'filed';

export interface VisitService {
  id: string;
  discipline: Discipline;
  firstVisitOn: string | null;
  startStatus: 'none' | StartStep;
  canFile: boolean;
  startSteps: { step: StartStep; occurredOn: string; reference: string | null; note: string | null; by: string; at: string }[];
  leave: { id: string; provider: string; startsOn: string; endsOn: string | null; note: string; status: 'planned' | 'begun' | 'ended'; by: string; at: string }[];
  missed: number;
  madeUp: number;
  visits: { id: string; missedOn: string; reason: string; by: string; makeUp: { heldOn: string; reference: string; by: string; at: string } | null }[];
  resumptions: { resumedOn: string; reportedBy: string; note: string; by: string; at: string }[];
  delivered: DeliveredVisit[];
}

export type DeliveryMode = 'home' | 'community' | 'facility' | 'telehealth';

// A filed document as a visit shows it: what it was filed as, and what the latest review decided.
export interface VisitDocument {
  documentId: string; label: string; filedAs: string; receivedOn: string;
  status: 'waiting' | 'verified' | 'rejected'; verifiedAs: string | null;
}

export interface DeliveredVisit {
  id: string;
  source: 'session_note' | 'parent';
  visitedOn: string;
  startsAt: string | null;
  minutes: number | null;
  mode: DeliveryMode | null;
  provider: { id: string; name: string; providerNumber: string } | null;
  sessionNote: VisitDocument | null;
  caregiverLog: (VisitDocument & { by: string; at: string }) | null;
  progress: string | null;
  reportedBy: string | null;
  note: string | null;
  void: { reason: string; by: string; at: string } | null;
  by: string;
  at: string;
}

export interface VisitProvider { id: string; name: string; providerNumber: string; discipline: string }

export interface ServiceVisits {
  caseId: string;
  hasAccess: boolean;
  childName: string;
  isOpen: boolean;
  today: string;
  records: boolean;
  services: VisitService[];
  providers: VisitProvider[];
  documents: VisitDocument[];
}

export const leaveStatus: Record<VisitService['leave'][number]['status'], string> = {
  planned: 'Planned, not begun. No interruption is reported yet.',
  begun: 'Begun.',
  ended: 'Ended.'
};

export const modeLabels: Record<DeliveryMode, string> = {
  home: 'At home', community: 'In the community', facility: 'At a facility', telehealth: 'Telehealth'
};

// What a document is for a visit: its verified kind, or that it still waits or was rejected.
export function documentState(document: VisitDocument, kind: 'session_note' | 'caregiver_log'): string {
  if (document.status === 'waiting') return 'waiting for a supervisor to verify it';
  if (document.status === 'rejected') return 'rejected by a supervisor';
  return document.verifiedAs === kind ? 'verified' : 'verified as another kind of document';
}
