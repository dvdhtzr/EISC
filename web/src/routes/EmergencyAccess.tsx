import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';

type Context = {
  session: Session;
  onSessionExpired: () => void;
};

type Grant = {
  id: string;
  agencyId: string;
  caseId: string;
  recipientId: string;
  issuedBy: string;
  justification: string;
  scope: string;
  createdAt: string;
  expiresAt: string;
  durationMinutes: number;
  disposition: string | null;
  dispositionAt: string | null;
  dispositionBy: string | null;
  state: string;
};

type GrantRequest = {
  id: string;
  caseId: string;
  recipientId: string;
  justification: string;
  durationMinutes: number;
};

type Deadline = {
  id: string;
  serviceId: string | null;
  kind: string;
  dueAt: string;
  status: string;
};

type EmergencySummary = {
  grantId: string;
  caseId: string;
  referralDate: string;
  status: string;
  expiresAt: string;
  knownAt: string;
  deadlines: Deadline[];
};

const root = '/api/workspace/emergency';
const referencePattern = '[A-Za-z0-9][A-Za-z0-9._\\-]{0,79}';

function formatDate(value: string) {
  const date = new Date(value);
  if (!Number.isFinite(date.getTime())) return 'Unavailable';
  return new Intl.DateTimeFormat('en-US', {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone: 'America/New_York'
  }).format(date) + ' ET';
}

function label(value: string) {
  return value.replaceAll('_', ' ');
}

function failureMessage(error: unknown) {
  if (error instanceof ApiError) {
    if (error.status === 403) return 'Emergency access denied.';
    if (error.status === 400) return 'The request is invalid.';
    if (error.status === 409) return 'The request conflicts with an existing record.';
  }
  return 'The local service could not confirm the request.';
}

function matchesRequest(grant: Grant, request: GrantRequest) {
  return grant.id === request.id &&
    grant.caseId === request.caseId &&
    grant.recipientId === request.recipientId &&
    grant.justification === request.justification &&
    grant.durationMinutes === request.durationMinutes;
}

export default function EmergencyAccess({
  administration = false
}: { administration?: boolean }) {
  const context = useOutletContext<Context>();
  const role = administration ? 'admin' : 'coordinator';

  if (!context.session.roles.includes(role)) {
    return <section>
      <Link to="/queue">Back to work queue</Link>
      <h1>Emergency access</h1>
      <p role="alert" className="error-message">
        This workspace is not authorized for your account.
      </p>
    </section>;
  }

  return <EmergencyWorkspace
    key={`${context.session.agencyId}:${context.session.actorId}:${role}`}
    context={context} administration={administration} />;
}

