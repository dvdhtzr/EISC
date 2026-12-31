import { useEffect, useState } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { PageHeading, Panel, Notice, LoadingState, ErrorState } from '../WorkspaceComponents';
import { taskLabel } from '../queue';
import DelegatedReportForm from '../DelegatedReportForm';

type CoverageSnapshot = {
  status: 'active_task_coverage';
  caseId: string;
  proposalId: string;
  startsAt: string;
  endsAt: string;
  tasks: {
    taskId: string;
    kind: string;
    originalDueAt: string;
    originalDeadlineBasis: string;
    priorOwnerId: string;
  }[];
};

type MyCoverage = { caseId: string; endsAt: string; taskCount: number; nextDueAt: string | null };

function dateTime(value: string) {
  return new Intl.DateTimeFormat(undefined, {
    year: 'numeric', month: 'short', day: 'numeric',
    hour: 'numeric', minute: '2-digit', timeZoneName: 'short'
  }).format(new Date(value));
}

export default function Coverage() {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session; onSessionExpired: () => void;
  }>();
  const [input, setInput] = useState('');
  const [requested, setRequested] = useState('');
  const [revision, setRevision] = useState(0);
  const [snapshot, setSnapshot] = useState<CoverageSnapshot | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [reportTask, setReportTask] = useState('');
  const [reportPending, setReportPending] = useState(false);
  const [notice, setNotice] = useState('');
  const [mine, setMine] = useState<MyCoverage[]>([]);
  const [mineFailed, setMineFailed] = useState(false);
  function clearReport() {
    setReportTask('');
    setReportPending(false);
    setNotice('');
  }
  function refreshCoverage() {
    clearReport();
    setSnapshot(null);
    setRevision(value => value + 1);
  }
  const coordinator = session.roles.includes('coordinator');

  useEffect(() => {
    if (!coordinator) return;
    const controller = new AbortController();
    setMineFailed(false);
    browserRequest<{ coverage: MyCoverage[] }>('/api/workspace/temporary-coverage',
      { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setMine(value.coverage); })
      .catch(failure => {
        if (controller.signal.aborted) return;
        setMine([]);
        if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
        else setMineFailed(true);
      });
    return () => controller.abort();
  }, [coordinator, revision, session.actorId, session.agencyId, onSessionExpired]);

  useEffect(() => {
    if (!coordinator || !requested) return;
    const controller = new AbortController();
    setLoading(true);
    setSnapshot(null);
    setError('');
    browserRequest<CoverageSnapshot>(
      '/api/workspace/cases/' + encodeURIComponent(requested) + '/temporary-coverage',
      { signal: controller.signal }
    ).then(value => {
      if (controller.signal.aborted) return;
      if (value.status !== 'active_task_coverage' || value.caseId !== requested ||
          !Number.isFinite(Date.parse(value.endsAt)) || Date.parse(value.endsAt) <= Date.now()) {
        setError('No current temporary coverage is available.');
        return;
      }
      setSnapshot(value);
    }).catch(failure => {
      if (controller.signal.aborted) return;
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('No current temporary coverage is available for this case.');
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [coordinator, requested, revision, session.actorId, session.agencyId, onSessionExpired]);

  useEffect(() => {
    if (!snapshot) return;
    const hideIfExpired = () => {
      if (Date.parse(snapshot.endsAt) <= Date.now()) {
        setSnapshot(null);
        setReportTask('');
        setReportPending(false);
        setNotice('');
        setError('The temporary coverage period has ended.');
      }
    };
    hideIfExpired();
    const timer = window.setInterval(hideIfExpired, 1000);
    return () => window.clearInterval(timer);
  }, [snapshot]);

  if (!coordinator) return <ErrorState message="Coordinator access required." />;

  return <>
    <PageHeading title="Temporary coverage"
      description="Look up the selected tasks assigned to you under a temporary coverage grant." />
    <Panel title="Cases you cover now">
      {mineFailed ? <ErrorState message="Your current coverage could not be loaded." />
        : mine.length === 0 ? <p className="muted">You cover no case at the moment.</p>
        : <div className="queue-table-wrap">
          <table className="queue-table data-table" aria-label="Cases you cover now">
            <thead><tr><th scope="col">Case</th><th scope="col">Tasks</th>
              <th scope="col">Next deadline</th><th scope="col">Coverage ends</th></tr></thead>
            <tbody>{mine.map(item => <tr key={item.caseId}>
              <td data-label="Case"><button type="button" className="link-button" disabled={reportPending}
                onClick={() => {
                  clearReport();
                  setInput(item.caseId);
                  setRequested(item.caseId);
                  setRevision(value => value + 1);
                }}>{item.caseId}</button></td>
              <td data-label="Tasks">{item.taskCount}</td>
              <td data-label="Next deadline" className="nowrap">{item.nextDueAt ? dateTime(item.nextDueAt) : 'None'}</td>
              <td data-label="Coverage ends" className="nowrap">{dateTime(item.endsAt)}</td>
            </tr>)}</tbody>
          </table>
        </div>}
    </Panel>
    <Panel title="Coverage lookup">
      <form onSubmit={event => {
        event.preventDefault();
        if (reportPending) return;
        clearReport();
        setSnapshot(null);
        setError('');
        setRequested(input.trim());
        setRevision(value => value + 1);
      }}>
        <label htmlFor="coverage-case">Case identifier provided by your supervisor</label>
        <input id="coverage-case" value={input} required maxLength={100} disabled={reportPending}
          onChange={event => {
            clearReport();
            setInput(event.target.value);
            setRequested('');
            setSnapshot(null);
            setLoading(false);
            setError('');
          }} />
        <button type="submit" className="primary-button" disabled={loading || reportPending || !input.trim()}>
          Check coverage
        </button>
      </form>
      <Notice>This lookup does not provide ordinary case access or permission to close tasks.
        Refresh before relying on a displayed grant.</Notice>
      {loading && <LoadingState message="Checking current coverage..." />}
      {error && <ErrorState message={error} />}
    </Panel>
    {snapshot && <Panel title="Selected tasks">
      <p>Case {snapshot.caseId} | Coverage expires {dateTime(snapshot.endsAt)}</p>
      <p>Grant reference: {snapshot.proposalId}</p>
      <button className="secondary-button" disabled={reportPending}
        onClick={refreshCoverage}>Refresh coverage</button>
      {notice && <p role="status">{notice}</p>}
      <ul>{snapshot.tasks.map(task => <li key={task.taskId}>
        <strong>{taskLabel(task.kind)}</strong>
        <p>Original deadline: {dateTime(task.originalDueAt)}</p>
        <p>Deadline basis: {task.originalDeadlineBasis}</p>
        <p>Original owner: {task.priorOwnerId}</p>
        <p>Task reference: {task.taskId}</p>
        {reportTask === task.taskId ?
          <DelegatedReportForm key={snapshot.proposalId + ':' + task.taskId}
            caseId={snapshot.caseId} proposalId={snapshot.proposalId} taskId={task.taskId}
            startsAt={snapshot.startsAt} endsAt={snapshot.endsAt} csrf={session.csrfToken}
            onCancel={clearReport} onPendingChange={setReportPending}
            onSessionExpired={onSessionExpired} onCoverageDenied={refreshCoverage}
            onSaved={() => {
              clearReport();
              setNotice('Delegated report recorded for primary coordinator review.');
            }} /> :
          <button className="secondary-button" disabled={reportPending}
            onClick={() => { clearReport(); setReportTask(task.taskId); }}>
            Record delegated activity
          </button>}
      </li>)}</ul>
    </Panel>}
  </>;
}
