import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';

type Context = { session: Session; onSessionExpired: () => void };
type BillingItem = {
  lineId: string; caseId: string; serviceId: string;
  serviceDate: string; revision: number; state: string;
};

export default function BillingQueue() {
  const context = useOutletContext<Context>();
  const [lines, setLines] = useState<BillingItem[] | null>(null);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLines(null);
    setError('');
    browserRequest<{ lines: BillingItem[] }>('/api/workspace/billing/lines',
      { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setLines(value.lines); })
      .catch(e => {
        if (controller.signal.aborted) return;
        if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
        else setError('Unable to load authorized billing lines.');
      });
    return () => controller.abort();
  }, [retry, context.session.actorId, context.session.agencyId, context.onSessionExpired]);

  return <section>
    <h1>Billing work queue</h1>
    <button className="secondary-button" onClick={() => setRetry(v => v + 1)}>Refresh</button>
    {error && <p role="alert" className="error-message">{error}</p>}
    {!lines && !error && <p role="status">Loading billing lines...</p>}
    {lines?.length === 0 && <p>No persisted billing lines in your assigned cases.</p>}
    <div className="evaluation-grid">
      {lines?.map(line => <article className="evaluation-panel" key={line.lineId}>
        <h2>{line.lineId}</h2>
        <p>Case {line.caseId} | Service {line.serviceId}</p>
        <p>{line.serviceDate} | {line.state} | Revision {line.revision}</p>
        <Link to={`/billing/lines/${encodeURIComponent(line.lineId)}`}>Review billing line</Link>
      </article>)}
    </div>
  </section>;
}
