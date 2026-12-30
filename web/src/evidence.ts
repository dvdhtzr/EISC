import type { DocumentKind } from './documents';
import { humanize, taskLabel } from './queue';

export type Area = 'stage' | 'intake' | 'reconciliation' | 'signing';

export interface EvidenceItem {
  area: Area;
  subject: string;
  detail: string | null;
  kind: string;
  about: string | null;
  occurredAt: string | null;
  status: 'waiting' | 'verified' | 'rejected';
  // The document is null for a decision that was made with the offline command.
  reviews: { id: string; decision: 'verified' | 'rejected'; finding: string; by: string; at: string; document: string | null }[];
}

export interface EvidenceDocument {
  id: string;
  label: string;
  kind: DocumentKind;
  status: 'waiting' | 'verified' | 'rejected';
  state: string;
  mediaType: string;
  openedByMe: boolean;
  filedByMe: boolean;
}

export interface SigningSystem { policyId: string; policyVersion: number; system: string }

export interface CaseEvidence {
  caseId: string;
  childName: string;
  isOpen: boolean;
  items: EvidenceItem[];
  documents: EvidenceDocument[];
  signingSystems: SigningSystem[];
}

type Note = { authorName?: string | null; content?: Record<string, string | null> } | null;

// Only the members of the area are set.
export interface EvidenceFacts {
  referralDate?: string;
  coordinatorId?: string;
  planEffectiveFrom?: string | null;
  registered?: { occurredAt: string; endedAt: string | null; reviewerId: string; consumed: boolean } | null;
  occurredAt?: string;
  originalOccurredAt?: string;
  participantName?: string | null;
  authorId?: string;
  facts?: { id: string; text: string; attributedTo: string }[];
  note?: Note;
  eligibleForVerification?: boolean;
  record?: { created_at: string; bt_effective_at: string; papone_json: Note };
}

export interface EvidenceTarget { target: EvidenceFacts; targetHash: string; reviewVersion: number }

export interface EvidenceEntries {
  decision: 'verified' | 'rejected';
  finding: string;
  occurredAt?: string;
  endedAt?: string;
  noteHash?: string;
  signerId?: string;
  signedAt?: string;
  receipt?: string;
  policyId?: string;
  policyVersion?: number;
}

const stages: Record<string, { title: string; time: string }> = {
  signed_health_evidence: { title: 'Signed health form', time: 'Signed on' },
  verified_first_visit: { title: 'First visit', time: 'Visit started' },
  written_opt_out: { title: 'Written opt-out from the preschool notification', time: 'Signed by the family on' },
  verified_cpse_notification: { title: 'Preschool notification', time: 'Notification sent on' },
  verified_ei_closure: { title: 'Approval to close the case', time: 'Approved on' }
};

export const stageTime = (item: EvidenceItem) => stages[item.kind]?.time ?? 'Happened on';

const milestones: Record<string, string> = {
  initial_contact: 'First contact with the family',
  initial_appointment: 'First appointment'
};

export function evidenceTitle(item: EvidenceItem): string {
  if (item.area === 'signing') return `Signature on the note: ${item.about || 'no purpose recorded'}`;
  if (item.area !== 'stage') return `${milestones[item.kind] ?? taskLabel(item.kind)}${item.area === 'reconciliation' ? ', corrected note' : ''}`;
  return (stages[item.kind]?.title ?? humanize(item.kind)) + (item.about ? `: ${humanize(item.about).toLowerCase()}` : '');
}

export const evidenceKey = (item: EvidenceItem) => [item.area, item.subject, item.detail ?? ''].join('|');

export const evidenceStatus = { waiting: 'Not verified', verified: 'Verified', rejected: 'Rejected, needs another document' };

export const groups: { title: string; areas: Area[]; empty: string }[] = [
  { title: 'Intake milestones', areas: ['intake', 'reconciliation'], empty: 'No recorded milestone is waiting for evidence.' },
  { title: 'Service, transition and closing', areas: ['stage'], empty: 'Nothing on this case needs this evidence.' },
  { title: 'Signed contact notes', areas: ['signing'], empty: 'No contact note of another person was found.' }
];
