export type CheckKind = 'credentials' | 'order' | 'signatures' | 'notes';

export interface ReleaseCheck {
  kind: CheckKind;
  result: 'passed' | 'failed' | null;
  reference?: string | null; note?: string | null; reviewerId?: string; at?: string;
}

export interface FilingRelief {
  id: string; documentation: string; noticeSentOn: string; acknowledgedOn: string; acknowledgment: string;
  note: string | null; recordedBy: string; at: string;
}

// The limit of a line under the approved filing value, and any relief.
export interface FilingClock {
  today: string;
  dayLimit: string | null;
  limit: string | null;
  daysLeft: number | null;
  reliefDays: number | null;
  policy: { id: string; version: number } | null;
  relief: FilingRelief | null;
  holds: string[];
}

export const checkKinds: Record<CheckKind, string> = {
  credentials: 'Credentials of the coordinator who did the work',
  order: 'The order, the current authorization',
  signatures: 'Signatures on the counted notes',
  notes: 'The counted notes are complete'
};

// Each hold says what is missing and who must act.
export const releaseHolds: Record<string, string> = {
  credentials_check_required: 'A supervisor has not checked the credentials of the coordinator who did the work.',
  order_check_required: 'A supervisor has not checked the order, the current authorization, for this day.',
  signatures_check_required: 'A supervisor has not checked the signatures on the counted notes.',
  notes_check_required: 'A supervisor has not checked that the counted notes are complete.',
  credentials_check_failed: "The credentials check failed. An administrator must document the coordinator's credentials, then a supervisor checks again.",
  order_check_failed: 'The order check failed. The coordinator must obtain a current order, then a supervisor checks again.',
  signatures_check_failed: 'The signature check failed. The coordinator must sign the counted notes, then a supervisor checks again.',
  notes_check_failed: 'The notes check failed. The coordinator must complete the counted notes, then a supervisor checks again.',
  filing_limit_passed: 'The filing limit has passed. The biller must record relief: the documentation, the notice to the fiscal agent and its written acknowledgment.',
  relief_limit_passed: 'The limit after relief has passed too. The biller must ask the fiscal agent how to proceed.'
};

export function filingLine(clock: FilingClock): string {
  if (!clock.dayLimit) return 'No filing limit is approved for this day.';
  const left = clock.daysLeft ?? 0;
  const days = (n: number) => `${n} day${n === 1 ? '' : 's'}`;
  const state = left > 0 ? `${days(left)} left` : left === 0 ? 'today is the last day' : `passed ${days(-left)} ago`;
  return clock.relief
    ? `Filing limit ${clock.dayLimit}. After relief: ${clock.limit}, ${state}.`
    : `Filing limit ${clock.dayLimit}, ${state}.`;
}
