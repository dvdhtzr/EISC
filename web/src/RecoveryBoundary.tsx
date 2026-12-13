import { useCallback, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { ApiError, browserRequest, recoveryPath,
  recoveryChanged, recoveryAcknowledged } from './auth';
import type { Session, RecoveryEntry, RecoverySnapshot } from './auth';

interface Props {
  session: Session;
  onSessionExpired: () => void;
  children: ReactNode;
}

export default function RecoveryBoundary(props: Props) {
  if (!props.session.roles.some(role =>
    role === 'coordinator' || role === 'biller')) {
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

        setNotice('Recovery cleared. Review the current workspace records.');
      }

      previous.current = next;
      setEntry(next);
      setError('');
    } catch (failure) {
      if (sequence !== latest.current) return;

      if (failure instanceof ApiError && failure.status === 401) {
        onSessionExpired();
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

  function operationLabel(path: string) {
    if (path.endsWith('/contacts')) return 'Contact documentation';
    if (path.endsWith('/completion-evidence')) return 'Task completion evidence';
    if (path.endsWith('/close')) return 'Task closure';
    if (path.endsWith('/correct')) return 'Financial correction';
    return 'Billing review';
  }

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
        A response was recorded by the server. Review the refreshed
        workspace for the authoritative business outcome.
      </p>}

      {entry.state === 'rejected' && <p>
        The server recorded a rejection. Review your original entries
        and the current records before making another submission.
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
