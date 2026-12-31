import { useState } from 'react';
import { withdrawalActions } from './followUp';
import type { ReviewKind, WithdrawalAction } from './followUp';
import { disciplines } from './plan';
import type { Discipline } from './plan';

export interface ReviewContent { kind: ReviewKind; step: 'booked' | 'held'; occurredOn: string; note: string | null }
export interface ReportContent { serviceId: string; askedOf: string; askedOn: string; reason: string }
export interface ReceiptContent { receivedOn: string; note: string }
export interface WithdrawalContent { doneOn: string; actions: WithdrawalAction[]; note: string }

export function ReviewForm({ kind, step, earliest, today, busy, onSubmit }: {
  kind: ReviewKind; step: 'booked' | 'held'; earliest: string; today: string; busy: boolean; onSubmit: (content: ReviewContent) => void;
}) {
  const [on, setOn] = useState('');
  const [note, setNote] = useState('');
  const id = `${step}-${kind}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind, step, occurredOn: on, note: note.trim() || null });
  }}>
    <label htmlFor={`${id}-on`}>{step === 'booked' ? 'Meeting date' : 'Held on'}</label>
    <input id={`${id}-on`} type="date" required min={earliest} max={step === 'held' ? today : undefined} value={on} disabled={busy}
      onChange={e => setOn(e.target.value)} />
    <label htmlFor={`${id}-note`}>{step === 'booked' ? 'Where and with whom, if useful' : 'What was decided'}</label>
    <input id={`${id}-note`} required={step === 'held'} minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>
      {step === 'booked' ? 'Book the review' : 'Record that it was held'}</button></div>
  </form>;
}

export function ReportForm({ services, earliest, today, busy, onSubmit, onCancel }: {
  services: { id: string; discipline: Discipline }[]; earliest: string; today: string; busy: boolean;
  onSubmit: (content: ReportContent) => void; onCancel: () => void;
}) {
  const [service, setService] = useState('');
  const [of, setOf] = useState('');
  const [on, setOn] = useState('');
  const [reason, setReason] = useState('');
  return <form className="operational-form" aria-label="Progress report" onSubmit={event => {
    event.preventDefault();
    onSubmit({ serviceId: service, askedOf: of.trim(), askedOn: on, reason: reason.trim() });
  }}>
    <label htmlFor="report-service">Service</label>
    <select id="report-service" required value={service} disabled={busy} onChange={e => setService(e.target.value)}>
      <option value="">Select a service</option>
      {services.map(item => <option key={item.id} value={item.id}>{disciplines[item.discipline]}</option>)}
    </select>
    <label htmlFor="report-of">Asked of, such as the provider agency</label>
    <input id="report-of" required minLength={2} maxLength={200} autoComplete="off" value={of} disabled={busy} onChange={e => setOf(e.target.value)} />
    <label htmlFor="report-on">Asked on</label>
    <input id="report-on" type="date" required min={earliest} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <label htmlFor="report-reason">What it is for</label>
    <input id="report-reason" required minLength={3} maxLength={500} autoComplete="off" value={reason} disabled={busy} onChange={e => setReason(e.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>Record the request</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}

export function ReceiptForm({ id, earliest, today, busy, onSubmit }: {
  id: string; earliest: string; today: string; busy: boolean; onSubmit: (content: ReceiptContent) => void;
}) {
  const [on, setOn] = useState('');
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ receivedOn: on, note: note.trim() }); }}>
    <label htmlFor={`receipt-on-${id}`}>Received on</label>
    <input id={`receipt-on-${id}`} type="date" required min={earliest} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <label htmlFor={`receipt-note-${id}`}>What it covers</label>
    <input id={`receipt-note-${id}`} required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Record the receipt</button></div>
  </form>;
}

export function WithdrawalForm({ id, earliest, today, busy, onSubmit }: {
  id: string; earliest: string; today: string; busy: boolean; onSubmit: (content: WithdrawalContent) => void;
}) {
  const [on, setOn] = useState('');
  const [actions, setActions] = useState<WithdrawalAction[]>([]);
  const [note, setNote] = useState('');
  const toggle = (action: WithdrawalAction) =>
    setActions(current => current.includes(action) ? current.filter(item => item !== action) : [...current, action]);
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ doneOn: on, actions, note: note.trim() }); }}>
    <label htmlFor={`withdrawal-on-${id}`}>Done on</label>
    <input id={`withdrawal-on-${id}`} type="date" required min={earliest} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <fieldset><legend>What you did</legend>
      {(Object.keys(withdrawalActions) as WithdrawalAction[]).map(action => <label key={action} className="confirm-line">
        <input type="checkbox" checked={actions.includes(action)} disabled={busy} onChange={() => toggle(action)} /> {withdrawalActions[action]}
      </label>)}
    </fieldset>
    <label htmlFor={`withdrawal-note-${id}`}>Note on the next steps</label>
    <input id={`withdrawal-note-${id}`} required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy || actions.length === 0}>Record the follow-up</button></div>
  </form>;
}
