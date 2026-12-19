import BillingQueue from './BillingQueue';
import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import Queue from './Queue';
import Supervision from './Supervision';

type Context = { session: Session; onSessionExpired: () => void };
type CaseItem = { caseId: string; referralDate: string; status: string };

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
    <h1>Evaluation work queue</h1>
    <button className="secondary-button" onClick={() => setRetry(v => v + 1)}>Refresh</button>
    {error && <p className="error-message" role="alert">{error}</p>}
    {!cases && !error && <p role="status">Loading assigned cases...</p>}
    {cases?.length === 0 && <p>No active evaluation assignments.</p>}
    <div className="evaluation-grid">
      {cases?.map(item => <article key={item.caseId} className="evaluation-panel">
        <h2>Case {item.caseId}</h2>
        <p>Referral: {item.referralDate} | Status: {item.status}</p>
        <Link to={`/cases/${encodeURIComponent(item.caseId)}/evaluation`}>Open evaluation</Link>
      </article>)}
    </div>
  </section>;
}
