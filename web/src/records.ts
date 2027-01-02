export type RecordClass = 'case_record' | 'billing_record';

export interface Retention {
  recordClass: RecordClass; years: number; from: string | null; fromReferral: boolean; keepUntil: string | null;
}

export interface Hold {
  id: string; reason: string; placedBy: string; at: string;
  release: { id: string; reason: string; releasedBy: string; at: string } | null;
}

export interface CaseRecords {
  caseId: string; childName: string | null; isOpen: boolean; today: string; actingAs: 'coordinator' | 'supervisor';
  holds: boolean; held: boolean;
  policy: { id: string | null; version: number | null; custodian: string | null };
  retention: Retention[];
  holdHistory: Hold[];
  amendments: Amendment[];
  destructions: { id: string; receivedOn: string; requestedBy: string; scope: string; enteredBy: string; at: string }[];
  disposal: { blockedBy: DisposalBlock | null; approval: DisposalApproval | null; record: DisposalRecord | null };
}

export interface Amendment {
  id: string; receivedOn: string; requestedBy: string; recordNamed: string; requestedChange: string; enteredBy: string; at: string;
  decision: {
    id: string; decision: 'accepted' | 'refused'; decidedOn: string; reason: string; changeMade: string | null;
    hearingNoticeOn: string | null; decidedBy: string; at: string;
  } | null;
}

export type DisposalBlock = 'case_open' | 'legal_hold' | 'retention_running' | 'approved' | 'disposed';
export interface DisposalRecord {
  id: string; approvalId: string; reason: string; files: number; removedRows: number; carriedOutBy: string; at: string;
}
export interface DisposalApproval {
  id: string; basis: 'retention_reached' | 'destruction_request'; destructionRequestId?: string | null; reason: string; approvedBy: string; at: string;
}

export interface DisposalCase {
  caseId: string; blockedBy: DisposalBlock | null; caseKeepUntil: string; billingKeepUntil: string | null;
  destructionRequests: { id: string; receivedOn: string }[]; approval: DisposalApproval | null; record: DisposalRecord | null;
}
export interface Disposals {
  today: string; cases: DisposalCase[]; outstanding?: { caseId: string; disposalId: string; at: string }[];
}

export const disposalBlocks: Record<DisposalBlock, string> = {
  case_open: 'The case is open.',
  legal_hold: 'A legal hold is in place.',
  retention_running: 'The retention period has not passed.',
  approved: 'The disposal is approved. It is carried out by a second person.',
  disposed: 'The records of this case were disposed of.'
};

export const recordClasses: Record<RecordClass, string> = {
  case_record: 'Case record',
  billing_record: 'Billing records'
};

// Where the retention period starts, in words.
export function retentionStart(item: Retention): string {
  if (!item.from) return 'Nothing billed yet.';
  if (item.fromReferral) return `No service yet, so from the referral on ${item.from}.`;
  return item.recordClass === 'billing_record' ? `From the last billed service day, ${item.from}.` : `From the last service day, ${item.from}.`;
}
