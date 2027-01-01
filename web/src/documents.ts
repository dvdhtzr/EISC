export type DocumentKind = 'progress_report' | 'health_form' | 'consent_form' | 'change_form'
  | 'prescription' | 'attendance_page' | 'family_plan' | 'authorization' | 'session_note' | 'caregiver_log' | 'other';

export interface Review {
  id: string;
  decision: 'verified' | 'rejected';
  kind: DocumentKind | null;
  requestId: string | null;
  finding: string;
  by: string;
  at: string;
}

export interface CaseDocument {
  id: string;
  label: string;
  filedAs: DocumentKind;
  // Decided by the latest review, and null before that.
  kind: DocumentKind | null;
  status: 'waiting' | 'verified' | 'rejected';
  receivedOn: string;
  requestId: string | null;
  mediaType: string;
  bytes: number;
  filedBy: string;
  filedAt: string;
  // The version that a decision is about.
  state: string;
  openedByMe: boolean;
  canReview: boolean;
  openings: { by: string; at: string }[];
  reviews: Review[];
}

export interface DocumentRequest {
  id: string;
  kind: DocumentKind;
  label: string;
  recipient: string;
  requestedOn: string;
  requestedBy: string;
  status: 'requested' | 'sent' | 'returned' | 'verified' | 'withdrawn';
  hasDocument: boolean;
  steps: { step: 'sent' | 'returned' | 'withdrawn'; occurredOn: string; reason: string | null; by: string; at: string }[];
}

export interface CaseDocuments {
  caseId: string;
  childName: string;
  isOpen: boolean;
  today: string;
  documents: CaseDocument[];
  requests: DocumentRequest[];
}

export const kindLabels: Record<DocumentKind, string> = {
  progress_report: 'Progress report',
  health_form: 'Health form',
  consent_form: 'Consent form',
  change_form: 'Change form',
  prescription: 'Prescription',
  attendance_page: 'Attendance page',
  family_plan: 'Family plan',
  authorization: 'Service authorization',
  session_note: 'Signed session note',
  caregiver_log: 'Caregiver log',
  other: 'Other document'
};

export const documentStatus = {
  waiting: 'Waiting for a supervisor',
  verified: 'Verified',
  rejected: 'Not usable'
};

export const requestStatus = {
  requested: 'Not sent yet',
  sent: 'Sent, not returned',
  returned: 'Returned, not verified',
  verified: 'Complete',
  withdrawn: 'Withdrawn'
};

export const maximumBytes = 16 * 1024 * 1024;

const extensions: Record<string, string> = { 'application/pdf': '.pdf', 'image/png': '.png', 'image/jpeg': '.jpg' };
export const originalName = (item: Pick<CaseDocument, 'id' | 'mediaType'>, area = 'document') =>
  `EISC-${area}-${item.id.slice(0, 12)}${extensions[item.mediaType] ?? ''}`;

export const size = (bytes: number) =>
  bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
