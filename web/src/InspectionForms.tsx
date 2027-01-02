import { useState } from 'react';
import { deliveryMethods } from './inspections';
import type { DeliveryMethod, Inspections } from './inspections';
import { DateField, Submit } from './TransitionForms';

export interface RequestContent {
  receivedOn: string; requestedBy: string; scope: string; meetingOn: string | null; hearingRequest: boolean;
}
export interface DeliveryContent {
  requestId: string; exportId: string; deliveredOn: string; method: DeliveryMethod; redactions: string | null;
}
export interface DisputeContent { requestId: string; receivedOn: string; note: string }

const addDays = (day: string, days: number) => {
  const date = new Date(`${day}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
};

export function RequestForm({ today, busy, onSubmit }: {
  today: string; busy: boolean; onSubmit: (content: RequestContent) => void;
}) {
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [scope, setScope] = useState('');
  const [meeting, setMeeting] = useState('');
  const [hearing, setHearing] = useState(false);
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ receivedOn: on, requestedBy: by.trim(), scope: scope.trim(), meetingOn: meeting || null, hearingRequest: hearing });
  }}>
    <DateField id="inspection-received" label="Request received on" value={on} set={setOn} busy={busy} min="2000-01-01" max={today} />
    <label htmlFor="inspection-by">Asked by</label>
    <input id="inspection-by" required minLength={2} maxLength={200} autoComplete="off" value={by} disabled={busy}
      aria-describedby="inspection-by-help" onChange={e => setBy(e.target.value)} />
    <p className="muted" id="inspection-by-help">For example, parent of the child. Do not enter the child&apos;s name.</p>
    <label htmlFor="inspection-scope">What the parent asked to see</label>
    <input id="inspection-scope" required minLength={3} maxLength={500} autoComplete="off" value={scope} disabled={busy}
      onChange={e => setScope(e.target.value)} />
    <label htmlFor="inspection-meeting">Meeting or hearing day, if one is set</label>
    <input id="inspection-meeting" type="date" min={on ? addDays(on, 1) : undefined} value={meeting} disabled={busy}
      onChange={e => setMeeting(e.target.value)} />
    <label className="confirm-line" htmlFor="inspection-hearing">
      <input id="inspection-hearing" type="checkbox" checked={hearing} disabled={busy} onChange={e => setHearing(e.target.checked)} />
      The parent asked for mediation or an impartial hearing
    </label>
    <Submit label="Record the request" busy={busy} />
  </form>;
}

export function DeliveryForm({ requestId, receivedOn, data, busy, onSubmit }: {
  requestId: string; receivedOn: string; data: Inspections; busy: boolean; onSubmit: (content: DeliveryContent) => void;
}) {
  const [exportId, setExportId] = useState('');
  const [on, setOn] = useState('');
  const [method, setMethod] = useState<DeliveryMethod | ''>('');
  const [redactions, setRedactions] = useState('');
  const prefix = `delivery-${requestId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (method) onSubmit({ requestId, exportId, deliveredOn: on, method, redactions: redactions.trim() || null });
  }}>
    <label htmlFor={`${prefix}-export`}>Reviewer export given to the parent</label>
    <select id={`${prefix}-export`} required value={exportId} disabled={busy} onChange={e => setExportId(e.target.value)}>
      <option value="">Choose</option>
      {data.exports.map(item => <option key={item.id} value={item.id}>
        Prepared {item.at.slice(0, 10)} for {item.recipient ?? 'an unrecorded recipient'}</option>)}
    </select>
    <DateField id={`${prefix}-on`} label="Delivered on" value={on} set={setOn} busy={busy} min={receivedOn} max={data.today} />
    <label htmlFor={`${prefix}-method`}>How it was delivered</label>
    <select id={`${prefix}-method`} required value={method} disabled={busy} onChange={e => setMethod(e.target.value as DeliveryMethod)}>
      <option value="">Choose</option>
      {Object.entries(deliveryMethods).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor={`${prefix}-redactions`}>What was withheld and why, if anything</label>
    <input id={`${prefix}-redactions`} minLength={3} maxLength={1000} autoComplete="off" value={redactions} disabled={busy}
      onChange={e => setRedactions(e.target.value)} />
    <Submit label="Record the delivery" busy={busy} />
  </form>;
}

export function DisputeForm({ requestId, receivedOn, today, busy, onSubmit }: {
  requestId: string; receivedOn: string; today: string; busy: boolean; onSubmit: (content: DisputeContent) => void;
}) {
  const [on, setOn] = useState('');
  const [note, setNote] = useState('');
  const prefix = `dispute-${requestId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ requestId, receivedOn: on, note: note.trim() });
  }}>
    <DateField id={`${prefix}-on`} label="Dispute received on" value={on} set={setOn} busy={busy} min={receivedOn} max={today} />
    <label htmlFor={`${prefix}-note`}>What the parent disputes</label>
    <input id={`${prefix}-note`} required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <Submit label="Record the dispute" busy={busy} />
  </form>;
}
