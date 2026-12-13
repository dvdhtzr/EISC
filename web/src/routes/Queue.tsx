import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError } from '../auth';
import type { Session } from '../auth';
import {
  PageHeading, Panel, Notice,
  EmptyState, LoadingState, ErrorState
} from '../WorkspaceComponents';
import {
  readQueue, taskLabel, humanize,
  formatDeadline, casePath
} from '../queue';
import type { QueueSnapshot, QueueTask } from '../queue';

type Filter = 'outstanding' | 'overdue' | 'completed' | 'all';

const filters: { value: Filter; label: string }[] = [
  { value: 'outstanding', label: 'Outstanding' },
  { value: 'overdue', label: 'Overdue' },
  { value: 'completed', label: 'Completed' },
  { value: 'all', label: 'All tasks' }
];

const priorityOrder: Record<QueueTask['priority'], number> = {
  overdue: 0,
  due_soon: 1,
  review: 2,
  upcoming: 3,
  completed: 4
};

const priorityLabels: Record<QueueTask['priority'], string> = {
  overdue: 'Overdue',
  due_soon: 'Due soon',
  upcoming: 'Upcoming',
  review: 'Needs review',
  completed: 'Completed'
};

export default function Queue() {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session;
    onSessionExpired: () => void;
  }>();

  const [snapshot, setSnapshot] =
    useState<QueueSnapshot | null>(null);

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);
  const [filter, setFilter] = useState<Filter>('outstanding');

  const coordinator = session.roles.includes('coordinator');

  useEffect(() => {
    if (!coordinator) {
      setSnapshot(null);
      setLoading(false);
      return;
    }

    const controller = new AbortController();

    setLoading(true);
    setSnapshot(null);
    setError('');

    readQueue(controller.signal)
      .then(value => {
        if (!controller.signal.aborted) setSnapshot(value);
      })
      .catch(failure => {
        if (controller.signal.aborted) return;

        if (failure instanceof ApiError && failure.status === 401) {
          onSessionExpired();
          return;
        }

        setError(
          failure instanceof ApiError && failure.status === 403
            ? 'You are not authorized to access this work queue.'
            : 'Unable to load your assigned work from the local service.'
        );
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });

    return () => controller.abort();
  }, [coordinator, session.actorId, session.agencyId,
      retry, onSessionExpired]);

  const refresh = () => setRetry(value => value + 1);

  const tasks = snapshot?.tasks ?? [];
  const cases = snapshot?.cases ?? [];
  const outstanding = tasks.filter(t => t.status !== 'closed');
  const overdue = tasks.filter(t => t.priority === 'overdue');
  const completed = tasks.filter(t => t.status === 'closed');
  const dueSoon = tasks.filter(t => t.priority === 'due_soon');

  const visible = tasks
    .filter(task =>
      filter === 'all'
      || (filter === 'outstanding' && task.status !== 'closed')
      || (filter === 'overdue' && task.priority === 'overdue')
      || (filter === 'completed' && task.status === 'closed')
    )
    .sort((a, b) =>
      priorityOrder[a.priority] - priorityOrder[b.priority]
      || Date.parse(a.dueAt) - Date.parse(b.dueAt)
      || a.taskId.localeCompare(b.taskId)
    );

  const caseById = new Map(cases.map(c => [c.caseId, c]));

  function selectFilter(value: Filter) {
    setFilter(value);
  }

  return (
    <>
      <PageHeading
        eyebrow="YOUR WORKSPACE"
        title="Work queue"
        description="Your assigned cases, deadlines and next actions."
        actions={coordinator && (
          <button className="secondary-button"
            disabled={loading} onClick={refresh}>
            Refresh
          </button>
        )}
      />

      {!coordinator ? (
        <Panel>
          <Notice>
            This work queue currently supports the coordinator role.
            Other role-specific workspaces will be connected separately.
          </Notice>
        </Panel>
      ) : loading ? (
        <Panel><LoadingState message="Loading assigned work..." /></Panel>
      ) : error ? (
        <Panel><ErrorState message={error} retry={refresh} /></Panel>
      ) : snapshot ? (
        <>
          <div className="queue-metrics">
            <button className="queue-metric"
              onClick={() => selectFilter('overdue')}
              aria-pressed={filter === 'overdue'}>
              <span>Overdue</span>
              <strong className={overdue.length ? 'urgent-value' : ''}>
                {overdue.length}
              </strong>
              <small>Requires attention</small>
            </button>

            <button className="queue-metric"
              onClick={() => selectFilter('outstanding')}
              aria-pressed={filter === 'outstanding'}>
              <span>Outstanding</span>
              <strong>{outstanding.length}</strong>
              <small>{dueSoon.length} due within 48 hours</small>
            </button>

            <div className="queue-metric">
              <span>Assigned cases</span>
              <strong>{cases.length}</strong>
              <small>Current assignments</small>
            </div>

            <button className="queue-metric"
              onClick={() => selectFilter('completed')}
              aria-pressed={filter === 'completed'}>
              <span>Completed</span>
              <strong>{completed.length}</strong>
              <small>Recorded task closures</small>
            </button>
          </div>

          <Panel title="Your tasks">
            <div className="queue-toolbar">
              <div className="queue-filters"
                role="group" aria-label="Filter tasks">
                {filters.map(item => (
                  <button key={item.value}
                    type="button"
                    aria-pressed={filter === item.value}
                    className={filter === item.value ? 'selected' : ''}
                    onClick={() => selectFilter(item.value)}>
                    {item.label}
                  </button>
                ))}
              </div>
              <span className="muted queue-count" aria-live="polite">
                {visible.length} {visible.length === 1 ? 'task' : 'tasks'}
              </span>
            </div>

            {visible.length === 0 ? (
              <EmptyState message={
                filter === 'overdue'
                  ? 'No overdue tasks.'
                  : filter === 'completed'
                    ? 'No completed tasks to display.'
                    : 'No tasks match this view.'
              } />
            ) : (
              <div className="queue-table-wrap">
                <table className="queue-table">
                  <thead>
                    <tr>
                      <th scope="col">Next action</th>
                      <th scope="col">Case</th>
                      <th scope="col">Deadline</th>
                      <th scope="col">Status</th>
                      <th scope="col">Action</th>
                    </tr>
                  </thead>
                  <tbody>
                    {visible.map(task => (
                      <tr key={task.taskId}>
                        <td>
                          <strong>{taskLabel(task.kind)}</strong>
                          {task.serviceId && (
                            <small>{task.serviceId}</small>
                          )}
                        </td>
                        <td>
                          <span>
                            {caseById.get(task.caseId)?.childName
                              ?? task.caseId}
                          </span>
                          <small>{task.caseId}</small>
                        </td>
                        <td>
                          <time dateTime={task.dueAt}>
                            {formatDeadline(task.dueAt, snapshot.timeZone)}
                          </time>
                          <small>{humanize(task.deadlineBasis)}</small>
                        </td>
                        <td>
                          <span className={`task-status ${task.priority}`}>
                            {priorityLabels[task.priority]}
                          </span>
                        </td>
                        <td>
                          <Link className="queue-action"
                            to={casePath(task.caseId)}
                            aria-label={`Open case ${task.caseId} for ${taskLabel(task.kind)}`}>
                            Open case
                          </Link>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </Panel>

          <Panel title="Assigned cases">
            {cases.length === 0 ? (
              <EmptyState message="No current case assignments." />
            ) : (
              <div className="assigned-cases">
                {cases.map(item => (
                  <Link className="case-row"
                    key={item.caseId} to={casePath(item.caseId)}>
                    <div>
                      <strong>{item.childName ?? item.caseId}</strong>
                      <small>{item.caseId}</small>
                    </div>
                    <div className="case-row-summary">
                      <span>{humanize(item.status)}</span>
                      <small>
                        {outstanding.filter(t =>
                          t.caseId === item.caseId).length} outstanding
                      </small>
                    </div>
                    <span aria-hidden="true">&rsaquo;</span>
                  </Link>
                ))}
              </div>
            )}
          </Panel>

          <p className="queue-freshness">
            Updated {formatDeadline(snapshot.knownAt, snapshot.timeZone)}
          </p>
        </>
      ) : null}
    </>
  );
}
