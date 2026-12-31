import { useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { Panel } from './WorkspaceComponents';
import { kindLabels, maximumBytes } from './documents';
import type { CaseDocument, DocumentKind, DocumentRequest } from './documents';

const kinds = Object.entries(kindLabels) as [DocumentKind, string][];

function KindOptions({ prompt }: { prompt: string }) {
  return <>
    <option value="">{prompt}</option>
    {kinds.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
  </>;
}

function Actions({ busy, submit, onCancel }: { busy: boolean; submit: ReactNode; onCancel: () => void }) {
  return <div className="action-row">
    <button className="primary-button" disabled={busy}>{submit}</button>
    <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
  </div>;
}

export interface FilingFields { kind: string; label: string; receivedOn: string; requestId: string | null }

export function FilingForm({ request, today, busy, onSubmit, onCancel }: {
  request: DocumentRequest | null; today: string; busy: boolean;
  onSubmit: (file: File, fields: FilingFields) => void; onCancel: () => void;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [kind, setKind] = useState<string>(request?.kind ?? '');
  const [label, setLabel] = useState('');
  const [receivedOn, setReceivedOn] = useState('');
  const tooLarge = file !== null && file.size > maximumBytes;

  function submit(event: FormEvent) {
    event.preventDefault();
    if (file && !tooLarge) onSubmit(file, { kind, label: label.trim(), receivedOn, requestId: request?.id ?? null });
  }

  return <Panel title={request ? `File the answer to: ${request.label}` : 'File a document'}>
    <form className="operational-form" onSubmit={submit}>
      <label htmlFor="document-file">File</label>
      <input id="document-file" type="file" required accept="application/pdf,image/png,image/jpeg" disabled={busy}
        aria-describedby="document-file-help" onChange={event => setFile(event.target.files?.[0] ?? null)} />
      <p className="muted" id="document-file-help">PDF, PNG or JPEG, up to 16 MB.</p>
      {tooLarge && <p className="error-message" role="alert">This file is larger than 16 MB. Choose a smaller one.</p>}
      <label htmlFor="document-kind">What you think it is</label>
      <select id="document-kind" required value={kind} disabled={busy} onChange={event => setKind(event.target.value)}>
        <KindOptions prompt="Select a kind" />
      </select>
      <label htmlFor="document-label">Short description</label>
      <input id="document-label" required minLength={3} maxLength={200} autoComplete="off" value={label} disabled={busy}
        onChange={event => setLabel(event.target.value)} />
      <label htmlFor="document-received">Received on</label>
      <input id="document-received" type="date" required max={today} disabled={busy} value={receivedOn}
        min={request?.steps.find(step => step.step === 'sent')?.occurredOn}
        onChange={event => setReceivedOn(event.target.value)} />
      <Actions busy={busy} submit="File document" onCancel={onCancel} />
    </form>
  </Panel>;
}

export interface RequestFields { kind: string; label: string; recipient: string; requestedOn: string }

export function RequestForm({ today, busy, onSubmit, onCancel }: {
  today: string; busy: boolean; onSubmit: (fields: RequestFields) => void; onCancel: () => void;
}) {
  const [fields, setFields] = useState<RequestFields>({ kind: '', label: '', recipient: '', requestedOn: today });
  const set = (name: keyof RequestFields) => (event: { target: { value: string } }) =>
    setFields({ ...fields, [name]: event.target.value });

  return <Panel title="Ask for a document">
    <form className="operational-form" onSubmit={event => {
      event.preventDefault();
      onSubmit({ ...fields, label: fields.label.trim(), recipient: fields.recipient.trim() });
    }}>
      <label htmlFor="request-kind">Kind of document</label>
      <select id="request-kind" required value={fields.kind} disabled={busy} onChange={set('kind')}>
        <KindOptions prompt="Select a kind" />
      </select>
      <label htmlFor="request-label">What you need</label>
      <input id="request-label" required minLength={3} maxLength={200} autoComplete="off" value={fields.label}
        disabled={busy} onChange={set('label')} />
      <label htmlFor="request-recipient">Who must provide it</label>
      <input id="request-recipient" required minLength={2} maxLength={200} autoComplete="off" value={fields.recipient}
        disabled={busy} onChange={set('recipient')} />
      <label htmlFor="request-date">Requested on</label>
      <input id="request-date" type="date" required max={today} value={fields.requestedOn} disabled={busy}
        onChange={set('requestedOn')} />
      <Actions busy={busy} submit="Save request" onCancel={onCancel} />
    </form>
  </Panel>;
}

export type Step = 'sent' | 'returned' | 'withdrawn';
const stepText: Record<Step, { date: string; submit: string }> = {
  sent: { date: 'Sent on', submit: 'Record as sent' },
  returned: { date: 'Returned on', submit: 'Record as returned' },
  withdrawn: { date: 'Withdrawn on', submit: 'Withdraw request' }
};

export function StepForm({ request, step, today, busy, onSubmit, onCancel }: {
  request: DocumentRequest; step: Step; today: string; busy: boolean;
  onSubmit: (occurredOn: string, reason: string | null) => void; onCancel: () => void;
}) {
  const [occurredOn, setOccurredOn] = useState(step === 'withdrawn' ? today : '');
  const [reason, setReason] = useState('');
  const field = `${step}-${request.id}`;
  const earliest = [request.requestedOn, ...request.steps.map(item => item.occurredOn)].sort((a, b) => a.localeCompare(b)).at(-1);

  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit(occurredOn, step === 'withdrawn' ? reason.trim() : null);
  }}>
    <label htmlFor={`${field}-date`}>{stepText[step].date}</label>
    <input id={`${field}-date`} type="date" required min={earliest} max={today} value={occurredOn} disabled={busy}
      onChange={event => setOccurredOn(event.target.value)} />
    {step === 'withdrawn' && <>
      <label htmlFor={`${field}-reason`}>Why it is no longer needed</label>
      <input id={`${field}-reason`} required minLength={10} maxLength={500} autoComplete="off" value={reason}
        disabled={busy} onChange={event => setReason(event.target.value)} />
    </>}
    <Actions busy={busy} submit={stepText[step].submit} onCancel={onCancel} />
  </form>;
}

export interface DecisionFields {
  decision: 'verified' | 'rejected'; kind: string | null; requestId: string | null; finding: string;
}

export function ReviewForm({ item, requests, busy, onSubmit }: {
  item: CaseDocument; requests: DocumentRequest[]; busy: boolean; onSubmit: (fields: DecisionFields) => void;
}) {
  const [answer, setAnswer] = useState('');
  const [chosen, setChosen] = useState<string | null>(null);
  const [finding, setFinding] = useState('');
  const own = item.reviews[0]?.requestId;
  const matching = requests.filter(request => request.kind === answer &&
    (['sent', 'returned'].includes(request.status) || request.id === own));
  // The request it was filed for is suggested, but only when the kind is right.
  const requestId = chosen ?? (matching.some(request => request.id === item.requestId) ? item.requestId : '') ?? '';
  const disabled = busy || !item.openedByMe;

  function submit(event: FormEvent) {
    event.preventDefault();
    const rejected = answer === 'rejected';
    onSubmit({ decision: rejected ? 'rejected' : 'verified', kind: rejected ? null : answer,
      requestId: rejected ? null : requestId || null, finding: finding.trim() });
  }

  return <form className="operational-form" onSubmit={submit}>
    {!item.openedByMe && <p className="muted">Open the original before you decide.</p>}
    <label htmlFor={`answer-${item.id}`}>What this document really is</label>
    <select id={`answer-${item.id}`} required value={answer} disabled={disabled}
      onChange={event => { setAnswer(event.target.value); setChosen(null); }}>
      <KindOptions prompt="Select what you saw" />
      <option value="rejected">Not usable (reject it)</option>
    </select>
    {matching.length > 0 && <>
      <label htmlFor={`request-${item.id}`}>Request that it completes</label>
      <select id={`request-${item.id}`} value={requestId} disabled={disabled} onChange={event => setChosen(event.target.value)}>
        <option value="">None</option>
        {matching.map(request => <option key={request.id} value={request.id}>{request.label}, {request.recipient}</option>)}
      </select>
    </>}
    <label htmlFor={`finding-${item.id}`}>What you checked</label>
    <input id={`finding-${item.id}`} required minLength={10} maxLength={500} autoComplete="off" value={finding}
      disabled={disabled} onChange={event => setFinding(event.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={disabled}>Record decision</button></div>
  </form>;
}
