import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';
import type { BillingDetail } from './billing';
import { rejectionReason } from './rejections';
import { DateField, Submit } from './TransitionForms';
import { Panel } from './WorkspaceComponents';

const newId = () => crypto.randomUUID().replaceAll('-', '');

// The biller records relief from a passed filing limit: what documents the reason, the notice to the fiscal
// agent and its written acknowledgment.
export default function FilingRelief({ data, csrf, onSaved, onSessionExpired }: {
  data: BillingDetail; csrf: string; onSaved: () => void; onSessionExpired: () => void;
}) {
  const [documentation, setDocumentation] = useState('');
  const [noticeSentOn, setNoticeSentOn] = useState('');
  const [acknowledgedOn, setAcknowledgedOn] = useState('');
  const [acknowledgment, setAcknowledgment] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // Kept until the server answers, so that a retry repeats the same record.
  const retained = useRef<{ content: string; id: string } | null>(null);
  const { filing, line } = data;

  if (!filing.holds.includes('filing_limit_passed')) return null;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    const content = { lineId: line.lineId, documentation: documentation.trim(), noticeSentOn, acknowledgedOn,
      acknowledgment: acknowledgment.trim(), note: note.trim() || null };
    const text = JSON.stringify(content);
    if (retained.current?.content !== text) retained.current = { content: text, id: newId() };
    setBusy(true);
    setError('');
    try {
      await browserRequest('/api/workspace/billing/filing-relief', {
        method: 'POST', csrf, body: { id: retained.current.id, ...content } });
      retained.current = null;
      onSaved();
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Only the biller of this case records relief.'
          : status === 400 ? 'The relief was not accepted. Check the dates: the acknowledgment follows the notice.'
          : 'The outcome is uncertain. Choose Record relief again. It is saved only once.'));
    } finally {
      setBusy(false);
    }
  }

  return <Panel title="Relief from the filing limit">
    <p className="muted">Record relief only after the fiscal agent acknowledged it in writing. The new limit is{' '}
      {filing.reliefDays} days after the acknowledgment. The original limit stays on the line.</p>
    {error && <div className="error-message" role="alert">{error}</div>}
    <form className="contact-form" aria-label="Relief from the filing limit" onSubmit={e => void submit(e)}>
      <label htmlFor="relief-documentation">Documentation of the reason for filing late</label>
      <input id="relief-documentation" required maxLength={500} value={documentation} disabled={busy}
        onChange={e => setDocumentation(e.target.value)} />
      <DateField id="relief-notice" label="Notice sent to the fiscal agent on" value={noticeSentOn}
        set={setNoticeSentOn} busy={busy} min={line.serviceDate} max={filing.today} />
      <DateField id="relief-acknowledged" label="Written acknowledgment received on" value={acknowledgedOn}
        set={setAcknowledgedOn} busy={busy} min={noticeSentOn || line.serviceDate} max={filing.today} />
      <label htmlFor="relief-acknowledgment">Reference of the written acknowledgment</label>
      <input id="relief-acknowledgment" required maxLength={200} value={acknowledgment} disabled={busy}
        onChange={e => setAcknowledgment(e.target.value)} />
      <label htmlFor="relief-note">Note (optional)</label>
      <input id="relief-note" maxLength={1000} value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
      <Submit label={busy ? 'Saving...' : 'Record relief'} busy={busy} />
    </form>
  </Panel>;
}
