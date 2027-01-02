import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, browserRequest } from './auth';
import { money } from './billing';
import { nextLabel, stateLabels } from './claims';
import type { QueuedClaim } from './claims';
import { EmptyState, Panel } from './WorkspaceComponents';

// The evaluation and visit claims of the cases the person bills, or reviews the billing of, with who acts next.
export function ClaimQueue({ path, title, revision, onSessionExpired }: {
  path: string; title: string; revision: number; onSessionExpired: () => void;
}) {
  const [claims, setClaims] = useState<QueuedClaim[] | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    setClaims(null);
    setFailed(false);
    browserRequest<{ claims: QueuedClaim[] }>(path, { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setClaims(value.claims); })
      .catch(failure => {
        if (controller.signal.aborted) return;
        if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
        else setFailed(true);
      });
    return () => controller.abort();
  }, [path, revision, onSessionExpired]);

  return <Panel title={title}>
    {failed && <p className="error-message" role="alert">The claims could not be loaded.</p>}
    {claims && claims.length === 0 && <EmptyState message="No evaluation or visit claim in your cases." />}
    {claims && claims.length > 0 && <div className="queue-table-wrap">
      <table className="queue-table data-table" aria-label={title}>
        <thead><tr>
          <th scope="col">Claim</th><th scope="col">Case</th><th scope="col">Day of service</th><th scope="col">Amount</th>
          <th scope="col">State</th><th scope="col">Next step</th>
        </tr></thead>
        <tbody>{claims.map(claim => <tr key={claim.claimId} data-queued-claim={claim.claimId}>
          <td data-label="Claim">{claim.name}</td>
          <td data-label="Case"><Link to={`/cases/${encodeURIComponent(claim.caseId)}/claims`}
            aria-label={`Claims of ${claim.caseId}`}>{claim.caseId}</Link></td>
          <td data-label="Day of service" className="nowrap">{claim.serviceOn ?? '-'}</td>
          <td data-label="Amount" className="nowrap">{money(claim.amount)}</td>
          <td data-label="State">{stateLabels[claim.state]}</td>
          <td data-label="Next step">{nextLabel(claim.next, claim.who)}</td>
        </tr>)}</tbody>
      </table>
    </div>}
  </Panel>;
}
