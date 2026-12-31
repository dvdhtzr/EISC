import { useState } from 'react';
import { noticeMethods } from './transition';
import type { NoticeMethod } from './transition';

export interface NoticeContent { givenOn: string; method: NoticeMethod; note: string | null }
export interface ObjectionContent { receivedOn: string; signedBy: string; note: string }

function DateField({ id, label, value, set, busy, min, max }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min: string; max: string;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} type="date" required min={min} max={max} value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

function Submit({ label, busy }: { label: string; busy: boolean }) {
  return <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>{label}</button></div>;
}

export function NoticeForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: NoticeContent) => void;
}) {
  const [on, setOn] = useState('');
  const [method, setMethod] = useState<NoticeMethod | ''>('');
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (method) onSubmit({ givenOn: on, method, note: note.trim() || null });
  }}>
    <DateField id="notice-on" label="Given to the parent on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="notice-method">How it was given</label>
    <select id="notice-method" required value={method} disabled={busy} onChange={e => setMethod(e.target.value as NoticeMethod)}>
      <option value="">Choose</option>
      {Object.entries(noticeMethods).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor="notice-note">Note, if needed</label>
    <input id="notice-note" minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the notice" busy={busy} />
  </form>;
}

export function ObjectionForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: ObjectionContent) => void;
}) {
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ receivedOn: on, signedBy: by.trim(), note: note.trim() });
  }}>
    <DateField id="objection-on" label="Written objection received on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="objection-by">Signed by</label>
    <input id="objection-by" required minLength={2} maxLength={200} autoComplete="off" value={by} disabled={busy} onChange={e => setBy(e.target.value)} />
    <label htmlFor="objection-note">What it says</label>
    <input id="objection-note" required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the objection" busy={busy} />
  </form>;
}
