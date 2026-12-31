import type { DocumentKind } from './documents';
import { humanize, taskLabel } from './queue';
import { consentPurposes } from './consent';

export type Area = 'stage' | 'intake' | 'reconciliation' | 'signing' | 'staffing';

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

export type AuthorityDecision = 'authorized' | 'hold' | 'revoked';
export type AuthorityStatus = AuthorityDecision | 'not_started' | 'ended' | 'review_required';

export interface DecisionMakers {
  // False only on a prepared demo case without any decision.
  required: boolean;
  // The documents are the verified ones that name the person.
  people: { id: string; name: string; documents: string[] }[];
  services: { id: string; discipline: string }[];
  purposes: string[];
  decisions: {
    personId: string; personName: string; serviceId: string; discipline: string; purpose: string; relationship: string;
    validFrom: string; validUntil: string | null; status: AuthorityStatus;
    reviews: { version: number; decision: AuthorityDecision; finding: string; by: string; at: string; document: string | null }[];
  }[];
}

export interface AuthorityTarget {
  target: { personId: string; personName: string; personKind: string; childName: string; childBirthDate: string | null;
    discipline: string; purpose: string };
  targetHash: string;
  reviewVersion: number;
}

export interface AuthorityEntries {
  relationship: string;
  decision: AuthorityDecision;
  validFrom: string;
  validUntil: string | null;
  finding: string;
}

export interface CaseEvidence {
  caseId: string;
  childName: string;
  isOpen: boolean;
  items: EvidenceItem[];
  documents: EvidenceDocument[];
  signingSystems: SigningSystem[];
  // False hides the dates of a service start, which may reveal consent.
  reviewsTiming: boolean;
  decisionMakers: DecisionMakers;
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
  reporterId?: string;
  report?: {
    Anchors?: Record<string, string | null>;
    SourceReference?: string;
    ProviderId?: string;
    Report?: { ReportedAt: string };
  };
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

const staffing: Record<string, { title: string; anchor?: string }> = {
  parent_signature: { title: 'Parent signature date', anchor: 'ParentSignatureOn' },
  written_consent: { title: 'Written consent date', anchor: 'WrittenConsentOn' },
  projected_initiation: { title: 'Projected start date', anchor: 'ProjectedInitiationOn' },
  later_projection: { title: 'Later projected start date', anchor: 'LaterProjectionOn' },
  device_applicability: { title: 'Device or ordinary service', anchor: 'DeviceApplicability' },
  exception_disposition: { title: 'Reason for a later start' },
  delivery: { title: 'Reported start of the service' }
};

export const reportedValue = (item: EvidenceItem, facts: EvidenceFacts) =>
  facts.report?.Anchors?.[staffing[item.kind]?.anchor ?? ''];

export function evidenceTitle(item: EvidenceItem): string {
  if (item.area === 'staffing')
    return `${staffing[item.kind]?.title ?? humanize(item.kind)}: ${humanize(item.about ?? '').toLowerCase()}`;
  if (item.area === 'signing') return `Signature on the note: ${item.about || 'no purpose recorded'}`;
  if (item.area !== 'stage') return `${milestones[item.kind] ?? taskLabel(item.kind)}${item.area === 'reconciliation' ? ', corrected note' : ''}`;
  return (stages[item.kind]?.title ?? humanize(item.kind)) + (item.about ? `: ${humanize(item.about).toLowerCase()}` : '');
}

export const evidenceKey = (item: EvidenceItem) => [item.area, item.subject, item.detail ?? ''].join('|');

export const evidenceStatus = { waiting: 'Not verified', verified: 'Verified', rejected: 'Rejected, needs another document' };

export const groups: { title: string; areas: Area[]; empty: string }[] = [
  { title: 'Intake milestones', areas: ['intake', 'reconciliation'], empty: 'No recorded milestone is waiting for evidence.' },
  { title: 'Service, transition and closing', areas: ['stage'], empty: 'Nothing on this case needs this evidence.' },
  { title: 'Signed contact notes', areas: ['signing'], empty: 'No contact note of another person was found.' },
  { title: 'Staffing reports', areas: ['staffing'], empty: 'No staffing report of another person needs evidence.' }
];

export const relationships: Record<string, string> = {
  parent: 'Parent',
  guardian: 'Guardian',
  foster_caregiver: 'Foster caregiver',
  other_caregiver: 'Other caregiver',
  authorized_representative: 'Authorized representative',
  unknown: 'Not shown'
};

export const purposeLabel = (purpose: string) => (consentPurposes[purpose] ?? humanize(purpose)).toLowerCase();

export const authorityStatus: Record<AuthorityStatus, { label: string; meaning: string }> = {
  authorized: { label: 'May decide', meaning: 'Can sign a consent for this service and purpose.' },
  not_started: { label: 'Not yet', meaning: 'Cannot sign a consent, because the authority starts on a later day.' },
  ended: { label: 'Ended', meaning: 'Cannot sign a consent, because the last day has passed.' },
  hold: { label: 'On hold', meaning: 'Cannot sign a consent until a supervisor settles the open question.' },
  revoked: { label: 'Withdrawn', meaning: 'Cannot sign a consent, because the authority ended or was withdrawn.' },
  review_required: { label: 'Needs a new decision',
    meaning: 'Cannot sign a consent. The supervisor who decided no longer reviews this case, or the original was replaced.' }
};
