import { useState } from 'react';
import { actions, methods } from './submission';
import type { DeliveryMethod, SubmissionStep } from './submission';

interface FormProps<T> { id: string; busy: boolean; earliest: string; onSubmit: (content: T) => void }

const today = () => new Date().toLocaleDateString('en-CA');

export function EventForm({ id, step, busy, earliest, onSubmit }: FormProps<{ event: SubmissionStep; occurredOn: string; reference: string; note: string | null }>
  & { step: SubmissionStep }) {
  const [on, setOn] = useState('');
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  const returned = step === 'returned';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ event: step, occurredOn: on, reference: reference.trim(), note: note.trim() || null });
  }}>
    <label htmlFor={`${step}-on-${id}`}>Date</label>
    <input id={`${step}-on-${id}`} type="date" required min={earliest} max={today()} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    <label htmlFor={`${step}-reference-${id}`}>Reference, such as a confirmation or letter number</label>
    <input id={`${step}-reference-${id}`} required maxLength={200} autoComplete="off" value={reference} disabled={busy}
      onChange={e => setReference(e.target.value)} />
    <label htmlFor={`${step}-note-${id}`}>{returned ? 'What has to change' : 'Note, if needed'}</label>
    <input id={`${step}-note-${id}`} required={returned} minLength={12} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{actions[step]}</button></div>
  </form>;
}

export function DeliveryForm({ id, step, busy, earliest, onSubmit }: FormProps<{
  step: 'sent' | 'received'; occurredOn: string; method: DeliveryMethod | null; recipient: string | null; note: string;
}> & { step: 'sent' | 'received' }) {
  const [on, setOn] = useState('');
  const [method, setMethod] = useState('');
  const [recipient, setRecipient] = useState('');
  const [note, setNote] = useState('');
  const sent = step === 'sent';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ step, occurredOn: on, method: sent ? method as DeliveryMethod : null, recipient: sent ? recipient.trim() : null, note: note.trim() });
  }}>
    <label htmlFor={`${step}-delivery-on-${id}`}>{sent ? 'Sent on' : 'Received on'}</label>
    <input id={`${step}-delivery-on-${id}`} type="date" required min={earliest} max={today()} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    {sent && <>
      <label htmlFor={`delivery-method-${id}`}>How</label>
      <select id={`delivery-method-${id}`} required value={method} disabled={busy} onChange={e => setMethod(e.target.value)}>
        <option value="">Select how</option>
        {Object.entries(methods).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor={`delivery-recipient-${id}`}>Parent or caregiver</label>
      <input id={`delivery-recipient-${id}`} required minLength={2} maxLength={120} autoComplete="off" value={recipient} disabled={busy}
        onChange={e => setRecipient(e.target.value)} />
    </>}
    <label htmlFor={`${step}-delivery-note-${id}`}>{sent ? 'What was sent' : 'How you know they received it'}</label>
    <input id={`${step}-delivery-note-${id}`} required minLength={12} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={e => setNote(e.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy}>{sent ? 'Record that it was sent' : 'Record that it was received'}</button>
    </div>
  </form>;
}
