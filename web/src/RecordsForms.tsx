import { useState } from 'react';
import { DateField, Submit } from './TransitionForms';

export interface AmendmentContent { receivedOn: string; requestedBy: string; recordNamed: string; requestedChange: string }
export interface DecisionContent {
  requestId: string; decision: 'accepted' | 'refused'; decidedOn: string; reason: string; changeMade: string | null; hearingNoticeOn: string | null;
}
export interface DestructionContent { receivedOn: string; requestedBy: string; scope: string }

function Text({ id, label, value, set, busy, max }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; max: number;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required minLength={3} maxLength={max} autoComplete="off" value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

export function AmendmentForm({ today, busy, onSubmit }: { today: string; busy: boolean; onSubmit: (content: AmendmentContent) => void }) {
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [record, setRecord] = useState('');
  const [change, setChange] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ receivedOn: on, requestedBy: by.trim(), recordNamed: record.trim(), requestedChange: change.trim() });
  }}>
    <DateField id="amendment-on" label="Amendment request received on" value={on} set={setOn} busy={busy} min="2000-01-01" max={today} />
    <Text id="amendment-by" label="Asked by (not the child's name)" value={by} set={setBy} busy={busy} max={200} />
    <Text id="amendment-record" label="Record the parent names" value={record} set={setRecord} busy={busy} max={300} />
    <Text id="amendment-change" label="Change the parent asks for" value={change} set={setChange} busy={busy} max={1000} />
    <Submit label="Record the amendment request" busy={busy} />
  </form>;
}

export function DecisionForm({ requestId, receivedOn, today, busy, onSubmit }: {
  requestId: string; receivedOn: string; today: string; busy: boolean; onSubmit: (content: DecisionContent) => void;
}) {
  const [decision, setDecision] = useState<'accepted' | 'refused' | ''>('');
  const [on, setOn] = useState('');
  const [reason, setReason] = useState('');
  const [change, setChange] = useState('');
  const [notice, setNotice] = useState('');
  const prefix = `decision-${requestId}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (decision) onSubmit({
      requestId, decision, decidedOn: on, reason: reason.trim(),
      changeMade: decision === 'accepted' ? change.trim() : null, hearingNoticeOn: decision === 'refused' ? notice : null
    });
  }}>
    <label htmlFor={`${prefix}-decision`}>Decision</label>
    <select id={`${prefix}-decision`} required value={decision} disabled={busy}
      onChange={e => setDecision(e.target.value as 'accepted' | 'refused')}>
      <option value="">Choose</option>
      <option value="accepted">Accepted: the record is amended</option>
      <option value="refused">Refused: the parent may ask for a hearing</option>
    </select>
    <DateField id={`${prefix}-on`} label="Decided on" value={on} set={setOn} busy={busy} min={receivedOn} max={today} />
    <Text id={`${prefix}-reason`} label="Reason" value={reason} set={setReason} busy={busy} max={1000} />
    {decision === 'accepted' && <Text id={`${prefix}-change`} label="What was changed, and where" value={change} set={setChange}
      busy={busy} max={1000} />}
    {decision === 'refused' && <DateField id={`${prefix}-notice`} label="Parent told of the right to a hearing on" value={notice}
      set={setNotice} busy={busy} min={on || receivedOn} max={today} />}
    <Submit label="Record the decision" busy={busy} />
  </form>;
}

export function DestructionForm({ today, busy, onSubmit }: { today: string; busy: boolean; onSubmit: (content: DestructionContent) => void }) {
  const [on, setOn] = useState('');
  const [by, setBy] = useState('');
  const [scope, setScope] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ receivedOn: on, requestedBy: by.trim(), scope: scope.trim() });
  }}>
    <DateField id="destruction-on" label="Destruction request received on" value={on} set={setOn} busy={busy} min="2000-01-01" max={today} />
    <Text id="destruction-by" label="Asked by (not the child's name)" value={by} set={setBy} busy={busy} max={200} />
    <Text id="destruction-scope" label="Records the parent wants destroyed" value={scope} set={setScope} busy={busy} max={500} />
    <Submit label="Record the destruction request" busy={busy} />
  </form>;
}
