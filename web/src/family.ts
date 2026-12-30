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

export interface FamilyRecord {
  caseId: string;
  childName: string | null;
  birthDate: string | null;
  eiNumber: string | null;
  isOpen: boolean;
  canPropose: boolean;
  // Verified documents that a proposal can name.
  documents: { id: string; label: string }[];
  corrections: NameCorrection[];
}

export const correctionStatus = {
  pending: 'Waiting for a supervisor',
  approved: 'Approved',
  rejected: 'Rejected'
};
