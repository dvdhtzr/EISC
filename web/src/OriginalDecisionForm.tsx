import { useState } from 'react';

export interface DecisionFields { decision: string; finding: string }

/** A supervisor compares what was entered with the original, and approves or rejects it. */
export function OriginalDecisionForm({ id, opened, approve, reject, busy, onSubmit }: {
  id: string; opened: boolean; approve: string; reject: string; busy: boolean; onSubmit: (fields: DecisionFields) => void;
}) {
  const [decision, setDecision] = useState('');
  const [finding, setFinding] = useState('');
  const disabled = busy || !opened;

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ decision, finding: finding.trim() });
  }}>
    {!opened && <p className="muted">Open the original before you decide.</p>}
    <label htmlFor={`decision-${id}`}>Your decision</label>
    <select id={`decision-${id}`} required value={decision} disabled={disabled} onChange={event => setDecision(event.target.value)}>
      <option value="">Select a decision</option>
      <option value="approved">{approve}</option>
      <option value="rejected">{reject}</option>
    </select>
    <label htmlFor={`finding-${id}`}>What you checked</label>
    <input id={`finding-${id}`} required minLength={10} maxLength={500} autoComplete="off" value={finding} disabled={disabled}
      onChange={event => setFinding(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={disabled}>Record decision</button></div>
  </form>;
}
