import { useCallback, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { ApiError, browserRequest, demoSetupMessage, recoveryPath,
  recoveryChanged, recoveryAcknowledged, isDelegatedReportPath, isDelegatedHandoffPath, isDelegatedFollowupPath, rejectionCode } from './auth';
import type { Session, RecoveryEntry, RecoverySnapshot } from './auth';
import { rejectionReason } from './rejections';

function operationLabel(path: string) {
  if (isDelegatedReportPath(path)) return 'Delegated activity report';
  if (isDelegatedHandoffPath(path)) return 'Primary delegated report handoff';
  if (isDelegatedFollowupPath(path)) return 'Primary follow-up evidence';
  if (path.endsWith('/supervision/coverage')) return 'Temporary coverage';
  if (path.endsWith('/supervision/reassignment')) return 'Permanent reassignment';
  if (/\/supervision\/coverage\/[^/]+\/end$/.test(path)) return 'End of temporary coverage';
  if (path.endsWith('/first-visit-task')) return 'First-visit task';
  if (path.endsWith('/closing/plan')) return 'Transition plan';
  if (path.endsWith('/closing/notification')) return 'School district notification';
  if (path.endsWith('/closing/closure')) return 'Case closure';
  if (path.endsWith('/evaluation/complete'))
    return 'Evaluation follow-up completion';
  if (path.endsWith('/evaluation/claim'))
    return 'Evaluation follow-up responsibility';
  if (path.endsWith('/health-followup')) return 'Health-evidence follow-up';
  if (path.endsWith('/staffing/preferences')) return 'Family staffing preferences';
  if (path.endsWith('/staffing/report')) return 'Reported staffing activity';
  if (path.endsWith('/staffing/delivery')) return 'Reported service delivery activity';
  if (path.endsWith('/staffing/timing')) return 'Reported service-start timing';
  if (path.endsWith('/staffing/outreach')) return 'Reported generic capacity outreach';
  if (path.endsWith('/staffing/monitoring'))
    return 'Monthly family monitoring report';
  if (path.endsWith('/contacts')) return 'Contact documentation';
  if (path.endsWith('/completion-evidence')) return 'Task completion evidence';
  if (/\/billing\/lines\/[^/]+\/close$/.test(path)) return 'Closed billing review';
  if (path.endsWith('/close')) return 'Task closure';
  if (path.endsWith('/correct')) return 'Financial correction';
  if (path.endsWith('/billing-review/decisions')) return 'Billing decision';
  if (/\/billing\/cases\/.+\/days\/[^/]+$/.test(path)) return 'Billing day calculation';
  if (/\/billing\/lines\/[^/]+\/submit$/.test(path)) return 'Submission record';
  if (path.endsWith('/post_payment')) return 'Payment record';
  if (/\/billing\/lines\/[^/]+\/transfer$/.test(path)) return 'Claim delivery record';
  if (/\/billing\/lines\/[^/]+\/reverse$/.test(path)) return 'Payment reversal';
  if (/\/billing\/lines\/[^/]+\/reconcile$/.test(path)) return 'Reconciliation';
  return 'Billing review';
}

interface Props {
  session: Session;
  onSessionExpired: () => void;
  children: ReactNode;
}

export default function RecoveryBoundary(props: Props) {
  if (!props.session.roles.some(role =>
    role === 'coordinator' || role === 'biller' || role === 'evaluator' || role === 'supervisor')) {
    return <>{props.children}</>;
  }

  return <RecoveryPanel
    key={`${props.session.agencyId}:${props.session.actorId}`}
    {...props} />;
}

function RecoveryPanel({ session, onSessionExpired, children }: Props) {
  const [entry, setEntry] =
    useState<RecoveryEntry | null | undefined>(undefined);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [epoch, setEpoch] = useState(0);

  const latest = useRef(0);
  const active = useRef(false);
  const previous =
    useRef<RecoveryEntry | null | undefined>(undefined);

  const refresh = useCallback(async () => {
    const sequence = ++latest.current;

    try {
      const snapshot =
        await browserRequest<RecoverySnapshot>(recoveryPath);

      if (sequence !== latest.current) return;

      if (!snapshot || !('pending' in snapshot)) {
        throw new Error('Invalid recovery status.');
      }

      const next = snapshot.pending;

      if (next !== null &&
          (!next.requestKey || !next.path || !next.expectedVersion ||
           !['prepared','attempted','confirmed','rejected'].includes(next.state))) {
        throw new Error('Invalid recovery entry.');
      }

      if (previous.current && next === null) {
        const old = previous.current;

        window.dispatchEvent(new CustomEvent(recoveryAcknowledged, {
          detail: { key: old.requestKey }
        }));

        if (old.state !== 'rejected') {
          setEpoch(value => value + 1);
        }

        setNotice(isDelegatedReportPath(old.path) && old.state === 'confirmed'
          ? 'Delegated report recorded for primary coordinator review. Coverage and task ownership are unchanged.'
          : isDelegatedHandoffPath(old.path) && old.state === 'confirmed'
            ? 'Primary handoff recorded. Review the report disposition; the original task is unchanged.'
            : old.state === 'confirmed'
              ? `${operationLabel(old.path)} saved.`
              : old.state === 'rejected'
                ? `${operationLabel(old.path)} was not saved.`
                : 'Recovery cleared. Review the current workspace records.');
      }

      previous.current = next;
      setEntry(next);
      setError('');
    } catch (failure) {
      if (sequence !== latest.current) return;

      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
      } else if (demoSetupMessage(failure)) {
        // Nothing can be saved yet. Let the page explain the setup step.
        setEntry(null);
        setError('');
      } else {
        setError(failure instanceof ApiError && failure.status === 403
          ? 'Recovery authorization is unavailable. Contact your agency administrator.'
          : 'Unable to establish recovery status. New submissions are blocked.');
      }
    }
  }, [onSessionExpired]);

  useEffect(() => {
    const reload = () => { void refresh(); };

    reload();
    window.addEventListener(recoveryChanged, reload);
    window.addEventListener('focus', reload);

    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible' && !active.current) {
        reload();
      }
    }, 15000);

    return () => {
      ++latest.current;
      window.clearInterval(timer);
      window.removeEventListener(recoveryChanged, reload);
      window.removeEventListener('focus', reload);
    };
  }, [refresh]);

  async function act(operation: 'execute' | 'acknowledge') {
    if (!entry || active.current) return;

    active.current = true;
    setBusy(true);
    setError('');
    setNotice('');

    try {
      await browserRequest(`${recoveryPath}/${operation}`, {
        method: 'POST',
        csrf: session.csrfToken,
        write: {
          key: entry.requestKey,
          version: entry.expectedVersion
        }
      });

      if (operation === 'execute') {
        setNotice('Server response received. Verify recovery status below.');
      }
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
        return;
      }

      setNotice('The operation was not confirmed. Check the retained recovery record.');
    } finally {
      active.current = false;
      setBusy(false);
      await refresh();
    }
  }

  const blocked = entry !== null || Boolean(error);
  const settled = entry?.state === 'confirmed' || entry?.state === 'rejected';

  return <>
    {notice && <p role="status">{notice}</p>}

    {error && <section className="evaluation-panel">
      <h2>Recovery check required</h2>
      <p role="alert" className="error-message">{error}</p>
      <button className="secondary-button" disabled={busy}
        onClick={() => void refresh()}>Check recovery status</button>
    </section>}

    {!error && entry === undefined &&
      <p role="status">Checking for outstanding submissions...</p>}

    {!error && entry && <section className="evaluation-panel">
      <h2>Submission recovery</h2>
      <p><strong>{operationLabel(entry.path)}</strong></p>
      <p>Recorded: {new Date(entry.createdAt).toLocaleString()}</p>

      {entry.state === 'prepared' && <p>
        This submission was retained but has not yet been executed.
      </p>}

      {entry.state === 'attempted' && <p role="status">
        The outcome is unresolved. Retry the original request.
        Do not create a replacement submission.
      </p>}

      {entry.state === 'confirmed' && <p>
        {isDelegatedReportPath(entry.path)
          ? 'The delegated report was recorded for primary coordinator review. This does not close the task.'
          : isDelegatedHandoffPath(entry.path)
            ? 'The primary handoff was recorded. This does not close the task.'
            : 'A response was recorded by the server. Review the refreshed workspace for the authoritative business outcome.'}
      </p>}

      {entry.state === 'rejected' && <p>
        Nothing was saved. {rejectionReason(rejectionCode(entry.requestKey))
          ?? 'Review your original entries and the current records before making another submission.'}
      </p>}

      <div className="action-row">
        {settled ? <button className="primary-button" disabled={busy}
          onClick={() => void act('acknowledge')}>
          Acknowledge and return to workspace
        </button> : <button className="primary-button" disabled={busy}
          onClick={() => void act('execute')}>
          {busy ? 'Checking submission...' :
            entry.state === 'prepared' ? 'Execute saved submission' :
              'Retry identical submission'}
        </button>}

        <button className="secondary-button" disabled={busy}
          onClick={() => void refresh()}>Refresh status</button>
      </div>

      <p>Signing out does not discard this submission.
        Current authorization is checked before recovery.</p>
    </section>}

    <div key={epoch} style={{ display: blocked ? 'none' : undefined }}>
      {children}
    </div>
  </>;
}
