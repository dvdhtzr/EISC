import { browserRequest } from './auth';

export interface QueueCase {
  caseId: string;
  childName: string | null;
  referralDate: string;
  status: string;
}

export interface QueueTask {
  taskId: string;
  caseId: string;
  serviceId: string | null;
  kind: string;
  dueAt: string;
  deadlineBasis: string;
  status: string;
  priority: 'overdue' | 'due_soon' | 'upcoming'
    | 'completed' | 'review';
  commitment: string | null;
}

export interface QueueAttention {
  caseId: string;
  serviceId: string | null;
  kind: string;
  priority: 'overdue' | 'due_today' | 'review' | 'upcoming';
  dueOn: string | null;
  recordedOwnerId: string | null;
  reviewOwnerId: string | null;
  reviewRoutingStatus: string | null;
}

export interface QueueSnapshot {
  attention: QueueAttention[];
  knownAt: string;
  timeZone: string;
  cases: QueueCase[];
  tasks: QueueTask[];
}

export async function readQueue(
  signal?: AbortSignal
): Promise<QueueSnapshot> {
  return browserRequest<QueueSnapshot>(
    '/api/workspace/queue', { signal }
  );
}

export function taskLabel(kind: string): string {
  const labels: Record<string, string> = {
    confirm_first_visit: 'Confirm first visit',
    mde_packet: 'Evaluation packet submission',
    referral_day_45: 'Initial plan meeting (day 45)',
    obtain_signed_health_evidence: 'Monitor health-evidence follow-up',
    followup: 'Follow up',
    coordinator_followup: 'Coordinator follow-up'
  };

  return labels[kind] ?? humanize(kind);
}

export function deadlineLabel(basis: string): string {
  if (basis.startsWith('event_commitment:')) return 'Agreed during a recorded contact';
  const policy = /^policy:([^:]+):/.exec(basis);
  return policy ? `Deadline set by policy ${policy[1]}` : humanize(basis);
}

export function humanize(value: string): string {
  const text = value.replace(/[_-]+/g, ' ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export function formatDeadline(
  value: string, timeZone: string
): string {
  return new Intl.DateTimeFormat(undefined, {
    timeZone,
    month: 'short',
    day: 'numeric',
    year: 'numeric',
    hour: 'numeric',
    minute: '2-digit',
    timeZoneName: 'short'
  }).format(new Date(value));
}

export function casePath(caseId: string): string {
  return `/cases/${encodeURIComponent(caseId)}/coordinator`;
}
