import { browserRequest } from './auth';

export interface Fact {
  id: string;
  text: string;
  attributedTo: string;
}

export interface CaseEvent {
  id: string;
  kind: string;
  authorId: string;
  channel: string;
  start: string | null;
  end: string | null;
  businessEffectiveAt: string;
  systemKnownAt: string;
  confirmedFacts: Fact[];
  sourceBlobId: string | null;
}

export interface CaseTask {
  id: string;
  kind: string;
  ownerId: string;
  serviceId: string | null;
  dueAt: string;
  deadlineBasis: string;
  status: string;
  version: number;
  closingEvidenceEventId: string | null;
}

export interface CaseSnapshot {
  caseId: string;
  childName: string | null;
  referralDate: string;
  status: string;
  timeZone: string;
  scopes: string[];
  knownAt: string;
  history: {
    events: CaseEvent[];
    tasks: CaseTask[];
    plans: {
      id: string;
      version: number;
      effectiveFrom: string;
      effectiveTo: string | null;
      documentBlobId: string;
    }[];
    consents: {
      id: string;
      version: number;
      purpose: string;
      serviceId: string;
      signedAt: string;
      revokedAt: string | null;
      evidenceBlobId: string;
    }[];
  };
}

export interface StaffingService {
  serviceId: string;
  discipline: string;
  recordedStatus: string;
  effectiveStatus: string;
  firstVisitConfirmed: boolean;
  firstVisitOn: string | null;
  needsFirstVisitReview: boolean;
  confirmationRequiresReview: boolean;
  staffingHistory: {
    requiresReview: boolean;
    latest: {
      state: string;
      revision: number;
      evidenceEventId: string;
    } | null;
  };
}

export function workspacePath(caseId: string): string {
  return `/api/workspace/cases/${encodeURIComponent(caseId)}`;
}

export function readCase(caseId: string, signal?: AbortSignal) {
  return browserRequest<CaseSnapshot>(
    `${workspacePath(caseId)}/coordinator`, { signal });
}

export function readStaffing(caseId: string, signal?: AbortSignal) {
  return browserRequest<{
    knownAt: string;
    decision: { services: StaffingService[] };
  }>(`${workspacePath(caseId)}/staffing`, { signal });
}
