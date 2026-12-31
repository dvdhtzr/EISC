export type FindingArea = 'team' | 'access' | 'familyChoice' | 'report';
export type Disposition = 'verified' | 'insufficient' | 'conflicting' | 'not_assessed';
export type Outcome = 'eligible' | 'not_eligible' | 'not_decided';

interface Recorded { finding: string; by: string; at: string }

export interface TeamRecord extends Recorded {
  disciplines: string[];
  members: { accountId: string; discipline: string; qualification: string }[];
  current: boolean;
}

export interface AccessPlan {
  preferredLanguage: string;
  evaluationLanguage: string;
  languageReference: string;
  specialistStatus: string;
  specialistReference: string;
  interpreterStatus: string;
  interpreterReference: string;
  feasibilityStatus: string;
  feasibilityReference: string;
}

export interface AccessRecord extends Recorded { teamDocumentId: string; teamCurrent: boolean; plan: AccessPlan }
export interface ChoiceRecord extends Recorded { choice: 'accepted' | 'declined' }
export interface ItemRecord extends Recorded { name: string; disposition: Disposition; instrument?: string | null; unit?: string | null }

export interface ConclusionRecord extends Recorded {
  // The offline command does not ask for the outcome.
  outcome: Outcome | null;
  disposition: Exclude<Disposition, 'not_assessed'> | 'not_concluded';
  teamCurrent: boolean;
}

export interface ReportRecord { domains: ItemRecord[]; sources: ItemRecord[]; conclusion: ConclusionRecord | null }

export interface Version<T> {
  id: string;
  filedAt: string;
  status: 'waiting' | 'verified' | 'rejected';
  replaced: boolean;
  verifiedBy: string | null;
  // A decision counts only while the supervisor who made it keeps access to the case.
  reviewerCurrent: boolean;
  canRecord: boolean;
  record: T;
}

// The newest version comes first.
export interface Area<T> { restricted: boolean; versions: Version<T>[] }

export interface Findings {
  caseId: string;
  childName: string;
  isOpen: boolean;
  reviews: boolean;
  candidates: { accountId: string; problem: 'identity' | 'same_person' | null }[];
  team: Area<TeamRecord | null>;
  access: Area<AccessRecord | null>;
  familyChoice: Area<ChoiceRecord | null>;
  report: Area<ReportRecord>;
}

export const disciplines: Record<string, string> = {
  audiology: 'Audiology', medicine: 'Medicine', nursing: 'Nursing', nutrition: 'Nutrition', occupational_therapy: 'Occupational therapy',
  physical_therapy: 'Physical therapy', psychology: 'Psychology', social_work: 'Social work', special_instruction: 'Special instruction',
  speech: 'Speech and language', vision: 'Vision'
};

export const domains: Record<string, string> = {
  physical: 'Physical', cognitive: 'Cognitive', communication: 'Communication', 'social-emotional': 'Social-emotional', adaptive: 'Adaptive'
};

export const sources: Record<string, string> = {
  family_report: 'What the family reported', direct_observation: 'What the evaluators observed', measurement: 'What was measured',
  qualified_interpretation: 'How a qualified person interpreted it'
};

export const dispositions: Record<Disposition, string> = {
  verified: 'Covered in the report', insufficient: 'Not enough evidence', conflicting: 'The report contradicts itself',
  not_assessed: 'Not assessed'
};

export const outcomes: Record<Outcome, string> = { eligible: 'Eligible', not_eligible: 'Not eligible', not_decided: 'Not decided' };

export const support: Record<ConclusionRecord['disposition'], string> = {
  verified: 'The report supports it', insufficient: 'The report has too little evidence for it',
  conflicting: 'The report contradicts it', not_concluded: 'The team has not concluded'
};

export const arrangements: Record<string, string> = {
  confirmed: 'Needed and arranged', not_required: 'Not needed', pending: 'Needed, not arranged yet', undetermined: 'The plan does not say'
};

export const feasibilities: Record<string, string> = {
  confirmed: 'Yes', hold: 'No, something stands in the way', undetermined: 'The plan does not say'
};

export const choices: Record<ChoiceRecord['choice'], string> = {
  accepted: 'The family wants the assessment', declined: 'The family does not want the assessment'
};
