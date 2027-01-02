export type InspectionStatus = 'open' | 'overdue' | 'delivered';
export type DeliveryMethod = 'in_person' | 'mail' | 'email';

export interface InspectionDelivery {
  id: string; exportId: string; deliveredOn: string; method: DeliveryMethod; redactions: string | null;
  deliveredBy: string; late: boolean; at: string;
}

export interface InspectionRequest {
  id: string; caseId: string; receivedOn: string; requestedBy: string; scope: string; meetingOn: string | null;
  hearingRequest: boolean; dueOn: string; daysLeft: number; enteredBy: string; at: string; status: InspectionStatus;
  delivery: InspectionDelivery | null;
  disputes: { id: string; receivedOn: string; note: string; enteredBy: string; at: string }[];
}

export interface Inspections {
  caseId: string; childName: string; isOpen: boolean; today: string; actingAs: 'coordinator' | 'supervisor';
  requests: InspectionRequest[];
  exports: { id: string; recipient: string | null; at: string }[];
}

export interface InspectionQueue { today: string; requests: InspectionRequest[] }

export const deliveryMethods: Record<DeliveryMethod, string> = {
  in_person: 'Shown or handed over in person',
  mail: 'Sent by mail',
  email: 'Sent by email'
};

// When the request is due, in words.
export function dueText(request: InspectionRequest): string {
  if (request.status === 'delivered') return `Delivered on ${request.delivery?.deliveredOn}${request.delivery?.late ? ', after the due date' : ''}.`;
  if (request.status === 'overdue') return `Overdue since ${request.dueOn}.`;
  if (request.daysLeft === 0) return 'Due today.';
  return `Due by ${request.dueOn}, in ${request.daysLeft} day${request.daysLeft === 1 ? '' : 's'}.`;
}

// Why the due date is what it is.
export function dueReason(request: InspectionRequest): string {
  const limits = ['10 days after it was received'];
  if (request.meetingOn) limits.push(`the day before the meeting or hearing on ${request.meetingOn}`);
  if (request.hearingRequest) limits.push('five working days, because the parent asked for mediation or an impartial hearing');
  return `The earliest of ${limits.join(', and ')}.`;
}
