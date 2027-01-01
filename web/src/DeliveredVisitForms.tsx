import { useState } from 'react';
import { modeLabels } from './serviceVisits';
import type { DeliveryMode, VisitDocument, VisitProvider } from './serviceVisits';

export interface DeliveredContent {
  serviceId: string; source: 'session_note' | 'parent'; visitedOn: string; providerId: string | null; startTime: string | null;
  minutes: number | null; mode: DeliveryMode | null; sessionNoteId: string | null; progress: string | null;
  reportedBy: string | null; note: string | null;
}

function Choice({ id, label, value, set, busy, options }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; options: [string, string][];
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <select id={id} required value={value} disabled={busy} onChange={e => set(e.target.value)}>
      <option value="">Choose</option>
      {options.map(([key, text]) => <option key={key} value={key}>{text}</option>)}
    </select>
  </>;
}

function Text({ id, label, value, set, busy, min = 3, max = 500, required = true }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; min?: number; max?: number; required?: boolean;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required={required} minLength={min} maxLength={max} autoComplete="off" value={value} disabled={busy}
      onChange={e => set(e.target.value)} />
  </>;
}

const documentOption = (document: VisitDocument): [string, string] =>
  [document.documentId, `${document.label}, received ${document.receivedOn}`];

// A visit from the provider's signed session note, or a parent's report of one.
export function DeliveredForm({ serviceId, providers, documents, earliest, today, busy, onSubmit }: {
  serviceId: string; providers: VisitProvider[]; documents: VisitDocument[]; earliest: string; today: string; busy: boolean;
  onSubmit: (content: DeliveredContent) => void;
}) {
  const [source, setSource] = useState<'session_note' | 'parent' | ''>('');
  const [on, setOn] = useState('');
  const [provider, setProvider] = useState('');
  const [time, setTime] = useState('');
  const [minutes, setMinutes] = useState('');
  const [mode, setMode] = useState('');
  const [document, setDocument] = useState('');
  const [progress, setProgress] = useState('');
  const [by, setBy] = useState('');
  const [note, setNote] = useState('');
  const id = `delivered-${serviceId}`;
  const fromNote = source === 'session_note';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!source) return;
    onSubmit({
      serviceId, source, visitedOn: on, providerId: fromNote ? provider : null, startTime: fromNote ? time : null,
      minutes: fromNote ? Number(minutes) : null, mode: fromNote ? mode as DeliveryMode : null, sessionNoteId: fromNote ? document : null,
      progress: fromNote ? progress.trim() || null : null, reportedBy: fromNote ? null : by.trim(), note: fromNote ? null : note.trim()
    });
  }}>
    <Choice id={`${id}-source`} label="Recorded from" value={source} set={value => setSource(value as typeof source)} busy={busy}
      options={[['session_note', "The provider's signed session note"], ['parent', "A parent's report (never billed)"]]} />
    <label htmlFor={`${id}-on`}>Day of the visit</label>
    <input id={`${id}-on`} type="date" required min={earliest} max={today} value={on} disabled={busy} onChange={e => setOn(e.target.value)} />
    {fromNote && <>
      <Choice id={`${id}-provider`} label="Provider" value={provider} set={setProvider} busy={busy}
        options={providers.map(p => [p.id, `${p.name}, ${p.providerNumber}`])} />
      <label htmlFor={`${id}-time`}>Started at</label>
      <input id={`${id}-time`} type="time" required value={time} disabled={busy} onChange={e => setTime(e.target.value)} />
      <label htmlFor={`${id}-minutes`}>Minutes, as the note says</label>
      <input id={`${id}-minutes`} type="number" required min={1} max={480} step={1} value={minutes} disabled={busy}
        onChange={e => setMinutes(e.target.value)} />
      <Choice id={`${id}-mode`} label="Delivered" value={mode} set={setMode} busy={busy} options={Object.entries(modeLabels)} />
      <Choice id={`${id}-note`} label="Session note, filed under Documents" value={document} set={setDocument} busy={busy}
        options={documents.map(documentOption)} />
      <Text id={`${id}-progress`} label="Progress toward the plan, as the note says (optional)" value={progress} set={setProgress}
        busy={busy} required={false} />
    </>}
    {source === 'parent' && <>
      <Text id={`${id}-by`} label="Who reported it" value={by} set={setBy} busy={busy} min={2} max={200} />
      <Text id={`${id}-said`} label="What they said" value={note} set={setNote} busy={busy} />
    </>}
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Record the visit</button></div>
  </form>;
}

export function CaregiverLogForm({ visitId, documents, busy, onSubmit }: {
  visitId: string; documents: VisitDocument[]; busy: boolean; onSubmit: (content: { documentId: string }) => void;
}) {
  const [document, setDocument] = useState('');
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ documentId: document }); }}>
    <Choice id={`log-${visitId}`} label="Caregiver log, filed under Documents" value={document} set={setDocument} busy={busy}
      options={documents.map(documentOption)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Add the caregiver log</button></div>
  </form>;
}

export function WithdrawForm({ visitId, busy, onSubmit }: {
  visitId: string; busy: boolean; onSubmit: (content: { reason: string }) => void;
}) {
  const [reason, setReason] = useState('');
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ reason: reason.trim() }); }}>
    <Text id={`withdraw-${visitId}`} label="Why it was recorded by mistake" value={reason} set={setReason} busy={busy} min={10} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Withdraw the visit</button></div>
  </form>;
}
