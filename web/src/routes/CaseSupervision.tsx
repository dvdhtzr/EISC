import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { deadlineLabel, taskLabel } from '../queue';
import { rejectionMessage } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

interface SupervisionCase {
  caseId: string;
  primaryId: string | null;
  originalReferralDate: string;
  expectedVersion: number;
  openTasks: { id: string; kind: string; dueAt: string; deadlineBasis: string }[];
  knownAt: string;
  targets: string[];
  activeCoverage: { proposalId: string; targetId: string; startsAt: string;
    endsAt: string; taskIds: string[]; usable: boolean } | null;
  reassignmentHolds: string[];
  reportsAwaitingPrimary: number;
  history: { kind: 'temporary_coverage' | 'permanent_reassignment'; id: string;
    previousPrimaryId: string; targetId: string; approverId: string; at: string;
    endsAt: string | null; endedAt: string | null; endReason: string | null;
    reason: string }[];
}

type Context = { session: Session; onSessionExpired: () => void };

const holds: Record<string, string> = {
  no_primary_coordinator: 'The case has no primary coordinator to hand over from.',
  supervisor_is_primary: 'You coordinate this case yourself. Another supervisor must decide.',
  temporary_coverage_active: 'Temporary coverage is active. End it first.',
  delegated_reports_exist:
    'The case has delegated reports, which stay with the current coordinator.',
  referral_exception_exists:
    'The case has a referral exception, which stays with the current coordinator.',
  primary_submission_pending:
    'The current coordinator has a save that is not finished. They must complete it first.'
};

// Only these tasks can be covered for a while. The others need full case access.
const coverable = ['initial_contact', 'initial_appointment', 'referral_day_45', 'coordinator_followup'];

const dateTime = (value: string) => new Date(value).toLocaleString(undefined,
  { year: 'numeric', month: 'short', day: 'numeric',
    hour: 'numeric', minute: '2-digit', timeZoneName: 'short' });

