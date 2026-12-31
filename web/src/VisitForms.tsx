import { useState } from 'react';
import { cancellers, places } from './visits';
import type { Canceller, Measurement, Place } from './visits';
import { domains } from './findings';

interface FormProps<T> { busy: boolean; onSubmit: (content: T) => void }

export function PlanVisitForm({ evaluators, busy, onSubmit }: FormProps<{
  start: string; minutes: number; place: Place; evaluatorId: string;
}> & { evaluators: string[] }) {
  const [start, setStart] = useState('');
  const [minutes, setMinutes] = useState('90');
  const [place, setPlace] = useState('');
  const [evaluatorId, setEvaluatorId] = useState(evaluators.length === 1 ? evaluators[0] : '');
  if (evaluators.length === 0) return <p role="alert">No evaluator is assigned to this case. An administrator can assign one.</p>;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ start: new Date(start).toISOString(), minutes: Number(minutes), place: place as Place, evaluatorId });
  }}>
    <fieldset disabled={busy}>
      <legend>Plan a visit</legend>
      <label htmlFor="visit-start">Starts at (your time)</label>
      <input id="visit-start" type="datetime-local" required value={start} onChange={event => setStart(event.target.value)} />
      <label htmlFor="visit-minutes">Planned minutes</label>
      <input id="visit-minutes" type="number" min={15} max={480} step={5} required value={minutes} onChange={event => setMinutes(event.target.value)} />
      <label htmlFor="visit-place">Where</label>
      <select id="visit-place" required value={place} onChange={event => setPlace(event.target.value)}>
        <option value="">Select a place</option>
        {Object.entries(places).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor="visit-evaluator">Evaluator</label>
      <select id="visit-evaluator" required value={evaluatorId} onChange={event => setEvaluatorId(event.target.value)}>
        <option value="">Select an evaluator</option>
        {evaluators.map(id => <option key={id} value={id}>{id}</option>)}
      </select>
    </fieldset>
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Plan the visit</button></div>
  </form>;
}

export function CancelVisitForm({ id, busy, onSubmit }: FormProps<{ cancelledBy: Canceller; reason: string }> & { id: string }) {
  const [by, setBy] = useState('');
  const [reason, setReason] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ cancelledBy: by as Canceller, reason: reason.trim() });
  }}>
    <label htmlFor={`cancel-by-${id}`}>Who cancelled</label>
    <select id={`cancel-by-${id}`} required value={by} disabled={busy} onChange={event => setBy(event.target.value)}>
      <option value="">Select who cancelled</option>
      {Object.entries(cancellers).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor={`cancel-reason-${id}`}>Why, and how you learned it</label>
    <input id={`cancel-reason-${id}`} required minLength={12} maxLength={500} autoComplete="off" value={reason} disabled={busy}
      onChange={event => setReason(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Record the cancellation</button></div>
  </form>;
}

export function CompleteVisitForm({ id, busy, onSubmit }: FormProps<{ note: string }> & { id: string }) {
  const [note, setNote] = useState('');
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ note: note.trim() }); }}>
    <label htmlFor={`complete-note-${id}`}>What took place</label>
    <input id={`complete-note-${id}`} required minLength={12} maxLength={500} autoComplete="off" value={note} disabled={busy}
      onChange={event => setNote(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Record that it took place</button></div>
  </form>;
}

const emptyRow = { domain: '', instrument: '', unit: '' };

// What the report says, typed in from the original. EISC compares it with the other reports and changes none of them.
export function ReportDetailsForm({ id, busy, onSubmit }: FormProps<{
  childName: string; birthDate: string; evaluatedOn: string; ageMonths: number | null; measurements: Measurement[];
}> & { id: string }) {
  const [fields, setFields] = useState({ childName: '', birthDate: '', evaluatedOn: '', ageMonths: '' });
  const [rows, setRows] = useState<Measurement[]>([]);
  const set = (name: keyof typeof fields) => (event: { target: { value: string } }) => setFields(current => ({ ...current, [name]: event.target.value }));
  const change = (index: number, part: Partial<Measurement>) => setRows(current => current.map((row, at) => at === index ? { ...row, ...part } : row));
  const today = new Date().toLocaleDateString('en-CA');

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({
      childName: fields.childName.trim(), birthDate: fields.birthDate, evaluatedOn: fields.evaluatedOn,
      ageMonths: fields.ageMonths === '' ? null : Number(fields.ageMonths),
      measurements: rows.map(row => ({ domain: row.domain, instrument: row.instrument.trim(), unit: row.unit.trim() }))
    });
  }}>
    <fieldset disabled={busy}>
      <legend>What the report says</legend>
      <label htmlFor={`details-name-${id}`}>Name of the child</label>
      <input id={`details-name-${id}`} required minLength={2} maxLength={120} autoComplete="off" value={fields.childName} onChange={set('childName')} />
      <label htmlFor={`details-birth-${id}`}>Birth date</label>
      <input id={`details-birth-${id}`} type="date" required max={fields.evaluatedOn || today} value={fields.birthDate} onChange={set('birthDate')} />
      <label htmlFor={`details-evaluated-${id}`}>Date of the evaluation</label>
      <input id={`details-evaluated-${id}`} type="date" required min={fields.birthDate || undefined} max={today} value={fields.evaluatedOn}
        onChange={set('evaluatedOn')} />
      <label htmlFor={`details-age-${id}`}>Age in months, if the report states it</label>
      <input id={`details-age-${id}`} type="number" min={0} max={60} value={fields.ageMonths} onChange={set('ageMonths')} />
    </fieldset>
    {rows.map((row, index) => <fieldset key={index} disabled={busy}>
      <legend>Result {index + 1}</legend>
      <label htmlFor={`details-domain-${id}-${index}`}>Domain of result {index + 1}</label>
      <select id={`details-domain-${id}-${index}`} required value={row.domain} onChange={event => change(index, { domain: event.target.value })}>
        <option value="">Select a domain</option>
        {Object.entries(domains).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor={`details-instrument-${id}-${index}`}>Instrument of result {index + 1}</label>
      <input id={`details-instrument-${id}-${index}`} required maxLength={120} autoComplete="off" value={row.instrument}
        onChange={event => change(index, { instrument: event.target.value })} />
      <label htmlFor={`details-unit-${id}-${index}`}>Unit of result {index + 1}</label>
      <input id={`details-unit-${id}-${index}`} required maxLength={60} autoComplete="off" value={row.unit}
        onChange={event => change(index, { unit: event.target.value })} />
      <button type="button" className="secondary-button" onClick={() => setRows(rows.filter((_, at) => at !== index))}>Remove result {index + 1}</button>
    </fieldset>)}
    <p className="muted">Check it against the original before you save. Later it can be changed only with a new version of the report.</p>
    <div className="action-row">
      {rows.length < 20 && <button type="button" className="secondary-button" disabled={busy} onClick={() => setRows([...rows, emptyRow])}>Add a result</button>}
      <button type="submit" className="primary-button" disabled={busy}>Save the report details</button>
    </div>
  </form>;
}
