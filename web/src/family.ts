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

export type FamilyKind = 'address' | 'language' | 'caregiver';
export type FamilyChange = 'new' | 'correction' | 'end';
export type FamilyDetails = Record<string, string | undefined>;

export interface FamilyEntry {
  id: string;
  kind: FamilyKind;
  // The same for every entry about one caregiver.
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

export interface FamilyRecord {
  caseId: string;
  childName: string | null;
  birthDate: string | null;
  eiNumber: string | null;
  isOpen: boolean;
  today: string;
  canEdit: boolean;
  records: FamilyEntry[];
  // The address at the latest plan signing, against the current one. For the coordinator of the case.
  planAddress: { status: PlanAddressStatus; signedOn: string; address: FamilyDetails | null; homeServices: number } | null;
  canPropose: boolean;
  // Verified documents that a proposal can name.
  documents: { id: string; label: string }[];
  corrections: NameCorrection[];
}

export const kindName: Record<FamilyKind, string> = { address: 'Address', language: 'Language', caregiver: 'Caregiver' };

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
      : [details.name, relationship[details.relationship ?? ''], details.phone, details.contactNote, details.language,
        interpreterNeed[details.interpreter ?? '']];
  return parts.filter(Boolean).join(', ');
}

export const correctionStatus = {
  pending: 'Waiting for a supervisor',
  approved: 'Approved',
  rejected: 'Rejected'
};
