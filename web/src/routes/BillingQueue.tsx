import { useEffect, useRef, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { lineLink, money, stateLabel, stepLabel } from '../billing';
import { ClaimQueue } from '../ClaimQueue';
import type { BillingCandidate, BillingOverviewLine } from '../billing';
import { rejectionMessage } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Overview = { lines: BillingOverviewLine[]; candidates: BillingCandidate[]; currency: string };

const holds: Record<string, string> = {
  several_case_histories: 'The child has more than one case. Review by hand.',
  no_authorized_service: 'No service coordination authorization covers this day.',
  billing_policy_unclear: 'Not exactly one billing policy applies to this day.',
  billing_rate_unclear: 'Not exactly one rate applies to this day.',
  day_not_over: 'The day is not over yet.'
};
const settled = ['Reconciled', 'Closed'];
const sum = (values: (number | null)[]) => values.reduce<number>((total, value) => total + (value ?? 0), 0);

export default function BillingQueue() {
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [data, setData] = useState<Overview | null>(null);
  const [error, setError] = useState('');
  const [failure, setFailure] = useState('');
  const [retry, setRetry] = useState(0);
  const [openOnly, setOpenOnly] = useState(false);
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');
    browserRequest<Overview>('/api/workspace/billing/lines', { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setData(value); })
      .catch(e => {
        if (controller.signal.aborted) return;
        if (e instanceof ApiError && e.status === 401) onSessionExpired();
        else setError('Unable to load authorized billing lines.');
      });
    return () => controller.abort();
  }, [retry, session.actorId, session.agencyId, onSessionExpired]);

  const refresh = () => { setFailure(''); setRetry(v => v + 1); };

  // An unconfirmed calculation is retained and retried by the recovery panel.
  async function calculate(candidate: BillingCandidate, serviceId: string) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setFailure('');
    try {
      await browserRequest(`/api/workspace/billing/cases/${encodeURIComponent(candidate.caseId)}/services/${
        encodeURIComponent(serviceId)}/days/${candidate.day}`, {
        method: 'POST', csrf: session.csrfToken, body: {},
        write: { key: crypto.randomUUID().replaceAll('-', ''), version: '0' }
      });
      setRetry(v => v + 1);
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

  const lines = (data?.lines ?? []).filter(line => !openOnly || !settled.includes(line.state));
  // A correction review repeats a claim, so it is not added to the totals.
  const claims = lines.filter(line => !line.previousLineId);

  return <section>
    <PageHeading title="Billing work queue" actions={
      <button type="button" className="secondary-button" onClick={refresh}>Refresh</button>} />
    {failure && <div className="error-message" role="alert">{failure}</div>}
    {error && <ErrorState message={error} retry={refresh} />}
    {!data && !error && <LoadingState message="Loading billing lines..." />}
    {data && <>
      <Panel title="Billing lines">
        <label><input type="checkbox" checked={openOnly}
          onChange={event => setOpenOnly(event.target.checked)} /> Hide reconciled and closed lines</label>
        {lines.length === 0 ? <EmptyState message={openOnly
          ? 'No open billing lines.' : 'No persisted billing lines in your assigned cases.'} />
          : <div className="queue-table-wrap">
            <table className="queue-table data-table" aria-label="Billing lines">
              <thead><tr>
                <th scope="col">Line</th><th scope="col">Case</th><th scope="col">Service day</th>
                <th scope="col">State</th><th scope="col">Next step</th><th scope="col">Units</th>
                <th scope="col">Calculated</th><th scope="col">Submitted</th><th scope="col">Paid</th>
                <th scope="col">Reversed</th><th scope="col">Difference</th>
              </tr></thead>
              <tbody>{lines.map(line => <tr key={line.lineId} data-line-id={line.lineId}>
                <td data-label="Line"><Link to={lineLink(line.lineId)}
                  aria-label={`Review billing line ${line.lineId}`}>{line.lineId}</Link>
                  {line.previousLineId && <small>Corrects <Link to={lineLink(line.previousLineId)}>
                    {line.previousLineId}</Link></small>}
                  {line.correctionLineId && <small>Corrected by <Link to={lineLink(line.correctionLineId)}>
                    {line.correctionLineId}</Link></small>}</td>
                <td data-label="Case" className="nowrap">{line.caseId}<small>{line.serviceId}</small>
                  <small><Link to={`/cases/${encodeURIComponent(line.caseId)}/claims`}
                    aria-label={`Claims of ${line.caseId}`}>Claims</Link></small></td>
                <td data-label="Service day" className="nowrap">{line.serviceDate}</td>
                <td data-label="State" className="nowrap">{stateLabel(line.state)}</td>
                <td data-label="Next step">{line.nextStep === 'none'
                  ? <span className="muted">{stepLabel('none')}</span> : stepLabel(line.nextStep)}</td>
                <td data-label="Units">{line.units ?? '-'}</td>
                <td data-label="Calculated">{money(line.amount, data.currency)}</td>
                <td data-label="Submitted">{money(line.submittedAmount, data.currency)}</td>
                <td data-label="Paid" className="nowrap">{line.submissionId ? money(line.paidAmount, data.currency) : '-'}</td>
                <td data-label="Reversed" className="nowrap">{line.reversedAmount ? money(line.reversedAmount, data.currency) : '-'}</td>
                <td data-label="Difference">{line.difference
                  ? <strong>{money(line.difference, data.currency)}</strong> : money(line.difference, data.currency)}</td>
              </tr>)}</tbody>
              <tfoot><tr>
                <th scope="row" colSpan={5}>Total of {claims.length} {claims.length === 1 ? 'claim' : 'claims'},
                  without correction reviews</th>
                <td data-label="Units">{sum(claims.map(l => l.units))}</td>
                <td data-label="Calculated" className="nowrap">{money(sum(claims.map(l => l.amount)), data.currency)}</td>
                <td data-label="Submitted" className="nowrap">{money(sum(claims.map(l => l.submittedAmount)), data.currency)}</td>
                <td data-label="Paid" className="nowrap">{money(sum(claims.map(l => l.paidAmount)), data.currency)}</td>
                <td data-label="Reversed" className="nowrap">{money(sum(claims.map(l => l.reversedAmount)), data.currency)}</td>
                <td data-label="Difference" className="nowrap">{money(sum(claims.map(l => l.difference)), data.currency)}</td>
              </tr></tfoot>
            </table>
          </div>}
      </Panel>
      <ClaimQueue path="/api/workspace/claims" title="Evaluation and visit claims" revision={retry}
        onSessionExpired={onSessionExpired} />
      <Panel title="Days not calculated yet">
        {data.candidates.length === 0
          ? <EmptyState message="Every day with billable activity has a billing line." />
          : <div className="queue-table-wrap">
            <table className="queue-table data-table" aria-label="Days not calculated yet">
              <thead><tr>
                <th scope="col">Service day</th><th scope="col">Case</th><th scope="col">Activities</th>
                <th scope="col">Recorded minutes</th><th scope="col">Confirmed by a supervisor</th>
                <th scope="col">Service and action</th>
              </tr></thead>
              <tbody>{data.candidates.map(item => <Candidate key={`${item.caseId}:${item.day}`}
                item={item} busy={busy} onCalculate={serviceId => void calculate(item, serviceId)} />)}</tbody>
            </table>
          </div>}
      </Panel>
      <p className="queue-freshness">Units and amounts come from the recorded policy and rate.
        EISC sends no claims and moves no money.</p>
    </>}
  </section>;
}

function Candidate({ item, busy, onCalculate }: {
  item: BillingCandidate; busy: boolean; onCalculate: (serviceId: string) => void;
}) {
  const [service, setService] = useState(item.serviceIds[0] ?? '');
  return <tr data-day={item.day}>
    <td data-label="Service day" className="nowrap">{item.day}</td>
    <td data-label="Case">{item.caseId}</td>
    <td data-label="Activities">{item.activities}</td>
    <td data-label="Recorded minutes">{item.recordedMinutes}</td>
    <td data-label="Confirmed">{item.confirmed === item.activities ? 'All'
      : `${item.confirmed} of ${item.activities}. The day stays on hold until all are.`}</td>
    <td data-label="Service and action">{item.holds.length > 0
      ? item.holds.map(hold => <span key={hold} className="attention-item">{holds[hold] ?? hold}</span>)
      : <>{item.serviceIds.length > 1 ? <select aria-label={`Service for ${item.day}`} value={service}
          onChange={event => setService(event.target.value)}>
          {item.serviceIds.map(id => <option key={id}>{id}</option>)}
        </select> : service}{' '}
        <button type="button" className="link-button" disabled={busy}
          onClick={() => onCalculate(service)}>Calculate</button></>}</td>
  </tr>;
}
