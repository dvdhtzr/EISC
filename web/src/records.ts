export type RecordClass = 'case_record' | 'billing_record';

export interface Retention {
  recordClass: RecordClass; years: number; from: string | null; fromReferral: boolean; keepUntil: string | null;
}

export interface Hold {
  id: string; reason: string; placedBy: string; at: string;
  release: { id: string; reason: string; releasedBy: string; at: string } | null;
}

export interface CaseRecords {
  caseId: string; childName: string; isOpen: boolean; today: string; actingAs: 'coordinator' | 'supervisor';
  holds: boolean; held: boolean;
  policy: { id: string | null; version: number | null; custodian: string | null };
  retention: Retention[];
  holdHistory: Hold[];
}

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
