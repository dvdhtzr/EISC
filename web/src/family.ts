import type { DocumentRequest } from './documents';

export interface NameCorrection {
  id: string;
  oldName: string | null;
  newName: string;
  reason: string;
  proposedBy: string;
  proposedAt: string;
  status: 'pending' | 'approved' | 'rejected';
  document: { id: string; label: string; mediaType: string; openedByMe: boolean };
  canReview: boolean;
  review: { finding: string; by: string; at: string } | null;
  // The change form for the city, opened by the approval.
  form: Pick<DocumentRequest, 'id' | 'status'> | null;
}

export type FamilyKind = 'address' | 'language' | 'caregiver' | 'insurance' | 'notice';
export type FamilyChange = 'new' | 'correction' | 'end';
export type FamilyDetails = Record<string, string | undefined>;

export interface FamilyEntry {
  id: string;
  kind: FamilyKind;
  // The same for every entry about one caregiver, insurance or notice.
  subject: string;
  change: FamilyChange;
  validFrom: string;
  details: FamilyDetails | null;
  source: string;
  by: string;
  at: string;
  replaced: boolean;
  current: boolean;
}

export type PlanAddressStatus = 'same' | 'different' | 'unknown';

export type AssignmentStatus = 'waiting' | 'late' | 'problem' | 'done' | 'no_deadline';

export interface AssignmentCheck {
  status: AssignmentStatus;
  late: boolean;
  dueOn: string | null;
  coordinatorId: string | null;
  // Names the facts that the page shows, so that a check of older facts is refused.
  state: string;
  missing: string[];
  last: { outcome: 'confirmed' | 'problem'; note: string | null; by: string; at: string } | null;
}

export interface FamilyRecord {
  caseId: string;
  childName: string | null;
  birthDate: string | null;
  eiNumber: string | null;
  isOpen: boolean;
  today: string;
  assignment: AssignmentCheck;
  canEdit: boolean;
  records: FamilyEntry[];
  // The address at the latest plan signing, against the current one. For the coordinator of the case.
  planAddress: { status: PlanAddressStatus; signedOn: string; address: FamilyDetails | null; homeServices: number } | null;
  canPropose: boolean;
  // Verified documents that a proposal can name.
  documents: { id: string; label: string }[];
  corrections: NameCorrection[];
}

export const assignmentStatus: Record<AssignmentStatus, string> = {
  waiting: 'Not checked yet.',
  late: 'Not checked in time.',
  problem: 'A problem is open.',
  done: 'Checked.',
  no_deadline: 'Not checked yet. No deadline is approved for this referral date.'
};

export const assignmentFact: Record<string, string> = {
  eiNumber: 'EI number', childName: 'name', birthDate: 'birth date', address: 'address', caregiver: 'caregiver', language: 'language'
};

export const kindName: Record<FamilyKind, string> = {
  address: 'Address', language: 'Language', caregiver: 'Caregiver', insurance: 'Insurance', notice: 'Notice'
};

export const coverage: Record<string, string> = {
  medicaid: 'Medicaid', child_health_plus: 'Child Health Plus', commercial: 'Commercial insurance',
  none: 'No insurance', declined: 'The family did not want to say'
};
// For these there is nothing else to record.
export const withoutPlan = ['none', 'declined'];

export const noticeType: Record<string, string> = {
  family_rights: 'Family rights', insurance: 'Use of insurance', confidentiality: 'Confidentiality', other: 'Another notice'
};

export const noticeMethod: Record<string, string> = { in_person: 'In person', mail: 'By mail', email: 'By email', other: 'Another way' };

export const relationship: Record<string, string> = {
  parent: 'Parent', foster_parent: 'Foster parent', relative: 'Relative', other: 'Other'
};

export const interpreterNeed: Record<string, string> = {
  needed: 'Interpreter needed', not_needed: 'No interpreter needed', unknown: 'Interpreter need not known'
};

export const planAddressText: Record<Exclude<PlanAddressStatus, 'same'>, string> = {
  different: 'The family moved after the plan was signed. Check where services take place.',
  unknown: 'The address at the signing of the plan is not recorded.'
};

export function describeEntry(kind: FamilyKind, details: FamilyDetails | null) {
  if (!details) return 'Not recorded';
  const parts = kind === 'address'
    ? [details.street, details.unit, details.city, `${details.state} ${details.postalCode}`]
    : kind === 'language' ? [details.language]
    : kind === 'insurance' ? [coverage[details.coverage ?? ''], details.insurer, details.memberNumber && `number ${details.memberNumber}`,
      details.holder && `held by ${details.holder}`]
    : kind === 'notice' ? [details.title ?? noticeType[details.notice ?? ''], `to ${details.recipient}`, noticeMethod[details.method ?? '']]
      : [details.name, relationship[details.relationship ?? ''], details.phone, details.contactNote, details.language,
        interpreterNeed[details.interpreter ?? '']];
  return parts.filter(Boolean).join(', ');
}

export const correctionStatus = {
  pending: 'Waiting for a supervisor',
  approved: 'Approved',
  rejected: 'Rejected'
};