export default function CaseSupervision() {
  const { caseId } = useParams();
  const { session, onSessionExpired } = useOutletContext<Context>();
  if (!caseId) return <ErrorState message="No case was selected." />;
  return session.roles.includes('supervisor')
    ? <Workspace key={`${session.actorId}:${caseId}`} caseId={caseId}
        session={session} onSessionExpired={onSessionExpired} />
    : <ErrorState message="Supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/supervision`;
  const [data, setData] = useState<SupervisionCase | null>(null);
  const [error, setError] = useState('');
  const [failure, setFailure] = useState('');
  const [revision, setRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const [confirmingEnd, setConfirmingEnd] = useState(false);
  const sending = useRef(false);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');
    setConfirmingEnd(false);
    browserRequest<SupervisionCase>(root, { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setData({ ...value,
        openTasks: [...value.openTasks].sort((a, b) => Date.parse(a.dueAt) - Date.parse(b.dueAt)) }); })
      .catch(reason => {
        if (controller.signal.aborted) return;
        if (reason instanceof ApiError && reason.status === 401) onSessionExpired();
        else setError(reason instanceof ApiError && reason.status === 403
          ? 'You do not have a coverage and reassignment assignment on this open case.'
          : 'The case could not be loaded.');
      });
    return () => controller.abort();
  }, [root, revision, onSessionExpired]);

  const refresh = () => { setFailure(''); setRevision(value => value + 1); };

  // An unconfirmed submission is retained and retried by the recovery panel.
  async function save(path: string, version: string, body: unknown) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setFailure('');
    try {
      await browserRequest(root + path, { method: 'POST', csrf: session.csrfToken,
        write: { key: crypto.randomUUID().replaceAll('-', ''), version }, body });
      setRevision(value => value + 1);
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 401) onSessionExpired();
      else setFailure(reason instanceof ApiError && [400, 403, 409, 428].includes(reason.status)
        ? rejectionMessage(reason)
        : 'The outcome is uncertain. Check the recovery status before trying again.');
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  const active = data?.activeCoverage ?? null;

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / Coverage and reassignment</p>
    <PageHeading title={`Case ${caseId}`}
      description={data
        ? `Primary coordinator: ${data.primaryId ?? 'none'} | Referral: ${data.originalReferralDate}`
        : undefined}
      actions={<button className="secondary-button" disabled={busy} onClick={refresh}>Refresh</button>} />

    {failure && <div className="error-message" role="alert">{failure}</div>}
    {error ? <Panel><ErrorState message={error} retry={refresh} /></Panel>
      : !data ? <Panel><LoadingState /></Panel>
      : <>
        {data.reportsAwaitingPrimary > 0 && <div className="notice" role="status">
          {data.reportsAwaitingPrimary} delegated {data.reportsAwaitingPrimary === 1
            ? 'report is' : 'reports are'} waiting for {data.primaryId} to review.
        </div>}

        <Panel title="Open tasks of the primary coordinator">
          {data.openTasks.length === 0 ? <EmptyState message="No open tasks." />
            : <div className="queue-table-wrap">
              <table className="queue-table data-table" aria-label="Open tasks">
                <thead><tr><th scope="col">Task</th><th scope="col">Due</th>
                  <th scope="col">Deadline basis</th><th scope="col">Covered by</th></tr></thead>
                <tbody>{data.openTasks.map(task => <tr key={task.id}>
                  <td data-label="Task"><strong>{taskLabel(task.kind)}</strong><small>{task.id}</small></td>
                  <td data-label="Due" className="nowrap">{dateTime(task.dueAt)}</td>
                  <td data-label="Deadline basis">{deadlineLabel(task.deadlineBasis)}</td>
                  <td data-label="Covered by">{active?.usable && active.taskIds.includes(task.id)
                    ? active.targetId : <span className="muted">Nobody</span>}</td>
                </tr>)}</tbody>
              </table>
            </div>}
        </Panel>

        <Panel title="Temporary coverage">
          {active ? <>
            <p><strong>{active.targetId}</strong> covers {active.taskIds.length}{' '}
              {active.taskIds.length === 1 ? 'task' : 'tasks'} until {dateTime(active.endsAt)}.</p>
            {!active.usable && <p className="error-message" role="alert">
              This coverage no longer works, because an account, assignment or task changed. End it, then start again.
            </p>}
            {confirmingEnd ? <div className="action-row">
              <button className="primary-button" disabled={busy}
                onClick={() => void save(`/coverage/${active.proposalId}/end`, '0', {})}>
                Confirm: end coverage now</button>
              <button className="secondary-button" disabled={busy}
                onClick={() => setConfirmingEnd(false)}>Keep coverage</button>
            </div> : <button className="secondary-button" disabled={busy}
              onClick={() => setConfirmingEnd(true)}>End coverage</button>}
          </> : data.primaryId === null || data.reassignmentHolds.includes('supervisor_is_primary')
            ? <p>{holds[data.primaryId === null ? 'no_primary_coordinator' : 'supervisor_is_primary']}</p>
            : <CoverageForm data={data} busy={busy}
                onSave={body => void save('/coverage', String(data.expectedVersion), body)} />}
        </Panel>

        <Panel title="Permanent reassignment">
          {data.reassignmentHolds.length > 0 ? <>
            <p>This case cannot be reassigned now.</p>
            <ul>{data.reassignmentHolds.map(code => <li key={code}>{holds[code] ?? code}</li>)}</ul>
          </> : <ReassignmentForm data={data} busy={busy}
            onSave={body => void save('/reassignment', String(data.expectedVersion), body)} />}
        </Panel>

        <Panel title="History">
          {data.history.length === 0 ? <EmptyState message="No coverage or reassignment recorded." />
            : <div className="queue-table-wrap">
              <table className="queue-table data-table" aria-label="Coverage history">
                <thead><tr><th scope="col">When</th><th scope="col">Decision</th>
                  <th scope="col">Coordinators</th><th scope="col">Ended</th>
                  <th scope="col">Reason</th><th scope="col">Approved by</th></tr></thead>
                <tbody>{data.history.map(item => <tr key={item.id}>
                  <td data-label="When" className="nowrap">{dateTime(item.at)}</td>
                  <td data-label="Decision"><strong>{item.kind === 'temporary_coverage'
                    ? 'Temporary coverage' : 'Permanent reassignment'}</strong></td>
                  <td data-label="Coordinators">{item.kind === 'temporary_coverage'
                    ? `${item.targetId} covers for ${item.previousPrimaryId}`
                    : `From ${item.previousPrimaryId} to ${item.targetId}`}</td>
                  <td data-label="Ended">{ended(item, data.knownAt)}</td>
                  <td data-label="Reason">{item.reason}</td>
                  <td data-label="Approved by">{item.approverId}</td>
                </tr>)}</tbody>
              </table>
            </div>}
        </Panel>
      </>}
  </>;
}

