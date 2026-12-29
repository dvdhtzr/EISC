import { useRef, useState } from 'react';
import { ApiError, browserRequest } from './auth';
import { workspacePath } from './coordinator';
import { rejectionMessage } from './rejections';

// Assigns the coordinator a task for missing signed health evidence. The
// service calculates its deadline from the evaluation packet policy.
export default function HealthFollowup({
  caseId, csrf, blocked, onSaved, onSessionExpired
}: {
  caseId: string;
  csrf: string;
  blocked: boolean;
  onSaved: () => void;
  onSessionExpired: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const sending = useRef(false);

  // An unconfirmed submission is retained and retried by the recovery panel.
  async function assign() {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setError('');

    try {
      await browserRequest(`${workspacePath(caseId)}/health-followup`, {
        method: 'POST', csrf,
        write: { key: crypto.randomUUID(), version: '0' },
        body: {}
      });
      onSaved();
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError(failure instanceof ApiError && [400, 403, 409, 428].includes(failure.status)
        ? rejectionMessage(failure)
        : 'The outcome is uncertain. Check the recovery status before trying again.');
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  return <>
    {error && <div className="error-message" role="alert">{error}</div>}
    <button type="button" className="secondary-button"
      disabled={busy || blocked} onClick={() => void assign()}>
      {busy ? 'Saving...' : 'Assign follow-up to me'}
    </button>
  </>;
}
