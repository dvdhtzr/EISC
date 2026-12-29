import { useRef, useState } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type { CaseTask, StaffingService } from './coordinator';
import { formatDeadline } from './queue';
import { rejectionMessage } from './rejections';

// Shows the first-visit task of a service, or lets the coordinator open it.
// The service calculates the deadline from the reported service-start dates.
export default function FirstVisitTask({
  caseId, service, tasks, timeZone, session, blocked, onSaved, onSessionExpired
}: {
  caseId: string;
  service: StaffingService;
  tasks: CaseTask[];
  timeZone: string;
  session: Session;
  blocked: boolean;
  onSaved: () => void;
  onSessionExpired: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const sending = useRef(false);

  const task = tasks.find(item =>
    item.kind === 'confirm_first_visit' && item.serviceId === service.serviceId);
  if (task) return task.status === 'closed' ? null
    : <small>Task due {formatDeadline(task.dueAt, timeZone)}</small>;
  if (service.firstVisitConfirmed) return null;

  const timing = service.timingReports;
  const calculation = timing.sourceReviewRequired ? null : timing.history[0]?.calculation;
  if (!calculation?.nycExpectation || !calculation.stateOutsideLimit)
    return <small>To open a first-visit task, record the service-start dates under staffing work.</small>;

  // An unconfirmed submission is retained and retried by the recovery panel.
  async function open() {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setError('');
    try {
      await browserRequest(`${workspacePath(caseId)}/services/${
        encodeURIComponent(service.serviceId)}/first-visit-task`, {
        method: 'POST', csrf: session.csrfToken,
        write: { key: crypto.randomUUID(), version: '0' }, body: {}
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
    <div><button type="button" className="link-button" disabled={busy || blocked}
      aria-label={`Open first-visit task for ${service.serviceId}`}
      onClick={() => void open()}>{busy ? 'Saving...' : 'Open first-visit task'}</button></div>
  </>;
}