function ended(item: SupervisionCase['history'][number], knownAt: string) {
  if (item.kind === 'permanent_reassignment') return 'Not applicable';
  if (item.endedAt) return <>{dateTime(item.endedAt)}<small>
    {item.endReason === 'ended_by_supervisor' ? 'By a supervisor' : 'An account, assignment or task changed'}
  </small></>;
  return Date.parse(item.endsAt!) <= Date.parse(knownAt)
    ? <>{dateTime(item.endsAt!)}<small>Expired</small></> : 'Active';
}

interface FormProps { data: SupervisionCase; busy: boolean; onSave: (body: unknown) => void }

function TargetSelect({ targets, value, onChange }: {
  targets: string[]; value: string; onChange: (value: string) => void;
}) {
  return <label>Coordinator
    <select required value={value} onChange={event => onChange(event.target.value)}>
      <option value="">Select a coordinator</option>
      {targets.map(id => <option key={id}>{id}</option>)}
    </select>
  </label>;
}

function CoverageForm({ data, busy, onSave }: FormProps) {
  const eligible = data.openTasks.filter(task => coverable.includes(task.kind));
  const [target, setTarget] = useState('');
  const [end, setEnd] = useState('');
  const [reason, setReason] = useState('');
  const [tasks, setTasks] = useState<string[]>(() => eligible.map(task => task.id));
  const [problem, setProblem] = useState('');

  if (data.targets.length === 0) return <p>No other active coordinator is available.</p>;
  if (eligible.length === 0) return <p>No open task can be covered temporarily.
    First-visit, packet and health-evidence tasks need full case access.</p>;

  function submit(event: FormEvent) {
    event.preventDefault();
    const at = new Date(end);
    if (tasks.length === 0) { setProblem('Select at least one task.'); return; }
    if (!(at.getTime() > Date.now())) { setProblem('Choose an end time in the future.'); return; }
    setProblem('');
    onSave({ primaryId: data.primaryId, targetId: target, taskIds: tasks,
      reason: reason.trim(), endsAt: at.toISOString() });
  }

  return <form className="contact-form" onSubmit={submit}>
    {problem && <div className="error-message" role="alert">{problem}</div>}
    <TargetSelect targets={data.targets} value={target} onChange={setTarget} />
    <label>Coverage ends
      <input type="datetime-local" required value={end} onChange={event => setEnd(event.target.value)} />
    </label>
    <label>Reason
      <input required maxLength={4000} value={reason} onChange={event => setReason(event.target.value)} />
    </label>
    <fieldset>
      <legend>Tasks to cover</legend>
      {eligible.map(task => <label key={task.id}>
        <input type="checkbox" checked={tasks.includes(task.id)}
          onChange={event => setTasks(ids => event.target.checked
            ? [...ids, task.id] : ids.filter(id => id !== task.id))} />{' '}
        {taskLabel(task.kind)}, due {dateTime(task.dueAt)}
      </label>)}
    </fieldset>
    <p className="muted">The covering coordinator sees only these tasks and reports back.
      {' '}{data.primaryId} stays responsible, and the deadlines do not change.</p>
    <button type="submit" className="primary-button" disabled={busy || !reason.trim()}>
      {busy ? 'Saving...' : 'Start coverage'}</button>
  </form>;
}

function ReassignmentForm({ data, busy, onSave }: FormProps) {
  const [target, setTarget] = useState('');
  const [reason, setReason] = useState('');
  const [confirmed, setConfirmed] = useState(false);

  if (data.targets.length === 0) return <p>No other active coordinator is available.</p>;

  return <form className="contact-form" onSubmit={event => {
    event.preventDefault();
    onSave({ primaryId: data.primaryId, targetId: target,
      taskIds: data.openTasks.map(task => task.id), reason: reason.trim() });
  }}>
    <TargetSelect targets={data.targets} value={target}
      onChange={value => { setTarget(value); setConfirmed(false); }} />
    <label>Reason
      <input required maxLength={4000} value={reason} onChange={event => setReason(event.target.value)} />
    </label>
    <label><input type="checkbox" required checked={confirmed} disabled={!target}
      onChange={event => setConfirmed(event.target.checked)} />{' '}
      Move the case and its {data.openTasks.length} open {data.openTasks.length === 1 ? 'task' : 'tasks'} from
      {' '}{data.primaryId} to {target || 'the selected coordinator'}. {data.primaryId} loses access.
    </label>
    <p className="muted">Original deadlines and the referral date do not change.</p>
    <button type="submit" className="primary-button" disabled={busy || !confirmed || !reason.trim()}>
      {busy ? 'Saving...' : 'Reassign case'}</button>
  </form>;
}
