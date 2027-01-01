import { useState } from 'react';
import { familyChoices, noticeMethods, stepKinds } from './transition';
import type { FamilyChoice, NoticeMethod, StepKind } from './transition';

export interface NoticeContent { givenOn: string; method: NoticeMethod; note: string | null }
export interface ObjectionContent { receivedOn: string; signedBy: string; note: string }

export function DateField({ id, label, value, set, busy, min, max }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min: string; max: string;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} type="date" required min={min} max={max} value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

export function Submit({ label, busy }: { label: string; busy: boolean }) {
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

export interface StepContent {
  kind: StepKind; occurredOn: string; source: string; note: string; eligible: boolean | null; choice: FamilyChoice | null;
  assessmentsDone: boolean | null; missing: string | null; parentJoined: boolean | null; place: string | null;
}

export function StepForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: StepContent) => void;
}) {
  const [kind, setKind] = useState<StepKind | ''>('');
  const [on, setOn] = useState('');
  const [source, setSource] = useState('');
  const [note, setNote] = useState('');
  const [eligible, setEligible] = useState('');
  const [choice, setChoice] = useState<FamilyChoice | ''>('');
  const [done, setDone] = useState('');
  const [missing, setMissing] = useState('');
  const [joined, setJoined] = useState('');
  const [place, setPlace] = useState('');
  const yesNo = (id: string, label: string, value: string, set: (value: string) => void) => <>
    <label htmlFor={id}>{label}</label>
    <select id={id} required value={value} disabled={busy} onChange={e => set(e.target.value)}>
      <option value="">Choose</option><option value="yes">Yes</option><option value="no">No</option>
    </select>
  </>;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!kind) return;
    onSubmit({
      kind, occurredOn: on, source: source.trim(), note: note.trim(),
      eligible: kind === 'committee_decision' ? eligible === 'yes' : null,
      choice: kind === 'family_choice' && choice ? choice : null,
      assessmentsDone: kind === 'evaluation_update' ? done === 'yes' : null,
      missing: kind === 'evaluation_update' ? missing.trim() || null : null,
      parentJoined: kind === 'evaluation_update' ? joined === 'yes' : null,
      place: kind === 'placement' ? place.trim() : null
    });
  }}>
    <label htmlFor="step-kind">What happened</label>
    <select id="step-kind" required value={kind} disabled={busy} onChange={e => setKind(e.target.value as StepKind)}>
      <option value="">Choose</option>
      {Object.entries(stepKinds).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <DateField id="step-on" label="On" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    {kind === 'committee_decision' && yesNo('step-eligible', 'Found eligible for preschool special education', eligible, setEligible)}
    {kind === 'family_choice' && <>
      <label htmlFor="step-choice">The family chose</label>
      <select id="step-choice" required value={choice} disabled={busy} onChange={e => setChoice(e.target.value as FamilyChoice)}>
        <option value="">Choose</option>
        {Object.entries(familyChoices).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
    </>}
    {kind === 'evaluation_update' && <>
      {yesNo('step-done', 'Assessments reported finished', done, setDone)}
      <label htmlFor="step-missing">Still missing, if anything</label>
      <input id="step-missing" minLength={2} maxLength={200} autoComplete="off" value={missing} disabled={busy} onChange={e => setMissing(e.target.value)} />
      {yesNo('step-joined', 'The parent took part', joined, setJoined)}
    </>}
    {kind === 'placement' && <>
      <label htmlFor="step-place">Where</label>
      <input id="step-place" required minLength={2} maxLength={200} autoComplete="off" value={place} disabled={busy} onChange={e => setPlace(e.target.value)} />
    </>}
    <label htmlFor="step-source">Who said so, or which paper</label>
    <input id="step-source" required minLength={2} maxLength={200} autoComplete="off" value={source} disabled={busy} onChange={e => setSource(e.target.value)} />
    <label htmlFor="step-note">What it says</label>
    <input id="step-note" required minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the step" busy={busy} />
  </form>;
}
