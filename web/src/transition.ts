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
}

export const noticeMethods: Record<NoticeMethod, string> = {
  in_person: 'Given in person',
  mail: 'Sent by mail',
  email: 'Sent by email'
};
