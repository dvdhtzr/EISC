import { useState } from 'react';
import type { ChangeRequest, PlanChanges, SupplementalEventKind } from './changes';
import { supplementalEvents } from './changes';

export interface AuthorizationContent { documentId: string; number: string; authorizedOn: string }
export interface EventContent { kind: SupplementalEventKind; occurredOn: string; detail: string }

// The authorization of a supplemental evaluation, as written on the verified letter.
export function SupplementalAuthorizationForm({ request, documents, today, busy, onSubmit }: {
  request: ChangeRequest; documents: PlanChanges['documents']; today: string; busy: boolean; onSubmit: (content: AuthorizationContent) => void;
}) {
  const [letter, setLetter] = useState('');
  const [number, setNumber] = useState('');
  const [on, setOn] = useState('');
  const letters = documents.filter(item => item.kind === 'authorization');
  const id = `supplemental-${request.id}`;
  return <form className="operational-form" aria-label={`Authorization of the evaluation for ${request.id}`} onSubmit={event => {
    event.preventDefault();
    onSubmit({ documentId: letter, number: number.trim(), authorizedOn: on });
  }}>
    {letters.length === 0 && <p className="muted">File the authorization letter on the documents page. A supervisor verifies it first.</p>}
    <label htmlFor={`${id}-letter`}>Authorization letter, verified</label>
    <select id={`${id}-letter`} required value={letter} disabled={busy} onChange={e => setLetter(e.target.value)}>
      <option value="">Select one</option>
      {letters.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
    </select>
    <label htmlFor={`${id}-number`}>Authorization number</label>
    <input id={`${id}-number`} required maxLength={100} autoComplete="off" value={number} disabled={busy} onChange={e => setNumber(e.target.value)} />
    <label htmlFor={`${id}-on`}>Date of the authorization</label>
    <input id={`${id}-on`} type="date" required min={request.askedOn} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Enter the authorization</button></div>
  </form>;
}

export function SupplementalEventForm({ request, kind, earliest, today, busy, onSubmit }: {
  request: ChangeRequest; kind: SupplementalEventKind; earliest: string; today: string; busy: boolean; onSubmit: (content: EventContent) => void;
}) {
  const [on, setOn] = useState('');
  const [detail, setDetail] = useState('');
  const id = `supplemental-${kind}-${request.id}`;
  return <form className="operational-form" aria-label={`${supplementalEvents[kind].label} for ${request.id}`} onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind, occurredOn: on, detail: detail.trim() });
  }}>
    <label htmlFor={`${id}-on`}>{supplementalEvents[kind].date}</label>
    <input id={`${id}-on`} type="date" required min={earliest} max={kind === 'appointment' ? undefined : today} value={on} disabled={busy}
      onChange={e => setOn(e.target.value)} />
    <label htmlFor={`${id}-detail`}>{supplementalEvents[kind].detail}</label>
    <input id={`${id}-detail`} required minLength={3} maxLength={500} autoComplete="off" value={detail} disabled={busy}
      onChange={e => setDetail(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{supplementalEvents[kind].label}</button></div>
  </form>;
}
