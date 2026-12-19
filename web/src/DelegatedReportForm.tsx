import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest, recoveryAcknowledged, recoveryPath } from './auth';
import type { RecoverySnapshot } from './auth';

const activities = [
  ['contact_attempt', 'Contact attempt — no conversation'],
  ['voicemail', 'Voicemail'],
  ['written_update', 'Written update']
] as const;

type Activity = typeof activities[number][0];
type ReportBody = {
  activity: Activity; occurredAt: string; summary: string;
  nextAction: string; retryAt: string | null;
};
type Prepared = { key: string; body: ReportBody };
type Receipt = {
  reportId: string; caseId: string; proposalId: string; taskId: string;
  status: 'reported_for_primary_review';
};
interface Props {
  caseId: string; proposalId: string; taskId: string;
  startsAt: string; endsAt: string; csrf: string;
  onCancel: () => void; onSaved: () => void;
  onSessionExpired: () => void; onCoverageDenied: () => void;
  onPendingChange: (pending: boolean) => void;
}

export default function DelegatedReportForm(props: Props) {
  const { caseId, proposalId, taskId, startsAt, endsAt, csrf,
    onCancel, onSaved, onSessionExpired, onCoverageDenied, onPendingChange } = props;
  const [activity, setActivity] = useState<Activity>('contact_attempt');
  const [occurred, setOccurred] = useState('');
  const [summary, setSummary] = useState('');
  const [next, setNext] = useState('');
  const [retry, setRetry] = useState('');
  const [pending, setPending] = useState<Prepared | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const sending = useRef(false);
  const retryRequired = activity !== 'written_update';

  useEffect(() => {
    if (!pending) return;
    const acknowledged = (event: Event) => {
      if ((event as CustomEvent<{ key: string }>).detail?.key !== pending.key) return;
      setPending(null);
      onPendingChange(false);
    };
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      event.returnValue = '';
    };
    window.addEventListener(recoveryAcknowledged, acknowledged);
    window.addEventListener('beforeunload', warn);
    return () => {
      window.removeEventListener(recoveryAcknowledged, acknowledged);
      window.removeEventListener('beforeunload', warn);
    };
  }, [pending, onPendingChange]);

  async function send(request: Prepared) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setPending(request);
    onPendingChange(true);
    setError('');
    const path = '/api/workspace/cases/' + encodeURIComponent(caseId)
      + '/temporary-coverage/' + encodeURIComponent(proposalId)
      + '/tasks/' + encodeURIComponent(taskId) + '/report';
    try {
      const receipt = await browserRequest<Receipt>(path, {
        method: 'POST', csrf, write: { key: request.key, version: 'new' },
        body: request.body
      });
      if (receipt?.reportId !== request.key || receipt.caseId !== caseId ||
          receipt.proposalId !== proposalId || receipt.taskId !== taskId ||
          receipt.status !== 'reported_for_primary_review')
        throw new Error('Report receipt could not be confirmed.');
      setPending(null);
      onPendingChange(false);
      onSaved();
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
        return;
      }
      if (failure instanceof ApiError && failure.status === 403) {
        onPendingChange(false);
        onCoverageDenied();
        return;
      }
      // A definite rejection with no retained submission allows correction.
      // An unknown outcome always retains the same key and immutable payload.
      if (failure instanceof ApiError && [400, 409, 415, 428, 429].includes(failure.status)) {
        try {
          const status = await browserRequest<RecoverySnapshot>(recoveryPath);
          if (status?.pending === null) {
            setPending(null);
            onPendingChange(false);
            setError('The report was rejected. Review the entries and current coverage.');
            return;
          }
        } catch { /* Keep the original request locked until recovery is established. */ }
      }
      setError('The report outcome is not confirmed. Retry the identical submission or use submission recovery; do not create a replacement.');
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || sending.current) return;
    const at = new Date(occurred).getTime();
    const retryTime = retry ? new Date(retry).getTime() : null;
    if (!Number.isFinite(at) || at < Date.parse(startsAt) ||
        at >= Date.parse(endsAt) || at > Date.now() || Date.now() >= Date.parse(endsAt)) {
      setError('Enter an actual activity time within the current coverage period.');
      return;
    }
    if (!summary.trim() || !next.trim() || (retryRequired && retryTime === null) ||
        (retryTime !== null && (!Number.isFinite(retryTime) || retryTime <= at))) {
      setError('Enter the activity, next action and, when required, a retry time after the activity.');
      return;
    }
    void send({
      key: crypto.randomUUID().replaceAll('-', ''),
      body: { activity, occurredAt: new Date(at).toISOString(), summary: summary.trim(),
        nextAction: next.trim(), retryAt: retryTime === null ? null : new Date(retryTime).toISOString() }
    });
  }

  return <form className="operational-form" onSubmit={submit}>
    <fieldset disabled={busy || pending !== null}>
      <legend>Delegated activity report</legend>
      <p className="muted">Record only the work you actually performed. The report goes to the primary coordinator for review; it does not change the task owner or deadline, document consent, or close the task.</p>
      <label htmlFor="delegated-activity">Activity</label>
      <select id="delegated-activity" value={activity}
        onChange={event => setActivity(event.target.value as Activity)}>
        {activities.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <label htmlFor="delegated-occurred">Activity date and time (local)</label>
      <input id="delegated-occurred" type="datetime-local" step="1" required
        value={occurred} onChange={event => setOccurred(event.target.value)} />
      <label htmlFor="delegated-summary">Activity summary</label>
      <textarea id="delegated-summary" rows={3} required maxLength={4000}
        value={summary} onChange={event => setSummary(event.target.value)} />
      <label htmlFor="delegated-next">Next action</label>
      <textarea id="delegated-next" rows={2} required maxLength={1000}
        value={next} onChange={event => setNext(event.target.value)} />
      <label htmlFor="delegated-retry">Retry date and time (local){retryRequired ? ' — required' : ' — optional'}</label>
      <input id="delegated-retry" type="datetime-local" step="1" required={retryRequired}
        value={retry} onChange={event => setRetry(event.target.value)} />
      <div className="action-row">
        <button className="primary-button" type="submit">Submit delegated report</button>
        <button className="secondary-button" type="button" onClick={onCancel}>Cancel report</button>
      </div>
    </fieldset>
    {error && <p className="error-message" role="alert">{error}</p>}
    {pending && <button className="secondary-button" type="button" disabled={busy}
      onClick={() => void send(pending)}>Retry identical report</button>}
    {busy && <p role="status">Submitting report...</p>}
  </form>;
}
