import type { ConsentScope } from './consent';
import type { DocumentRequest } from './documents';
import type { Discipline } from './plan';

/** Whether a supervisor verified a fact, somebody only reported it, or a later change put it in doubt. */
export interface Proof { status: 'verified' | 'reported' | 'review'; by: string; at: string }

interface Fact { proof: Proof }

export interface ConsentFact extends Fact, Partial<{ [K in keyof ConsentScope]: ConsentScope[K] | null }> {
  serviceId: string;
  discipline: Discipline;
  purpose: string;
  answer: 'given' | 'refused' | 'withdrawn';
  answeredOn: string;
}

/** What a coordinator checks before a call. A group without access is empty. */
export interface CallFacts {
  today: string;
  access: { plans: boolean; staffing: boolean; consents: boolean };
  plan: (Fact & { signedOn: string; effectiveFrom: string; effectiveTo: string | null; waiting: boolean }) | null;
  starts: { serviceId: string; discipline: Discipline; startedOn: string | null; proof: Proof | null }[];
  concern: (Fact & { text: string; openedOn: string; isOpen: boolean; otherOpen: number }) | null;
  requests: (Fact & { id: string; label: string; recipient: string; requestedOn: string; state: DocumentRequest['status'] })[];
  consents: ConsentFact[];
  promise: (Fact & { text: string; promisedOn: string; dueOn: string; isOpen: boolean }) | null;
}
