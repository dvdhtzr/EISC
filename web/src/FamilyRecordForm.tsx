import { Fragment, useState } from 'react';
import type { ReactNode } from 'react';
import { coverage, interpreterNeed, kindName, noticeMethod, noticeType, relationship, withoutPlan } from './family';
import type { FamilyChange, FamilyDetails, FamilyEntry, FamilyKind } from './family';
import { Panel } from './WorkspaceComponents';

// What is being recorded. The entry is the current one that the page shows.
export interface FamilyEdit { kind: FamilyKind; change: FamilyChange; entry: FamilyEntry | null }

export interface FamilyFields {
  kind: FamilyKind; change: FamilyChange; subject: string | null; expects: string | null;
  validFrom: string; source: string; details: FamilyDetails | null;
}

const action = { new: 'Record a change', correction: 'Correct a mistake', end: 'Record the end' };

const inputs: Record<FamilyKind, { name: string; label: string; required?: boolean; maxLength: number; pattern?: string; hint?: string }[]> = {
  address: [
    { name: 'street', label: 'Street and number', required: true, maxLength: 200 },
    { name: 'unit', label: 'Apartment or unit (optional)', maxLength: 50 },
    { name: 'city', label: 'City', required: true, maxLength: 100 },
    { name: 'state', label: 'State (two letters)', required: true, maxLength: 2, pattern: '[A-Z]{2}', hint: 'Two capital letters, such as NY' },
    { name: 'postalCode', label: 'ZIP code', required: true, maxLength: 10, pattern: '[0-9]{5}(-[0-9]{4})?', hint: 'Five digits, such as 11201' }
  ],
  language: [{ name: 'language', label: 'Language spoken at home', required: true, maxLength: 100 }],
  caregiver: [
    { name: 'name', label: 'Full name', required: true, maxLength: 200 },
    { name: 'phone', label: 'Phone (optional)', maxLength: 30, pattern: '[0-9+\\(\\). x\\-]{7,30}', hint: 'Digits, such as 212-555-0100' },
    { name: 'contactNote', label: 'When and how to reach them (optional)', maxLength: 200 },
    { name: 'language', label: 'Language they speak (optional)', maxLength: 100 }
  ],
  insurance: [
    { name: 'insurer', label: 'Name of the insurance', maxLength: 200 },
    { name: 'memberNumber', label: 'Member number (optional)', maxLength: 50 },
    { name: 'holder', label: 'Policy holder (optional)', maxLength: 200 }
  ],
  notice: [{ name: 'recipient', label: 'Given to', required: true, maxLength: 200 }]
};

const dateLabel: Record<FamilyKind, string> = {
  address: 'True since', language: 'True since', caregiver: 'True since', insurance: 'Covered since', notice: 'Given on'
};

export function FamilyRecordForm({ edit, today, busy, onSubmit, onCancel }: {
  edit: FamilyEdit; today: string; busy: boolean; onSubmit: (fields: FamilyFields) => void; onCancel: () => void;
}) {
  const { kind, change, entry } = edit;
  // A new address starts empty, so that no part of the old one stays by mistake.
  const [details, setDetails] = useState<FamilyDetails>(
    kind === 'address' && change === 'new' ? { state: 'NY' } : entry?.details ?? {});
  const [validFrom, setValidFrom] = useState(change === 'correction' ? entry?.validFrom ?? '' : '');
  const [source, setSource] = useState('');
  // An answer can make other fields meaningless, so they are left out.
  const fields = inputs[kind].filter(() => kind !== 'insurance' || !withoutPlan.includes(details.coverage ?? ''));
  const shown = kind === 'insurance' && fields.length === 0 ? { coverage: details.coverage }
    : kind === 'notice' && details.notice !== 'other' ? { ...details, title: undefined } : details;
  const set = (name: string) => (event: { target: { value: string } }) => setDetails({ ...details, [name]: event.target.value });
  const choice = (name: string, label: string, options: Record<string, string>): ReactNode => <>
    <label htmlFor={`family-${name}`}>{label}</label>
    <select id={`family-${name}`} required value={details[name] ?? ''} disabled={busy} onChange={set(name)}>
      <option value="">Select an answer</option>
      {Object.entries(options).map(([value, text]) => <option key={value} value={value}>{text}</option>)}
    </select>
  </>;

  return <Panel title={entry ? `${action[change]}: ${entry.details?.name ?? kindName[kind].toLowerCase()}` : `Add ${kindName[kind].toLowerCase()}`}>
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ kind, change, subject: ['caregiver', 'insurance', 'notice'].includes(kind) ? entry?.subject ?? null : null, expects: entry?.id ?? null, validFrom,
        source: source.trim(), details: change === 'end' ? null : shown });
    }}>
      {change !== 'end' && kind === 'insurance' && choice('coverage', 'Coverage', coverage)}
      {change !== 'end' && kind === 'notice' && <>
        {choice('notice', 'Notice', noticeType)}
        {details.notice === 'other' && <>
          <label htmlFor="family-title">Name of the notice</label>
          <input id="family-title" required maxLength={200} autoComplete="off" value={details.title ?? ''} disabled={busy} onChange={set('title')} />
        </>}
        {choice('method', 'How it was given', noticeMethod)}
      </>}
      {change !== 'end' && fields.map(({ name, label, hint, required, ...rules }) => <Fragment key={name}>
        <label htmlFor={`family-${name}`}>{label}</label>
        <input id={`family-${name}`} {...rules} title={hint}
          required={required || (name === 'insurer' && details.coverage === 'commercial')} autoComplete="off" value={details[name] ?? ''} disabled={busy} onChange={set(name)} />
      </Fragment>)}
      {change !== 'end' && kind === 'caregiver' && <>
        {choice('relationship', 'Relationship to the child', relationship)}
        {choice('interpreter', 'Interpreter', interpreterNeed)}
      </>}
      <label htmlFor="family-from">{change === 'end' ? 'Ended on' : dateLabel[kind]}</label>
      <input id="family-from" type="date" required max={today} value={validFrom} disabled={busy} onChange={event => setValidFrom(event.target.value)} />
      <label htmlFor="family-source">{kind === 'notice' ? 'Where this is documented' : 'Who told you, and how'}</label>
      <input id="family-source" required minLength={3} maxLength={200} autoComplete="off" value={source} disabled={busy}
        onChange={event => setSource(event.target.value)} />
      {kind === 'caregiver' && <p className="muted">
        This does not decide who may sign for the child. A supervisor records that separately, from a verified document.</p>}
      {kind === 'insurance' && <p className="muted">
        This is for information. It changes nothing in billing.</p>}
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Save</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}
