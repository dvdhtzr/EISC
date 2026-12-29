import BillingQueue from './BillingQueue';
import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import Queue from './Queue';
import { PageHeading, Panel } from '../WorkspaceComponents';
import Supervision from './Supervision';
import { humanize } from '../queue';
import { packetHoldLabel } from '../evaluationHolds';

type Context = { session: Session; onSessionExpired: () => void };
type CaseItem = { caseId: string; referralDate: string; status: string;
  packetDue: string | null; packetOverdue: boolean; followupOwnerId: string | null; holds: string[] };

export default function RoleQueue() {
  const context = useOutletContext<Context>();
  const available = ['coordinator', 'evaluator', 'biller', 'supervisor']
    .filter(role => context.session.roles.includes(role));
  const [selection, setSelection] = useState('');
  const selected = available.includes(selection) ? selection : available[0];

  if (!selected) return <p>No operational workspace assigned to this account.</p>;

  const labels: Record<string, string> = {
    coordinator: 'Coordinator work', evaluator: 'Evaluation work', biller: 'Billing work', supervisor: 'Supervision'
  };

  return <>
    {available.length > 1 && <div className="evaluation-switch">
      {available.map(role => <button key={role} className="secondary-button"
        aria-pressed={selected === role} onClick={() => setSelection(role)}>
        {labels[role]}
      </button>)}
    </div>}
    {selected === 'coordinator' ? <Queue /> :
      selected === 'biller' ? <BillingQueue key={context.session.actorId} /> :
      selected === 'supervisor' ? <Supervision key={context.session.actorId}/> :
      <EvaluationQueue key={context.session.actorId} context={context} />}
  </>;
}

function EvaluationQueue({ context }: { context: Context }) {
  const [cases, setCases] = useState<CaseItem[] | null>(null);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setCases(null);
    setError('');
    browserRequest<{ cases: CaseItem[] }>('/api/workspace/evaluation/cases',
      { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setCases(value.cases); })
      .catch(e => {
        if (controller.signal.aborted) return;
        if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
        else setError('Unable to load assigned evaluation cases.');
      });
    return () => controller.abort();
  }, [retry, context.onSessionExpired]);

  return <section>
    <PageHeading title="Evaluation work queue" actions={
      <button className="secondary-button" onClick={() => setRetry(v => v + 1)}>Refresh</button>} />
    {error && <p className="error-message" role="alert">{error}</p>}
    {!cases && !error && <p role="status">Loading assigned cases...</p>}
    {cases?.length === 0 && <p>No active evaluation assignments.</p>}
    {cases && cases.length > 0 && <Panel><div className="queue-table-wrap">
      <table className="queue-table data-table" aria-label="Evaluation cases">
        <thead><tr>
          <th scope="col">Case</th><th scope="col">Referral</th><th scope="col">Packet deadline</th>
          <th scope="col">Outstanding before packet review</th><th scope="col">Health follow-up</th>
        </tr></thead>
        <tbody>{cases.map(item => <tr key={item.caseId} data-case-id={item.caseId}>
          <td data-label="Case" className="nowrap">
            <Link to={`/cases/${encodeURIComponent(item.caseId)}/evaluation`}
              aria-label={`Open evaluation ${item.caseId}`}>{item.caseId}</Link>
            <small>{humanize(item.status)}</small>
          </td>
          <td data-label="Referral" className="nowrap">{item.referralDate}</td>
          <td data-label="Packet deadline" className="nowrap">
            {item.packetDue ?? <span className="muted">Not available</span>}
            {item.packetOverdue && <> <span className="task-status overdue">Overdue</span></>}
          </td>
          <td data-label="Outstanding">{item.status !== 'open'
            ? <span className="muted">Case not open</span>
            : item.holds.length === 0 ? 'Ready for independent review'
              : item.holds.map(packetHoldLabel).join('; ')}</td>
          <td data-label="Health follow-up">{item.followupOwnerId ?? <span className="muted">Nobody</span>}</td>
        </tr>)}</tbody>
      </table>
    </div></Panel>}
  </section>;
}
