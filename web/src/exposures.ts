// The exposure record (M27 part 4). A supervisor of the case opens it; the named accounts lose the case at once and
// an exposed export cannot be opened until the exposure is closed.
export type ExposureStatus = 'open' | 'overdue' | 'reported' | 'reported_late' | 'closed';
export type NotificationKind = 'report' | 'notice';
export type NotificationMethod = 'mail' | 'email' | 'phone' | 'in_person' | 'portal';

export interface ExposureNotification {
  id: string; kind: NotificationKind; recipient: string; method: NotificationMethod; sentOn: string; summary: string;
  enteredBy: string; at: string;
  receipt: { id: string; receivedOn: string; evidence: string; enteredBy: string; at: string } | null;
}

export interface Viewer {
  accountId: string; username: string | null; roles: string[] | null; actions: string[]; events: number; first: string; last: string;
}

export interface Exposure {
  id: string; caseId: string; exportId: string | null; discoveredOn: string; description: string; accounts: string[];
  reportingDays: number; reportDueOn: string; daysLeft: number; policyId: string | null; policyVersion: number | null;
  openedBy: string; at: string; reportedOn: string | null; status: ExposureStatus;
  stopped: { assignmentId: string; accountId: string; endedAt: string }[];
  notifications: ExposureNotification[];
  closure: { id: string; closedOn: string; reason: string; closedBy: string; at: string } | null;
  viewers?: Viewer[];
}

export interface ExposureList { today: string; exposures: Exposure[] }

export const statusLabels: Record<ExposureStatus, string> = {
  open: 'Open, not yet reported',
  overdue: 'Report overdue',
  reported: 'Reported in time',
  reported_late: 'Reported late',
  closed: 'Closed'
};

export const methodLabels: Record<NotificationMethod, string> = {
  mail: 'Mail', email: 'Email', phone: 'Phone', in_person: 'In person', portal: 'Agency portal'
};

export const kindLabels: Record<NotificationKind, string> = {
  report: 'Report to the authority', notice: 'Notice to the family or another person'
};

export function deadline(item: Exposure): string {
  if (item.status === 'closed') return `Closed on ${item.closure?.closedOn}.`;
  if (item.reportedOn) return `Reported on ${item.reportedOn}; it was due on ${item.reportDueOn}.`;
  if (item.daysLeft < 0) return `The report was due on ${item.reportDueOn}, ${-item.daysLeft} days ago.`;
  if (item.daysLeft === 0) return `The report is due today, ${item.reportDueOn}.`;
  return `The report is due on ${item.reportDueOn}, in ${item.daysLeft} days.`;
}
