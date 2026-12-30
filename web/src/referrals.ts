export interface ReferralMatch {
  kind: 'child' | 'referral';
  id: string;
  childName: string;
  birthDate: string | null;
  eiNumber: string | null;
  hasOpenCase: boolean;
  sameNumber: boolean;
  // The same name and birth date, so the supervisor must say whether it is the same child.
  sameDetails: boolean;
}

export interface Referral {
  id: string;
  childName: string;
  birthDate: string;
  eiNumber: string;
  referralDate: string;
  mediaType: string;
  enteredBy: string;
  enteredAt: string;
  status: 'waiting' | 'conflict' | 'verified' | 'held' | 'admitted';
  coordinatorId: string | null;
  caseId: string | null;
  canAdmit: boolean;
  canReview: boolean;
  openedByMe: boolean;
  // The version that a decision is about. Only supervisors get it, and the matches.
  state: string | null;
  matches: ReferralMatch[];
  reviews: { id: string; decision: 'verified' | 'hold'; finding: string; by: string; at: string }[];
}

export interface Referrals {
  today: string;
  referrals: Referral[];
  coordinators: string[];
}

export const referralStatus: Record<Referral['status'], string> = {
  waiting: 'Waiting for a supervisor',
  conflict: 'Conflict: the EI number is already in use',
  verified: 'Verified, not admitted yet',
  held: 'On hold',
  admitted: 'Admitted'
};
