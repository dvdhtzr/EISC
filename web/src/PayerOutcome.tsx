import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';
import type { BillingDetail } from './billing';
import { needsReasons, outcomeLabels, responsibleLabels } from './payerOutcomes';
import type { OutcomeKind, ReasonCode, Responsible } from './payerOutcomes';
import { rejectionReason } from './rejections';
import { DateField, Submit } from './TransitionForms';
import { Panel } from './WorkspaceComponents';

const newId = () => crypto.randomUUID().replaceAll('-', '');
const decisions: OutcomeKind[] = ['rejected', 'accepted', 'denied', 'partly_paid', 'paid'];

interface ReasonRow extends ReasonCode { key: string }
const newRow = (): ReasonRow => ({ key: newId(), code: '', text: '' });

// The payer's decisions on the line. The biller records a new one for the latest received delivery, or the
// correction of a rejection or denial, which allows a new delivery.
export default function PayerOutcome({ data, csrf, onSaved, onSessionExpired }: {
  data: BillingDetail; csrf: string; onSaved: () => void; onSessionExpired: () => void;
}) {
  const view = data.outcomes;
  const correcting = view.resend === 'blocked';
  const last = view.outcomes.at(-1);
  const [outcome, setOutcome] = useState<OutcomeKind | ''>('');
  const [decidedOn, setDecidedOn] = useState('');
  const [reference, setReference] = useState('');
  const [reasons, setReasons] = useState<ReasonRow[]>(() => [newRow()]);
  const [responsible, setResponsible] = useState<Responsible | ''>('');
  const [missing, setMissing] = useState('');
  const [correction, setCorrection] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [saved, setSaved] = useState('');
  // Kept until the server answers, so that a retry repeats the same record.
  const retained = useRef<{ content: string; id: string } | null>(null);
  const kind: OutcomeKind | '' = correcting ? 'corrected' : outcome;
  const coded = needsReasons(kind);
  const open = view.received && view.latest !== 'corrected' && data.line.submissionId;

  if (view.outcomes.length === 0 && !open) return null;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy || !kind) return;
    const content = {
      lineId: data.line.lineId, attemptId: view.attemptId, outcome: kind, decidedOn, reference: reference.trim(),
      // The payer's codes and wording are kept as entered.
      reasons: coded ? reasons.filter(r => r.code.trim() || r.text.trim()).map(({ code, text }) => ({ code, text })) : [],
      responsible: coded ? responsible : null, missing: coded ? missing.trim() : null,
      corrects: correcting ? last!.id : null, correction: correcting ? correction.trim() : null,
      note: note.trim() || null
    };
    const text = JSON.stringify(content);
    if (retained.current?.content !== text) retained.current = { content: text, id: newId() };
    setBusy(true);
    setError('');
    setSaved('');
    try {
      await browserRequest('/api/workspace/billing/payer-outcomes', {
        method: 'POST', csrf, body: { id: retained.current.id, ...content } });
      retained.current = null;
      setSaved(`${outcomeLabels[kind]} was recorded.`);
      setOutcome(''); setReference(''); setReasons([newRow()]); setResponsible('');
      setMissing(''); setCorrection(''); setNote('');
      onSaved();
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Only the biller of this case records the payer\'s decisions.'
          : status === 400 ? 'The decision was not accepted. Check the date and the reason codes.'
          : `The outcome is uncertain. Choose ${correcting ? 'Record the correction' : 'Record the decision'} again. It is saved only once.`));
    } finally {
      setBusy(false);
    }
  }

  const setReason = (key: string, part: Partial<ReasonCode>) =>
    setReasons(list => list.map(r => r.key === key ? { ...r, ...part } : r));

  return <Panel title="Payer decisions">
    {view.outcomes.length === 0 ? <p>No decision of the payer is recorded.</p>
      : <ul>{view.outcomes.map(o => <li key={o.id}>
        <strong>{outcomeLabels[o.outcome]}</strong> on {o.decidedOn} for delivery {o.attemptId} ({o.reference},{' '}
        {o.recordedBy}).
        {o.reasons.map(r => <span key={r.code + r.text}> {r.code}: {r.text}.</span>)}
        {o.responsible && <> {responsibleLabels[o.responsible]} must supply: {o.missing}.</>}
        {o.correction && <> {o.correction}.</>}
      </li>)}</ul>}
    {view.resend === 'blocked' && <p>The claim is not delivered again until the correction is recorded.</p>}
    {view.resend === 'corrected' && <p>The correction is recorded. The claim can be delivered again.</p>}
    {view.routeReview && <p>A supervisor moved this day to municipal escrow after the denial ({view.routeReview.reference},{' '}
      {view.routeReview.reviewerId}).</p>}
    {view.routeReviewable && <p className="muted">A supervisor can review the route of this Medicaid denial.</p>}
    {saved && <p role="status">{saved}</p>}
    {error && <div className="error-message" role="alert">{error}</div>}
    {open && <form className="contact-form" aria-label={correcting ? 'Record the correction' : 'Record the payer\'s decision'}
      onSubmit={e => void submit(e)}>
      {!correcting && <>
        <label htmlFor="outcome-kind">Decision on delivery {view.attemptId}</label>
        <select id="outcome-kind" required value={outcome} disabled={busy}
          onChange={e => setOutcome(e.target.value as OutcomeKind)}>
          <option value="">Select the decision</option>
          {decisions.map(d => <option key={d} value={d}>{outcomeLabels[d]}</option>)}
        </select></>}
      {correcting && <>
        <label htmlFor="outcome-correction">What was corrected</label>
        <input id="outcome-correction" required maxLength={500} value={correction} disabled={busy}
          onChange={e => setCorrection(e.target.value)} /></>}
      <DateField id="outcome-date" label={correcting ? 'Corrected on' : 'Decided on'} value={decidedOn}
        set={setDecidedOn} busy={busy} min={correcting ? last!.decidedOn : data.line.serviceDate} max={data.filing.today} />
      <label htmlFor="outcome-reference">{correcting ? 'Reference of the correction' : 'Reference of the payer\'s notice'}</label>
      <input id="outcome-reference" required maxLength={200} value={reference} disabled={busy}
        onChange={e => setReference(e.target.value)} />
      {coded && <fieldset>
        <legend>The payer's reason codes, exactly as received</legend>
        {reasons.map((r, i) => <div key={r.key} className="form-columns">
          <label>Code {i + 1}
            <input required={i === 0} maxLength={40} value={r.code} disabled={busy}
              onChange={e => setReason(r.key, { code: e.target.value })} /></label>
          <label>Wording {i + 1}
            <input required={i === 0} maxLength={1000} value={r.text} disabled={busy}
              onChange={e => setReason(r.key, { text: e.target.value })} /></label>
        </div>)}
        {reasons.length < 20 && <button type="button" className="link-button" disabled={busy}
          onClick={() => setReasons(list => [...list, newRow()])}>Add a reason code</button>}
      </fieldset>}
      {coded && <>
        <label htmlFor="outcome-responsible">Who must supply what is missing</label>
        <select id="outcome-responsible" required value={responsible} disabled={busy}
          onChange={e => setResponsible(e.target.value as Responsible)}>
          <option value="">Select who</option>
          {Object.entries(responsibleLabels).map(([value, text]) => <option key={value} value={value}>{text}</option>)}
        </select>
        <label htmlFor="outcome-missing">What is missing</label>
        <input id="outcome-missing" required maxLength={500} value={missing} disabled={busy}
          onChange={e => setMissing(e.target.value)} /></>}
      <label htmlFor="outcome-note">Note (optional)</label>
      <input id="outcome-note" maxLength={1000} value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
      <Submit label={busy ? 'Saving...' : correcting ? 'Record the correction' : 'Record the decision'} busy={busy} />
    </form>}
  </Panel>;
}
