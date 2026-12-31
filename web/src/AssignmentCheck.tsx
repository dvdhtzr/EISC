import { useState } from 'react';
import { assignmentFact, assignmentStatus } from './family';
import type { AssignmentCheck, FamilyRecord } from './family';
import { Panel } from './WorkspaceComponents';

export interface CheckFields { outcome: string; note: string; state: string }

// The coordinator compares the case with the referral, once, soon after the assignment.
export function AssignmentCheckPanel({ record, check, busy, onSubmit }: {
  record: FamilyRecord; check: AssignmentCheck; busy: boolean; onSubmit: (fields: CheckFields) => void;
}) {
  const [outcome, setOutcome] = useState('');
  const [note, setNote] = useState('');
  const { last, missing } = check;

  return <Panel title="Assignment check">
    <p data-assignment-check={check.status}><strong>{assignmentStatus[check.status]}</strong>
      {check.dueOn && check.status !== 'done' && ` ${check.late ? 'It was due on' : 'Due on'} ${check.dueOn}.`}</p>
    {last && <p>{last.outcome === 'confirmed' ? 'Confirmed' : 'Problem reported'} by {last.by}, {new Date(last.at).toLocaleString()}
      {last.note && `: ${last.note}`}</p>}
    {record.canEdit && check.status !== 'done' && <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ outcome, note: note.trim(), state: check.state });
    }}>
      <p>Compare the EI number, name, birth date, address, caregivers and language on this page with the referral.
        The assigned coordinator is {check.coordinatorId ?? 'missing'}.</p>
      {missing.length > 0 && <p>Still missing: {missing.map(fact => assignmentFact[fact] ?? fact).join(', ')}.</p>}
      <label htmlFor="assignment-outcome">Result</label>
      <select id="assignment-outcome" required value={outcome} disabled={busy} onChange={event => setOutcome(event.target.value)}>
        <option value="">Select a result</option>
        <option value="confirmed" disabled={missing.length > 0}>Everything is recorded and matches the referral</option>
        <option value="problem">Something is wrong or missing</option>
      </select>
      <label htmlFor="assignment-note">{outcome === 'problem' ? 'What is wrong' : 'Note (optional)'}</label>
      <input id="assignment-note" required={outcome === 'problem'} minLength={10} maxLength={500} autoComplete="off" value={note}
        disabled={busy} onChange={event => setNote(event.target.value)} />
      <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Record check</button></div>
    </form>}
  </Panel>;
}
