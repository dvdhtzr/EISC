import { useState } from 'react';
import type { FamilyRecord, NameCorrection } from './family';
import { Panel } from './WorkspaceComponents';

export interface NameFields { name: string; documentId: string; reason: string }

export function NameForm({ record, busy, onSubmit, onCancel }: {
  record: FamilyRecord; busy: boolean; onSubmit: (fields: NameFields) => void; onCancel: () => void;
}) {
  const [fields, setFields] = useState<NameFields>({ name: record.childName ?? '', documentId: '', reason: '' });
  const set = (name: keyof NameFields) => (event: { target: { value: string } }) =>
    setFields({ ...fields, [name]: event.target.value });
  const name = fields.name.trim().replace(/\s+/g, ' ');

  return <Panel title="Correct the name">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ ...fields, name, reason: fields.reason.trim() });
    }}>
      <label htmlFor="name-new">Full name, as the document shows it</label>
      <input id="name-new" required minLength={2} maxLength={200} autoComplete="off" value={fields.name} disabled={busy}
        onChange={set('name')} />
      <label htmlFor="name-document">Verified document that shows it</label>
      <select id="name-document" required value={fields.documentId} disabled={busy} onChange={set('documentId')}>
        <option value="">Select a document</option>
        {record.documents.map(document => <option key={document.id} value={document.id}>{document.label}</option>)}
      </select>
      {record.documents.length === 0 && <p className="muted">
        This case has no verified document yet. File it under Documents and ask a supervisor to verify it.</p>}
      <label htmlFor="name-reason">Why the name changes</label>
      <input id="name-reason" required minLength={10} maxLength={500} autoComplete="off" value={fields.reason} disabled={busy}
        onChange={set('reason')} />
      <div className="action-row">
        <button type="submit" className="primary-button" disabled={busy || name === record.childName}>Send for approval</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </Panel>;
}

export interface NameDecisionFields { decision: string; finding: string }

export function NameDecisionForm({ item, busy, onSubmit }: {
  item: NameCorrection; busy: boolean; onSubmit: (fields: NameDecisionFields) => void;
}) {
  const [decision, setDecision] = useState('');
  const [finding, setFinding] = useState('');
  const disabled = busy || !item.document.openedByMe;

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ decision, finding: finding.trim() });
  }}>
    {!item.document.openedByMe && <p className="muted">Open the original before you decide.</p>}
    <label htmlFor={`decision-${item.id}`}>Your decision</label>
    <select id={`decision-${item.id}`} required value={decision} disabled={disabled} onChange={event => setDecision(event.target.value)}>
      <option value="">Select a decision</option>
      <option value="approved">Approve: the document shows this name</option>
      <option value="rejected">Reject: keep the current name</option>
    </select>
    <label htmlFor={`finding-${item.id}`}>What you checked</label>
    <input id={`finding-${item.id}`} required minLength={10} maxLength={500} autoComplete="off" value={finding} disabled={disabled}
      onChange={event => setFinding(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={disabled}>Record decision</button></div>
  </form>;
}
