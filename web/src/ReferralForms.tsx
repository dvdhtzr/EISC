import { useState } from 'react';
import { Panel } from './WorkspaceComponents';
import { maximumBytes } from './documents';
import type { Referral, ReferralMatch } from './referrals';

export interface EntryFields { childName: string; birthDate: string; eiNumber: string; referralDate: string }

export function EntryForm({ today, busy, onSubmit, onCancel }: {
  today: string; busy: boolean; onSubmit: (file: File, fields: EntryFields) => void; onCancel: () => void;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [fields, setFields] = useState<EntryFields>({ childName: '', birthDate: '', eiNumber: '', referralDate: '' });
  const set = (name: keyof EntryFields) => (event: { target: { value: string } }) =>
    setFields({ ...fields, [name]: event.target.value });
  const tooLarge = file !== null && file.size > maximumBytes;

  return <Panel title="Enter a referral">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      if (file && !tooLarge) onSubmit(file, { ...fields, childName: fields.childName.trim(), eiNumber: fields.eiNumber.trim() });
    }}>
      <label htmlFor="referral-file">Referral document</label>
      <input id="referral-file" type="file" required accept="application/pdf,image/png,image/jpeg" disabled={busy}
        aria-describedby="referral-file-help" onChange={event => setFile(event.target.files?.[0] ?? null)} />
      <p className="muted" id="referral-file-help">PDF, PNG or JPEG, up to 16 MB.</p>
      {tooLarge && <p className="error-message" role="alert">This file is larger than 16 MB. Choose a smaller one.</p>}
      <label htmlFor="referral-name">Child's name, as the document prints it</label>
      <input id="referral-name" required minLength={2} maxLength={200} autoComplete="off" value={fields.childName}
        disabled={busy} onChange={set('childName')} />
      <label htmlFor="referral-birth">Birth date</label>
      <input id="referral-birth" type="date" required max={fields.referralDate || today} value={fields.birthDate}
        disabled={busy} onChange={set('birthDate')} />
      <label htmlFor="referral-number">EI number</label>
      <input id="referral-number" required maxLength={100} pattern="\s*[A-Za-z0-9][A-Za-z0-9\-]*\s*" autoComplete="off"
        title="Letters, digits and hyphens" value={fields.eiNumber} disabled={busy} onChange={set('eiNumber')} />
      <label htmlFor="referral-date">Referral date</label>
      <input id="referral-date" type="date" required max={today} value={fields.referralDate} disabled={busy}
        aria-describedby="referral-date-help" onChange={set('referralDate')} />
      <p className="muted" id="referral-date-help">Day one of the 45 days.</p>
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy}>Save referral</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

export interface DecisionFields {
  decision: 'verified' | 'hold'; coordinatorId: string | null; sameChildId: string | null;
  differentChildIds: string[]; finding: string;
}

export function ReferralDecisionForm({ item, coordinators, busy, onSubmit }: {
  item: Referral; coordinators: string[]; busy: boolean; onSubmit: (fields: DecisionFields) => void;
}) {
  // Only a hold can follow a verified referral. It stops the admission.
  const [decision, setDecision] = useState<'' | 'verified' | 'hold'>(item.status === 'verified' ? 'hold' : '');
  const [coordinatorId, setCoordinatorId] = useState('');
  const [answers, setAnswers] = useState<Record<string, 'same' | 'different'>>({});
  const [finding, setFinding] = useState('');
  const field = `referral-${item.id}`;
  const namesakes = item.matches.filter(match => match.kind === 'child' && match.sameDetails);

  function answer(match: ReferralMatch, value: 'same' | 'different') {
    // Only one of them can be this child.
    setAnswers(value === 'same'
      ? Object.fromEntries(namesakes.map(other => [other.id, other.id === match.id ? 'same' : 'different']))
      : { ...answers, [match.id]: value });
  }

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!decision) return;
    const verified = decision === 'verified';
    onSubmit({
      decision, coordinatorId: verified ? coordinatorId : null,
      sameChildId: verified ? namesakes.find(match => answers[match.id] === 'same')?.id ?? null : null,
      differentChildIds: verified ? namesakes.filter(match => answers[match.id] === 'different').map(match => match.id) : [],
      finding: finding.trim()
    });
  }}>
    {!item.openedByMe && <p className="muted">Open the original before you decide.</p>}
    <label htmlFor={`${field}-decision`}>Your decision</label>
    <select id={`${field}-decision`} required value={decision} disabled={busy}
      onChange={event => setDecision(event.target.value as typeof decision)}>
      <option value="">Select a decision</option>
      {item.status !== 'verified' && <option value="verified">Verified: the document matches this child</option>}
      <option value="hold">Hold: do not admit</option>
    </select>
    {decision === 'verified' && <>
      {namesakes.map(match => <fieldset key={match.id}>
        <legend>Is this the known child {match.childName}, EI number {match.eiNumber ?? 'unknown'}?</legend>
        {(['same', 'different'] as const).map(value => <label key={value}>
          <input type="radio" name={`${field}-${match.id}`} required checked={answers[match.id] === value} disabled={busy}
            onChange={() => answer(match, value)} /> {value === 'same' ? 'Yes, the same child' : 'No, a different child'}
        </label>)}
      </fieldset>)}
      <label htmlFor={`${field}-coordinator`}>First coordinator</label>
      <select id={`${field}-coordinator`} required value={coordinatorId} disabled={busy}
        onChange={event => setCoordinatorId(event.target.value)}>
        <option value="">Select a coordinator</option>
        {coordinators.map(id => <option key={id} value={id}>{id}</option>)}
      </select>
    </>}
    <label htmlFor={`${field}-finding`}>What you compared, or why it is on hold</label>
    <input id={`${field}-finding`} required minLength={10} maxLength={500} autoComplete="off" value={finding}
      disabled={busy} onChange={event => setFinding(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy || !item.openedByMe}>Record decision</button></div>
  </form>;
}
