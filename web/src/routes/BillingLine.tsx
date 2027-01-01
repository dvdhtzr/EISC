import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { billingPath } from '../billing';
import type { BillingDetail } from '../billing';
import BillingSummary from '../BillingSummary';
import BillingActions from '../BillingActions';
import FilingRelief from '../FilingRelief';
import LineMoney from '../LineMoney';
import PayerOutcome from '../PayerOutcome';
import { PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

export default function BillingLine() {
  const { lineId } = useParams();
  const context = useOutletContext<Context>();
  if (!lineId) return <p role="alert">Billing line reference required.</p>;
  return <BillingPanel key={`${context.session.agencyId}:${context.session.actorId}:${lineId}`}
    lineId={lineId} context={context} />;
}

function BillingPanel({ lineId, context }: { lineId: string; context: Context }) {
  const [data, setData] = useState<BillingDetail | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [retry, setRetry] = useState(0);
  const refresh = () => { setLoading(true); setRetry(v => v + 1); };

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError('');
    browserRequest<BillingDetail>(billingPath(lineId), { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setData(value); })
      .catch(e => {
        if (controller.signal.aborted) return;
        if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
        else if (e instanceof ApiError && e.status === 403) {
          setData(null);
          setError('Billing line unavailable or assignment not authorized.');
        } else setError('Unable to refresh billing information.');
      })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [lineId, retry, context.onSessionExpired]);

  return <section>
    <p className="case-breadcrumb"><Link to="/queue">Back to work queue</Link></p>
    <PageHeading title={`Billing review${data ? ` - ${data.line.lineId}` : ''}`}
      actions={<button type="button" className="secondary-button" disabled={loading}
        onClick={refresh}>Refresh workspace</button>} />
    {loading && <p role="status">Loading authoritative billing information...</p>}
    {error && <p role="alert" className="error-message">{error}</p>}
    {data && <BillingSummary data={data}>
      <FilingRelief key={`${data.line.lineId}:${data.line.revision}`} data={data} csrf={context.session.csrfToken}
        onSaved={refresh} onSessionExpired={context.onSessionExpired} />
      <LineMoney value={data.money} deposits={data.deposits} />
      <PayerOutcome key={data.line.lineId} data={data} csrf={context.session.csrfToken}
        onSaved={refresh} onSessionExpired={context.onSessionExpired} />
      <BillingActions data={data} csrf={context.session.csrfToken}
        ready={!loading && !error} onRefresh={refresh}
        onSessionExpired={context.onSessionExpired} />
    </BillingSummary>}
  </section>;
}
