export type SubmissionStep = 'submitted' | 'returned' | 'accepted' | 'distributed';
export type DeliveryMethod = 'mail' | 'email' | 'in_person' | 'portal';

interface Recorded { occurredOn: string; note: string | null; by: string; at: string }

export interface SubmissionEvent extends Recorded { event: SubmissionStep; reference: string }
export interface DeliveryStep extends Recorded { method: DeliveryMethod | null; recipient: string | null }

export interface SubmittedReport {
  documentId: string;
  filedAt: string;
  status: 'waiting' | 'verified' | 'rejected';
  current: boolean;
  // Verified, with the conclusion of the team.
  ready: boolean;
  next: SubmissionStep[];
  events: SubmissionEvent[];
  delivery: Partial<Record<'sent' | 'received', DeliveryStep>>;
  deliveryOpen: boolean;
}

export interface Submission {
  caseId: string;
  childName: string;
  isOpen: boolean;
  records: boolean;
  openDeliveries: number;
  // The newest version comes first.
  reports: SubmittedReport[];
}

export const steps: Record<SubmissionStep, string> = {
  submitted: 'Submitted', returned: 'Returned for changes', accepted: 'Accepted', distributed: 'Distributed'
};

export const actions: Record<SubmissionStep, string> = {
  submitted: 'Record the submission', returned: 'Record the return', accepted: 'Record the acceptance', distributed: 'Record the distribution'
};

export const methods: Record<DeliveryMethod, string> = { mail: 'By mail', email: 'By email', in_person: 'In person', portal: 'Through a portal' };
