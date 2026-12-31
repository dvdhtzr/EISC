import type { Discipline } from './plan';

export type StartStep = 'draft' | 'filed';

export interface VisitService {
  id: string;
  discipline: Discipline;
  firstVisitOn: string | null;
  startStatus: 'none' | StartStep;
  canFile: boolean;
  startSteps: { step: StartStep; occurredOn: string; reference: string | null; note: string | null; by: string; at: string }[];
  leave: { id: string; provider: string; startsOn: string; endsOn: string | null; note: string; status: 'planned' | 'begun' | 'ended'; by: string; at: string }[];
  missed: number;
  madeUp: number;
  visits: { id: string; missedOn: string; reason: string; by: string; makeUp: { heldOn: string; reference: string; by: string; at: string } | null }[];
  resumptions: { resumedOn: string; reportedBy: string; note: string; by: string; at: string }[];
}

export interface ServiceVisits {
  caseId: string;
  hasAccess: boolean;
  childName: string;
  isOpen: boolean;
  today: string;
  records: boolean;
  services: VisitService[];
}

export const leaveStatus: Record<VisitService['leave'][number]['status'], string> = {
  planned: 'Planned, not begun. No interruption is reported yet.',
  begun: 'Begun.',
  ended: 'Ended.'
};