function EmergencyWorkspace({
  context, administration
}: { context: Context; administration: boolean }) {
  const { session, onSessionExpired } = context;
  const [grants, setGrants] = useState<Grant[] | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [caseId, setCaseId] = useState('');
  const [recipientId, setRecipientId] = useState('');
  const [justification, setJustification] = useState('');
  const [duration, setDuration] = useState(15);
  const [pending, setPending] = useState<GrantRequest | null>(null);
  const [summary, setSummary] = useState<EmergencySummary | null>(null);
  const [confirmRevoke, setConfirmRevoke] = useState<string | null>(null);

  const active = useRef(false);
  const listRequest = useRef<AbortController | null>(null);
  const actionRequest = useRef<AbortController | null>(null);
  const summaryRequest = useRef<AbortController | null>(null);
  const expiryTimer = useRef<number | undefined>(undefined);
  const mounted = useRef(false);

  const clearSummary = useCallback(() => {
    summaryRequest.current?.abort();
    summaryRequest.current = null;
    window.clearTimeout(expiryTimer.current);
    expiryTimer.current = undefined;
    setSummary(null);
  }, []);

  const refresh = useCallback(async () => {
    listRequest.current?.abort();
    const controller = new AbortController();
    listRequest.current = controller;

    setGrants(null);
    setError('');

    try {
      const path = administration
        ? `${root}/admin/grants` : `${root}/grants`;

      const result = await browserRequest<Grant[]>(path, {
        signal: controller.signal
      });

      if (controller.signal.aborted) return;

      if (!Array.isArray(result) || result.some(grant =>
        grant.agencyId !== session.agencyId ||
        grant.scope !== 'coordination_summary' ||
        (!administration && grant.recipientId !== session.actorId)
      )) {
        throw new Error('Unexpected grant response.');
      }

      setGrants(result);
    } catch (failure) {
      if (controller.signal.aborted) return;
      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
      } else {
        setError(failureMessage(failure));
      }
    }
  }, [administration, session.agencyId, session.actorId,
    onSessionExpired]);

  useEffect(() => {
    mounted.current = true;
    void refresh();

    function hideSummary() {
      clearSummary();
    }

    window.addEventListener('blur', hideSummary);
    document.addEventListener('visibilitychange', hideSummary);

    return () => {
      mounted.current = false;
      listRequest.current?.abort();
      actionRequest.current?.abort();
      summaryRequest.current?.abort();
      window.clearTimeout(expiryTimer.current);
      window.removeEventListener('blur', hideSummary);
      document.removeEventListener('visibilitychange', hideSummary);
    };
  }, [refresh, clearSummary]);

  function resetForm() {
    setPending(null);
    setCaseId('');
    setRecipientId('');
    setJustification('');
    setDuration(15);
  }

  async function issue(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (active.current || !administration) return;

    const request = pending ?? {
      id: crypto.randomUUID().replaceAll('-', ''),
      caseId: caseId.trim(),
      recipientId: recipientId.trim(),
      justification: justification.trim(),
      durationMinutes: duration
    };

    if (request.recipientId === session.actorId) {
      setError('You cannot issue an emergency grant to yourself.');
      return;
    }

    if (request.justification.length < 12 ||
        request.justification.length > 500 ||
        /[\u0000-\u001f\u007f]/.test(request.justification)) {
      setError('Provide a justification between 12 and 500 characters.');
      return;
    }

    const controller = new AbortController();
    actionRequest.current = controller;
    active.current = true;
    setBusy(true);
    setPending(request);
    setError('');
    setNotice('');

    try {
      const result = await browserRequest<Grant>(
        `${root}/admin/grants`, {
          method: 'POST',
          csrf: session.csrfToken,
          body: request,
          signal: controller.signal
        });

      if (controller.signal.aborted) return;

      if (!matchesRequest(result, request) ||
          result.agencyId !== session.agencyId ||
          result.issuedBy !== session.actorId) {
        throw new Error('Grant response could not be verified.');
      }

      resetForm();
      setNotice('The emergency grant was recorded.');
      await refresh();
    } catch (failure) {
      if (controller.signal.aborted) return;

      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
      } else {
        const message = failureMessage(failure);

        // An unambiguous first validation rejection is editable.
        // Uncertain requests keep their original identifier.
        if (!pending && failure instanceof ApiError &&
            failure.status === 400) {
          setPending(null);
          setError(message);
        } else {
          await refresh();
          setError(`${message} Review the grant list or retry the identical request.`);
        }
      }
    } finally {
      active.current = false;
      if (mounted.current) setBusy(false);
    }
  }

  async function revoke(id: string) {
    if (active.current || !administration || pending) return;

    const controller = new AbortController();
    actionRequest.current = controller;
    active.current = true;
    setBusy(true);
    setError('');
    setNotice('');

    try {
      const result = await browserRequest<Grant>(
        `${root}/admin/grants/${encodeURIComponent(id)}/revoke`, {
          method: 'POST',
          csrf: session.csrfToken,
          signal: controller.signal
        });

      if (controller.signal.aborted) return;

      if (result.id !== id ||
          result.agencyId !== session.agencyId ||
          !result.disposition) {
        throw new Error('Revocation was not confirmed.');
      }

      setConfirmRevoke(null);
      setNotice(`Grant is no longer active: ${label(result.disposition)}.`);
      await refresh();
    } catch (failure) {
      if (controller.signal.aborted) return;
      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
      } else {
        await refresh();
        setError('Revocation could not be confirmed. Review the recorded state and retry if necessary.');
      }
    } finally {
      active.current = false;
      if (mounted.current) setBusy(false);
    }
  }

  async function read(grant: Grant) {
    if (administration) return;

    clearSummary();
    setError('');
    setNotice('');

    const controller = new AbortController();
    summaryRequest.current = controller;
    const started = performance.now();

    try {
      const value = await browserRequest<EmergencySummary>(
        `${root}/grants/${encodeURIComponent(grant.id)}`, {
          signal: controller.signal
        });

      if (controller.signal.aborted) return;

      const remaining = Date.parse(value.expiresAt) -
        Date.parse(value.knownAt) - (performance.now() - started);

      if (value.grantId !== grant.id ||
          value.caseId !== grant.caseId ||
          !Array.isArray(value.deadlines) ||
          !Number.isFinite(remaining) ||
          remaining <= 0 ||
          document.visibilityState !== 'visible' ||
          !document.hasFocus()) {
        throw new Error('Summary is unavailable or expired.');
      }

      setSummary(value);

      // A displayed snapshot is short-lived and never
      // silently renewed. Each fresh read is server-audited.
      expiryTimer.current = window.setTimeout(
        clearSummary, Math.min(15000, remaining)
      );
    } catch (failure) {
      if (controller.signal.aborted) return;
      clearSummary();

      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
      } else {
        await refresh();
        setError(failureMessage(failure));
      }
    }
  }

  const recovered = pending && grants?.find(
    grant => matchesRequest(grant, pending)
      && grant.issuedBy === session.actorId
  );

  return <section>
    <Link to="/queue">Back to work queue</Link>

    <h1>{administration
      ? 'Emergency grants' : 'Emergency access'}</h1>

    <p className="emergency-warning">
      Restricted read-only coordination summary.
      Emergency grants do not authorize clinical changes,
      documents, billing, disclosure or AI processing.
    </p>

    {error && <p role="alert" className="error-message">{error}</p>}
    {notice && <p role="status">{notice}</p>}

    {administration && <form
      className="operational-form"
      onSubmit={issue}>
      <fieldset disabled={busy}>
        <legend>Issue a time-limited grant</legend>

        <label htmlFor="emergency-case">Case reference</label>
        <input id="emergency-case"
          required maxLength={80}
          pattern={referencePattern}
          value={caseId} readOnly={!!pending}
          onChange={e => setCaseId(e.target.value)} />

        <label htmlFor="emergency-recipient">Recipient account ID</label>
        <input id="emergency-recipient"
          required maxLength={80}
          pattern={referencePattern}
          value={recipientId} readOnly={!!pending}
          onChange={e => setRecipientId(e.target.value)} />

        <label htmlFor="emergency-justification">Justification</label>
        <textarea id="emergency-justification"
          rows={3} required minLength={12} maxLength={500}
          value={justification} readOnly={!!pending}
          onChange={e => setJustification(e.target.value)} />

        <p className="muted">Record the operational reason.
          Do not enter diagnoses, clinical narratives or secrets.</p>

        <label htmlFor="emergency-duration">Duration in minutes</label>
        <input id="emergency-duration" type="number"
          required min={1} max={60} step={1}
          value={duration} readOnly={!!pending}
          onChange={e => setDuration(Number(e.target.value))} />

        <p className="muted">Scope: coordination summary.
          Access expires automatically after the stated duration.</p>

        {pending && <p role="status">
          Request retained in this workspace.
          If interrupted, review the recorded grant list
          before creating another grant.
        </p>}

        {recovered ? <button type="button"
          className="primary-button"
          onClick={() => {
            resetForm();
            setError('');
            setNotice('The recorded grant was confirmed.');
          }}>
          Acknowledge recorded grant
        </button> : <button type="submit" className="primary-button">
          {busy ? 'Checking request...' : pending
            ? 'Retry identical grant request'
            : 'Issue emergency grant'}
        </button>}
      </fieldset>
    </form>}

    <div className="action-row">
      <h2>{administration
        ? 'Grant history' : 'Your active emergency grants'}</h2>
      <button type="button" className="secondary-button"
        disabled={busy}
        onClick={() => { clearSummary(); void refresh(); }}>
        Refresh grants
      </button>
    </div>

    {!grants && !error && <p role="status">Loading emergency grants...</p>}
    {grants?.length === 0 && <p>No emergency grants found.</p>}

    <div className="evaluation-grid">
      {grants?.map(grant => <article
        className="evaluation-panel emergency-grant"
        key={grant.id}>

        <h3>Case {grant.caseId}</h3>
        <p>State: <strong>{label(grant.state)}</strong></p>
        <p>Scope: Coordination summary</p>
        {administration && <p>Recipient: {grant.recipientId}</p>}
        <p>Issued by: {grant.issuedBy}</p>
        <p>Issued: {formatDate(grant.createdAt)}</p>
        <p>Expires: {formatDate(grant.expiresAt)}</p>
        {administration && <p>Justification: {grant.justification}</p>}

        {grant.dispositionAt && <p>
          Disposition recorded: {formatDate(grant.dispositionAt)}
          {grant.dispositionBy && ` by ${grant.dispositionBy}`}
        </p>}

        {grant.disposition === null && (
          administration ? (
            confirmRevoke === grant.id ? <div>
              <p>Revoke this grant immediately?</p>
              <div className="action-row">
                <button className="primary-button"
                  disabled={busy || !!pending}
                  onClick={() => void revoke(grant.id)}>
                  Confirm revocation
                </button>
                <button className="secondary-button"
                  disabled={busy}
                  onClick={() => setConfirmRevoke(null)}>
                  Cancel
                </button>
              </div>
            </div> : <button className="secondary-button"
              disabled={busy || !!pending}
              onClick={() => setConfirmRevoke(grant.id)}>
              Revoke grant
            </button>
          ) : <button className="primary-button"
            onClick={() => void read(grant)}>
            Open restricted summary
          </button>
        )}
      </article>)}
    </div>

    {!administration && summary && <article
      className="evaluation-panel emergency-summary">
      <h2>Restricted coordination summary</h2>
      <p className="emergency-warning">
        Read-only emergency access. Every read is audited.
        This snapshot automatically clears after 15 seconds or
        when you leave this window.
      </p>
      <p>Case: {summary.caseId}</p>
      <p>Status: {summary.status}</p>
      <p>Referral date: {summary.referralDate}</p>
      <p>Verified at: {formatDate(summary.knownAt)}</p>
      <p>Grant expires: {formatDate(summary.expiresAt)}</p>

      <h3>Outstanding coordination deadlines</h3>
      {summary.deadlines.length === 0 &&
        <p>No matching outstanding deadlines.</p>}

      {summary.deadlines.map(task => <div
        className="evaluation-record" key={task.id}>
        <strong>{label(task.kind)}</strong>
        <p>{task.serviceId ?? 'Case-level task'}</p>
        <p>Due: {formatDate(task.dueAt)}</p>
        <p>Status: {label(task.status)}</p>
      </div>)}

      <button className="secondary-button"
        onClick={clearSummary}>Close summary</button>
    </article>}
  </section>;
}
