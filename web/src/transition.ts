export type NoticeMethod = 'in_person' | 'mail' | 'email';
export type NotificationStatus = 'transition_notice_required' | 'objection_period_running' | 'written_objection' | 'written_opt_out' | 'allowed' | 'notified';

export interface Transition {
  caseId: string;
  hasAccess: boolean;
  childName: string;
  isOpen: boolean;
  today: string;
  records: boolean;
  referralDate: string;
  notification: { status: NotificationStatus; allowedFrom: string | null; notifiedAt: string | null };
  notices: { id: string; givenOn: string; method: NoticeMethod; note: string | null }[];
  objections: { id: string; receivedOn: string; signedBy: string; note: string }[];
  steps: TransitionStep[];
  permissions: { id: string; covers: PermissionCovers; signedOn: string; signedBy: string; note: string | null }[];
  transfers: Transfer[];
  closing: {
    facts: ClosingFact[]; reason: ClosingReason | null; requestedOn: string | null; officialExit: { on: string; reference: string } | null;
    foundIneligible: boolean; gate: string | null; continues: boolean; eiEndsOn: string | null;
  };
  summary: { conferenceInvited: boolean; conferenceHeld: boolean; referralSigned: boolean; referralDeclined: boolean;
    decision: { eligible: boolean; on: string } | null; preschoolStartOn: string | null };
}

export type StepKind = 'conference_invited' | 'conference_held' | 'referral_signed' | 'referral_declined' | 'district_response'
  | 'evaluation_update' | 'committee_decision' | 'iep' | 'family_choice' | 'placement' | 'preschool_start';
export type FamilyChoice = 'preschool' | 'stay_in_ei' | 'other_supports';

export interface TransitionStep {
  id: string; kind: StepKind; occurredOn: string; source: string; note: string; eligible: boolean | null; choice: FamilyChoice | null;
  assessmentsDone: boolean | null; missing: string | null; parentJoined: boolean | null; place: string | null;
}

export const stepKinds: Record<StepKind, string> = {
  conference_invited: 'Conference invitation sent',
  conference_held: 'Conference held',
  referral_signed: 'Parent signed the preschool referral',
  referral_declined: 'Parent declined the preschool referral',
  district_response: 'District response',
  evaluation_update: 'Preschool evaluation update',
  committee_decision: 'Committee (CPSE) decision',
  iep: 'IEP written',
  family_choice: 'Family choice',
  placement: 'Placement',
  preschool_start: 'Preschool services started'
};

export const familyChoices: Record<FamilyChoice, string> = {
  preschool: 'Preschool special education',
  stay_in_ei: 'Stay in EI where allowed',
  other_supports: 'Other community supports'
};

export const noticeMethods: Record<NoticeMethod, string> = {
  in_person: 'Given in person',
  mail: 'Sent by mail',
  email: 'Sent by email'
};

export type PermissionCovers = 'forms' | 'evaluation_reports';
export type DocumentCategory = 'form' | 'evaluation_report';

export interface Transfer {
  id: string; sentOn: string; channel: string; note: string | null;
  documents: { name: string; category: DocumentCategory; delivered: boolean }[];
  receipts: { id: string; receivedOn: string; reference: string; documents: string[] }[];
}

export const permissionCovers: Record<PermissionCovers, string> = {
  forms: 'The transition forms',
  evaluation_reports: 'The evaluation reports'
};

export type ClosingFactKind = 'reason' | 'form_signed' | 'form_sent' | 'official_exit';
export type ClosingReason = 'transition_to_preschool' | 'age_three' | 'withdrawal' | 'moved_away' | 'not_eligible' | 'unable_to_contact';

export interface ClosingFact {
  id: string; kind: ClosingFactKind; occurredOn: string; source: string; reason: ClosingReason | null; requestedOn: string | null;
  reference: string | null; note: string | null;
}

export const closingFactKinds: Record<ClosingFactKind, string> = {
  reason: 'Closing reason',
  form_signed: 'Closure form signed',
  form_sent: 'Closure form sent',
  official_exit: 'Official exit in the state record'
};

export const closingReasons: Record<ClosingReason, string> = {
  transition_to_preschool: 'Moved to preschool special education',
  age_three: 'Reached age three',
  withdrawal: 'The family withdrew',
  moved_away: 'The family moved away',
  not_eligible: 'Found not eligible',
  unable_to_contact: 'The family could not be reached'
};
