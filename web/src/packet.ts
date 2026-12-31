export type PacketKind = 'mde_submission_checklist' | 'mde_signed_evaluation_consent' | 'mde_eihub_summary'
  | 'signed_health_evidence' | 'mde_report' | 'mde_summary' | 'mde_telehealth_consent' | 'mde_delay_documentation'
  | 'mde_outside_evaluation' | 'mde_family_assessment' | 'evaluation_team_plan' | 'evaluation_access_plan'
  | 'screening_plan' | 'screening_consent' | 'screening_report' | 'diagnosed_condition_pathway';

export interface PacketDocument {
  id: string;
  previousId: string | null;
  status: 'waiting' | 'verified' | 'rejected' | 'replaced';
  mediaType: string;
  bytes: number;
  filedBy: string;
  filedAt: string;
  openedByMe: boolean;
  canReview: boolean;
  // A decision counts only while the supervisor who made it keeps access to the case.
  reviewerCurrent: boolean;
  review: { decision: 'verified' | 'rejected'; reason: string; by: string; at: string } | null;
  openings: { id: string; by: string; at: string }[];
}

export interface PacketItem {
  kind: PacketKind;
  conditional: boolean;
  restricted: boolean;
  canFile: boolean;
  verifiedElsewhere: boolean;
  canSetRequirement: boolean;
  requirement: { version: number; decision: 'required' | 'not_applicable'; reason: string; by: string; at: string; current: boolean } | null;
  // The newest version comes first.
  documents: PacketDocument[];
}

export interface Packet {
  caseId: string;
  childName: string;
  isOpen: boolean;
  files: boolean;
  reviews: boolean;
  checklistId: string | null;
  checklistOpenedByMe: boolean;
  items: PacketItem[];
}

export const packetLabels: Record<PacketKind, string> = {
  mde_submission_checklist: 'Submission checklist',
  mde_signed_evaluation_consent: 'Signed evaluation consent',
  mde_eihub_summary: 'EI-Hub summary report',
  signed_health_evidence: 'Health assessment',
  mde_report: 'Evaluation report',
  mde_summary: 'Evaluation summary',
  mde_telehealth_consent: 'Telehealth consent',
  mde_delay_documentation: 'Reason for a delay',
  mde_outside_evaluation: 'Outside evaluation',
  mde_family_assessment: 'Family assessment',
  evaluation_team_plan: 'Team plan',
  evaluation_access_plan: 'Language and access plan',
  screening_plan: 'Screening plan',
  screening_consent: 'Signed screening consent',
  screening_report: 'Screening report',
  diagnosed_condition_pathway: 'Proof of a diagnosed condition'
};

export const packetGroups: { title: string; help: string; kinds: PacketKind[] }[] = [
  { title: 'Every packet', help: 'All six are needed.',
    kinds: ['mde_submission_checklist', 'mde_signed_evaluation_consent', 'mde_eihub_summary', 'signed_health_evidence',
      'mde_report', 'mde_summary'] },
  { title: 'Only when it applies', help: 'A supervisor decides from the verified submission checklist whether each one is needed.',
    kinds: ['mde_telehealth_consent', 'mde_delay_documentation', 'mde_outside_evaluation', 'mde_family_assessment'] },
  { title: 'Team and language', help: 'The plans that the evaluation team and the language support are checked against.',
    kinds: ['evaluation_team_plan', 'evaluation_access_plan'] },
  { title: 'Screening or a diagnosed condition', help: 'File these only when the child is not getting a full evaluation. They put the full evaluation packet on hold, until a supervisor rejects one that was filed by mistake.',
    kinds: ['screening_plan', 'screening_consent', 'screening_report', 'diagnosed_condition_pathway'] }
];

export function packetStatus(item: PacketItem): string {
  const current = item.documents.at(0);
  if (item.restricted) return 'Hidden: needs consent access';
  if (item.verifiedElsewhere) return 'Verified on the Evidence page';
  const notNeeded = item.requirement?.current && item.requirement.decision === 'not_applicable';
  if (current?.status === 'rejected' && notNeeded) return 'Not needed';
  if (current?.status === 'waiting') return 'Waiting for a supervisor';
  if (current?.status === 'rejected') return 'Not usable';
  if (current) return current.reviewerCurrent ? 'Verified' : 'No longer counts';
  if (item.conditional && !item.requirement?.current) return 'Not decided whether it is needed';
  return notNeeded ? 'Not needed' : 'Not filed yet';
}
