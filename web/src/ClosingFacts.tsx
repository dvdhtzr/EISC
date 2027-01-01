import { useCallback, useEffect, useState } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import { useCaseSaves } from './caseSaves';
import { closingFactKinds, closingReasons } from './transition';
import type { ClosingFact, ClosingFactKind, ClosingReason, Transition } from './transition';
import { DateField, Submit } from './TransitionForms';

export interface FactContent {
  kind: ClosingFactKind; occurredOn: string; source: string; reason: ClosingReason | null; requestedOn: string | null;
  reference: string | null; note: string | null;
}

const sourceLabels: Record<ClosingFactKind, string> = {
  reason: 'Who gave the reason',
  form_signed: 'Signed by',
  form_sent: 'How it was sent',
  official_exit: 'Where the exit is shown'
};

function factText(fact: ClosingFact): string {
  const detail = fact.kind === 'reason' && fact.reason ? ` ${closingReasons[fact.reason]}, exit requested for ${fact.requestedOn}.`
    : fact.reference ? ` Reference ${fact.reference}.` : '';
  return `${fact.occurredOn}: ${closingFactKinds[fact.kind]}.${detail} ${fact.source}.${fact.note ? ` ${fact.note}` : ''}`;
}

function FactForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (content: FactContent) => void;
}) {
  const [kind, setKind] = useState<ClosingFactKind | ''>('');
  const [on, setOn] = useState('');
  const [source, setSource] = useState('');
  const [reason, setReason] = useState<ClosingReason | ''>('');
  const [requested, setRequested] = useState('');
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  const referenced = kind === 'form_sent' || kind === 'official_exit';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!kind) return;
    onSubmit({
      kind, occurredOn: on, source: source.trim(),
      reason: kind === 'reason' && reason ? reason : null,
      requestedOn: kind === 'reason' ? requested : null,
      reference: referenced ? reference.trim() : null,
      note: note.trim() || null
    });
  }}>
    <label htmlFor="fact-kind">What happened</label>
    <select id="fact-kind" required value={kind} disabled={busy} onChange={e => setKind(e.target.value as ClosingFactKind)}>
      <option value="">Choose</option>
      {Object.entries(closingFactKinds).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <DateField id="fact-on" label="On" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    {kind === 'reason' && <>
      <label htmlFor="fact-reason">Reason</label>
      <select id="fact-reason" required value={reason} disabled={busy} onChange={e => setReason(e.target.value as ClosingReason)}>
        <option value="">Choose</option>
        {Object.entries(closingReasons).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor="fact-requested">Exit requested for</label>
      <input id="fact-requested" type="date" required min={earliest} value={requested} disabled={busy} onChange={e => setRequested(e.target.value)} />
    </>}
    {kind && <>
      <label htmlFor="fact-source">{sourceLabels[kind]}</label>
      <input id="fact-source" required minLength={2} maxLength={200} autoComplete="off" value={source} disabled={busy}
        onChange={e => setSource(e.target.value)} />
    </>}
    {referenced && <>
      <label htmlFor="fact-reference">{kind === 'official_exit' ? 'State record reference' : 'Transmission reference'}</label>
      <input id="fact-reference" required minLength={2} maxLength={200} autoComplete="off" value={reference} disabled={busy}
        onChange={e => setReference(e.target.value)} />
    </>}
    <label htmlFor="fact-note">Note (optional)</label>
    <input id="fact-note" minLength={3} maxLength={500} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record the closing fact" busy={busy} />
  </form>;
}

// The closing reason, the closure form and the official exit, on the closing page. They are saved with the
// transition records, and the closing steps are reloaded after each save.
export function ClosingFacts({ caseId, session, onSessionExpired, onSaved }: {
  caseId: string; session: Session; onSessionExpired: () => void; onSaved: () => void;
}) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/transition`;
  const [data, setData] = useState<Transition | null>(null);
  const [open, setOpen] = useState(false);
  const [failed, setFailed] = useState(false);
  const { busy, error, notice, save } = useCaseSaves<Transition>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(false);
    onSaved();
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<Transition>(root));
      setFailed(false);
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setFailed(true);
    }
  }, [root, onSessionExpired]);

  useEffect(() => { void load(); }, [load]);

  if (failed) return <p role="alert">The closing facts could not be loaded. <button type="button" className="secondary-button"
    onClick={() => void load()}>Try the closing facts again</button></p>;
  if (!data) return <p>Loading the closing facts...</p>;
  const { closing } = data;
  return <div data-closing-facts>
    <h3>Closing facts</h3>
    <ul>
      <li>{closing.reason ? `Reason: ${closingReasons[closing.reason]}, exit requested for ${closing.requestedOn}.` : 'No closing reason recorded.'}</li>
      <li>{closing.officialExit ? `Official exit on ${closing.officialExit.on}, state record ${closing.officialExit.reference}.`
        : 'No official exit recorded. Signing and sending the closure form set no exit date.'}</li>
      {closing.foundIneligible && <li>The team found the child not eligible, so the reason is ineligibility and no signature is asked for.</li>}
      {closing.eiEndsOn && <li>{closing.continues ? `EI continues past age three, to ${closing.eiEndsOn}.` : `EI ends on ${closing.eiEndsOn}, the day before the third birthday.`}</li>}
    </ul>
    {closing.facts.length > 0 && <ol>{closing.facts.map(fact => <li key={fact.id} data-closing-fact={fact.kind}>{factText(fact)}</li>)}</ol>}
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {data.records && <div className="action-row"><button type="button" className="secondary-button" aria-expanded={open} disabled={busy}
      onClick={() => setOpen(!open)}>Record a closing fact</button></div>}
    {data.records && open && <FactForm earliest={data.referralDate} today={data.today} busy={busy}
      onSubmit={content => save('/closing', content, id => ({ id, ...content }), 'The closing fact was recorded.')} />}
  </div>;
}
