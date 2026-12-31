import type { Discipline } from './plan';

export interface Signer { id: string; name: string; purpose: string }

export interface ConsentScope { recipients: string[]; fields: string[]; channel: string }

export interface ConsentItem extends ConsentScope {
  id: string;
  serviceId: string;
  discipline: Discipline;
  purpose: string;
  signer: string;
  signedOn: string;
  withdrawnOn: string | null;
  status: 'current' | 'withdrawn' | 'review_required';
}

export interface FamilyAnswer {
  id: string;
  answer: 'given' | 'refused' | 'withdrawn';
  status: 'pending' | 'approved' | 'rejected' | 'recorded';
  serviceId: string;
  discipline: Discipline;
  purpose: string;
  answeredOn: string;
  source: string | null;
  recipients: string[] | null;
  fields: string[] | null;
  channel: string | null;
  signer: string | null;
  signerId: string | null;
  enteredBy: string;
  enteredAt: string;
  document: { id: string; label: string; mediaType: string; openedByMe: boolean } | null;
  canReview: boolean;
  review: { finding: string; by: string; at: string } | null;
}

export interface CaseConsents {
  caseId: string;
  childName: string | null;
  isOpen: boolean;
  today: string;
  referralDate: string;
  hasAccess: boolean;
  canEnter: boolean;
  services: { id: string; discipline: Discipline; signers: Signer[] }[];
  documents: { id: string; label: string }[];
  consents: ConsentItem[];
  entries: FamilyAnswer[];
}

export const consentPurposes: Record<string, string> = {
  service_start: 'Starting the service',
  provider_search: 'Sharing information to find a provider',
  telehealth: 'Video visits',
  cpse_transition: 'Transition to preschool services'
};
export const consentPurpose = (value: string) => consentPurposes[value] ?? value;

// EISC looks for these exact names when a packet goes to the preschool committee.
export const committee = 'cpse';
export const recipientName = (value: string) => value === committee ? 'Preschool committee (CPSE)' : value;

export const consentFields: Record<string, string> = {
  service_needs: 'Service needs and schedule',
  contact_details: 'Name, address and phone of the family',
  child_details: 'Name and birth date of the child',
  evaluation_results: 'Evaluation results',
  health_information: 'Health information',
  transition_summary: 'Transition summary for the preschool committee'
};
export const fieldName = (value: string) => consentFields[value] ?? value;

export const channels: Record<string, string> = {
  written: 'In writing', secure_message: 'Secure message', phone: 'Phone', in_person: 'In person', video: 'Video call'
};

export const consentStatus = { current: 'Counts now', withdrawn: 'Withdrawn', review_required: 'Do not use: needs review' };

export const describeScope = ({ recipients, fields, channel }: ConsentScope) =>
  `${fields.map(fieldName).join(', ')}, for ${recipients.map(recipientName).join(', ')}. ${channels[channel] ?? channel}.`;
