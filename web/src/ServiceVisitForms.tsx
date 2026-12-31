import { useState } from 'react';
import type { StartStep } from './serviceVisits';

export interface StartContent { serviceId: string; step: StartStep; occurredOn: string; reference: string | null; note: string | null }
export interface LeaveContent { serviceId: string; provider: string; startsOn: string; endsOn: string | null; note: string }
export interface MissedContent { serviceId: string; missedOn: string; reason: string }
export interface MakeUpContent { heldOn: string; reference: string }
export interface ResumedContent { serviceId: string; resumedOn: string; reportedBy: string; note: string }

function Field({ id, label, value, set, busy, min = 3, max = 500, required = true }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min?: number; max?: number; required?: boolean;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required={required} minLength={min} maxLength={max} autoComplete="off" value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

function DateField({ id, label, value, set, busy, min, max }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min?: string; max?: string;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} type="date" required min={min} max={max} value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

function Submit({ label, busy }: { label: string; busy: boolean }) {
  return <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{label}</button></div>;
}

export function StartForm({ serviceId, step, earliest, today, busy, onSubmit }: {
  serviceId: string; step: StartStep; earliest: string; today: string; busy: boolean; onSubmit: (content: StartContent) => void;
}) {
  const [on, setOn] = useState('');
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  const id = `start-${step}-${serviceId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ serviceId, step, occurredOn: on, reference: step === 'filed' ? reference.trim() : null, note: note.trim() || null });
  }}>
    <DateField id={`${id}-on`} label={step === 'draft' ? 'Drafted on' : 'Filed on'} value={on} set={setOn} busy={busy} min={earliest} max={today} />
    {step === 'filed' && <Field id={`${id}-reference`} label="Filing receipt" value={reference} set={setReference} busy={busy} min={1} max={200} />}
    <Field id={`${id}-note`} label="Note, if needed" value={note} set={setNote} busy={busy} required={false} />
    <Submit label={step === 'draft' ? 'Record the draft' : 'Record the filing'} busy={busy} />
  </form>;
}

export function LeaveForm({ serviceId, earliest, busy, onSubmit }: {
  serviceId: string; earliest: string; busy: boolean; onSubmit: (content: LeaveContent) => void;
}) {
  const [provider, setProvider] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [note, setNote] = useState('');
  const id = `leave-${serviceId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ serviceId, provider: provider.trim(), startsOn: from, endsOn: to || null, note: note.trim() });
  }}>
    <Field id={`${id}-provider`} label="Provider" value={provider} set={setProvider} busy={busy} min={2} max={200} />
    <DateField id={`${id}-from`} label="Leave starts on" value={from} set={setFrom} busy={busy} min={earliest} />
    <label htmlFor={`${id}-to`}>Leave ends on, if known</label>
    <input id={`${id}-to`} type="date" min={from || undefined} value={to} disabled={busy} onChange={e => setTo(e.target.value)} />
    <Field id={`${id}-note`} label="What was said, and by whom" value={note} set={setNote} busy={busy} />
    <Submit label="Record the leave" busy={busy} />
  </form>;
}

export function MissedForm({ serviceId, earliest, today, busy, onSubmit }: {
  serviceId: string; earliest: string; today: string; busy: boolean; onSubmit: (content: MissedContent) => void;
}) {
  const [on, setOn] = useState('');
  const [reason, setReason] = useState('');
  const id = `missed-${serviceId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ serviceId, missedOn: on, reason: reason.trim() });
  }}>
    <DateField id={`${id}-on`} label="Missed on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <Field id={`${id}-reason`} label="Why it did not happen" value={reason} set={setReason} busy={busy} />
    <Submit label="Record the missed visit" busy={busy} />
  </form>;
}

export function MakeUpForm({ missedId, earliest, today, busy, onSubmit }: {
  missedId: string; earliest: string; today: string; busy: boolean; onSubmit: (content: MakeUpContent) => void;
}) {
  const [on, setOn] = useState('');
  const [reference, setReference] = useState('');
  const id = `make-up-${missedId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ heldOn: on, reference: reference.trim() });
  }}>
    <DateField id={`${id}-on`} label="Make-up visit held on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <Field id={`${id}-reference`} label="Attendance record that shows it" value={reference} set={setReference} busy={busy} min={1} max={200} />
    <Submit label="Record the make-up visit" busy={busy} />
  </form>;
}

export function ResumedForm({ serviceId, earliest, today, busy, onSubmit }: {
  serviceId: string; earliest: string; today: string; busy: boolean; onSubmit: (content: ResumedContent) => void;
}) {
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [note, setNote] = useState('');
  const id = `resumed-${serviceId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ serviceId, resumedOn: on, reportedBy: by.trim(), note: note.trim() });
  }}>
    <DateField id={`${id}-on`} label="Resumed on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <Field id={`${id}-by`} label="Who reported it" value={by} set={setBy} busy={busy} min={2} max={200} />
    <Field id={`${id}-note`} label="What they said" value={note} set={setNote} busy={busy} />
    <Submit label="Record that it resumed" busy={busy} />
  </form>;
}
