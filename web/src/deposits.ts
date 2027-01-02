import type { PayerRoute } from './billingAuthority';

// A remittance is of a coordination line, or of an evaluation or visit claim.
interface Source { caseId: string; lineId: string | null; claimKind: 'evaluation' | 'visit' | null; claimId: string | null }

export interface DepositMatch extends Source {
  evidenceId: string; remittanceId: string; amount: number; recordedBy: string; at: string;
}

export interface Deposit {
  id: string; depositedOn: string; amount: number; route: PayerRoute; bankReference: string; note: string | null;
  recordedBy: string; at: string; remitted: number; difference: number; status: 'matched' | 'unmatched';
  matches: DepositMatch[];
}

export interface Remittance extends Source {
  evidenceId: string; remittanceId: string; amount: number; route: PayerRoute | null;
  paidAt: string; reference: string | null;
}

// Where the remittance came from, and the page that shows it.
export const sourceOf = (item: Source) => item.lineId
  ? { label: item.lineId, to: `/billing/lines/${encodeURIComponent(item.lineId)}` }
  : { label: `${item.claimKind} claim of ${item.caseId}`, to: `/cases/${encodeURIComponent(item.caseId)}/claims` };

export interface DepositsPage { today: string; deposits: Deposit[]; remittances: Remittance[] }

// What a line was expected to bring, what the payer allowed and paid, and what is still outstanding.
export interface LineMoney {
  expected: number | null; allowed: number | null; paid: number; reversed: number; outstanding: number | null;
  adjustment: string | null;
}

export interface LineDeposit {
  evidenceId: string; amount: number; depositId: string; bankReference: string; depositedOn: string;
  status: 'matched' | 'unmatched';
}
