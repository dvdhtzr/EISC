import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';

type Context = { session: Session; onSessionExpired: () => void };
type Availability = {
  caseId: string; aiEnabled: boolean;
  draftAvailable: boolean; reason: string; knownAt: string;
};

export default function DraftingReview() {
  const { caseId, draftId } = useParams();
  const context = useOutletContext<Context>();

  if (!caseId) return <p role="alert">Case reference required.</p>;

  return <DraftAvailability
    key={`${context.session.agencyId}:${context.session.actorId}:${caseId}:${draftId ?? ''}`}
    caseId={caseId} draftId={draftId} context={context} />;
}

function DraftAvailability({ caseId, draftId, context }: {
  caseId: string; draftId?: string; context: Context;
}) {
  const [data, setData] = useState<Availability | null>(null);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');

    const base = `/api/workspace/cases/${encodeURIComponent(caseId)}/ai`;
    const path = draftId
      ? `${base}/drafts/${encodeURIComponent(draftId)}`
      : `${base}/status`;

    browserRequest<Availability>(path,{ signal: controller.signal })
      .then(value => {
        if (controller.signal.aborted) return;

        if (value.aiEnabled !== false || value.draftAvailable !== false ||
            value.reason !== 'ai_disabled' || value.caseId !== caseId) {
          setError('Drafting availability could not be established.');
          return;
        }

        setData(value);
      })
      .catch(e => {
        if (controller.signal.aborted) return;
        if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
        else setError(e instanceof ApiError && e.status === 403
          ? 'You do not have authorized access to this case.'
          : 'Drafting availability is temporarily unavailable.');
      });

    return () => controller.abort();
  },[caseId,draftId,retry,context.onSessionExpired]);

  return <section>
    <Link to="/queue">Back to work queue</Link>
    <h1>Draft review</h1>
    {!data && !error && <p role="status">Checking case authorization...</p>}
    {error && <>
      <p role="alert" className="error-message">{error}</p>
      <button onClick={() => setRetry(v => v+1)}>Retry</button>
    </>}
    {data && <article className="evaluation-panel">
      <h2>AI is OFF</h2>
      <p>Case {data.caseId}</p>
      <p>Model-backed drafting is unavailable. No draft has been generated
        or retrieved by this workspace.</p>
      <h3>Continue your work</h3>
      <p>Use structured contact documentation to record confirmed facts,
        attribution and follow-up commitments.</p>
      <Link className="primary-button"
        to={`/cases/${encodeURIComponent(data.caseId)}/coordinator`}>
        Return to coordinator documentation
      </Link>
      <p>No generated clinical content or review decisions are available.</p>
    </article>}
  </section>;
}
