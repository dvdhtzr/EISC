import type { PayerRoute } from './billingAuthority';

export interface DepositMatch {
  evidenceId: string; remittanceId: string; caseId: string; lineId: string; amount: number; recordedBy: string; at: string;
}

export interface Deposit {
  id: string; depositedOn: string; amount: number; route: PayerRoute; bankReference: string; note: string | null;
  recordedBy: string; at: string; remitted: number; difference: number; status: 'matched' | 'unmatched';
  matches: DepositMatch[];
}

export interface Remittance {
  evidenceId: string; remittanceId: string; caseId: string; lineId: string; amount: number; route: PayerRoute | null;
  paidAt: string; reference: string | null;
}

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
