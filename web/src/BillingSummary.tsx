import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { dispositionLabel, evidenceLabel, lineLink, money, stateLabel, stepLabel } from './billing';
import type { BillingDetail } from './billing';
import { authorityHolds, basisLabels, routeLabels } from './billingAuthority';
import { checkKinds, filingLine, releaseHolds } from './releaseChecks';
import { Panel } from './WorkspaceComponents';

const operations: Record<string, string> = {
  create: 'Calculated', refresh: 'Recalculated', validate: 'Eligibility reviewed', hold: 'Placed on hold',
  release: 'Reviewed for release', submit: 'Submission recorded', post_payment: 'Payment posted',
  reconcile: 'Reconciled', transfer: 'Delivery updated', reverse: 'Reversal recorded',
  close: 'Review closed', correct: 'Correction recorded'
};
const deliveries: Record<string, string> = {
  Sent: 'Sent, no answer yet', Received: 'Received by the payer', Rejected: 'Not accepted',
  ReconciliationRequired: 'Uncertain'
};
const words = (value: string) => value.replaceAll('_', ' ');

export default function BillingSummary({ data, children }: { data: BillingDetail; children: ReactNode }) {
  const l = data.line;
  const amount = (value: number | null) => money(value, data.currency);
  const time = (value: string) => new Intl.DateTimeFormat('en-US', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: data.timeZone }).format(new Date(value));
  const source = new Map(data.sourceEntries.map(entry => [entry.id, entry]));
  const reference = (id: string) => data.references[id]?.reference ?? id;

  const excluded = data.trace.filter(t => t.disposition === 'excluded_activity')
    .map(t => source.get(t.eventId)?.recordedMinutes ?? null);
  const excludedMinutes = excluded.includes(null) ? null
    : excluded.reduce<number>((sum, minutes) => sum + (minutes ?? 0), 0);
  const explained = { ...authorityHolds, ...releaseHolds };
  const holds = [...l.holdReasons.filter(h => !(h in explained)).map(words),
    ...data.calculationHolds.map(h => `${h.eventId === '$day' ? 'Day' : h.eventId}: ${words(h.reason)}`)];

  return <>
    <Panel>
      <div className="fact-line">
        <p><strong>{stateLabel(l.state)}</strong> (revision {l.revision})</p>
        <p>Next: <strong>{stepLabel(data.nextStep)}</strong></p>
        <p>Case {l.caseId}</p><p>Service {l.serviceId}</p><p>Service day {l.serviceDate}</p>
        {l.previousLineId && <p>Corrects <Link to={lineLink(l.previousLineId)}
          aria-label={`View original revenue line ${l.previousLineId}`}>{l.previousLineId}</Link></p>}
        {data.correctionLineId && <p>Corrected by <Link to={lineLink(data.correctionLineId)}>
          {data.correctionLineId}</Link></p>}
      </div>
      {holds.length > 0 && <p className="attention-item">On hold: {holds.join('; ')}</p>}
      {l.holdReasons.filter(h => h in explained).map(h =>
        <p key={h} className="attention-item">{explained[h]}</p>)}
      <div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Amounts">
          <thead><tr>
            <th scope="col">Counted minutes</th><th scope="col">Units</th><th scope="col">Calculated</th>
            <th scope="col">Submitted</th><th scope="col">Paid</th><th scope="col">Reversed</th>
            <th scope="col">Difference</th><th scope="col">Submission reference</th><th scope="col">Units left</th>
          </tr></thead>
          <tbody><tr>
            <td data-label="Counted minutes">{l.countedMinutes}<small>{l.computedMinutes} computed</small></td>
            <td data-label="Units">{l.units ?? '-'}</td><td data-label="Calculated">{amount(l.amount)}</td>
            <td data-label="Submitted">{amount(l.submittedAmount)}</td>
            <td data-label="Paid">{amount(l.paidAmount)}</td><td data-label="Reversed">{amount(data.reversedAmount)}</td>
            <td data-label="Difference"><strong>{amount(data.difference)}</strong></td>
            <td data-label="Submission reference">{l.submissionId ?? 'Not recorded'}</td>
            <td data-label="Units left">{l.remainingUnits ?? '-'}</td>
          </tr></tbody>
        </table>
      </div>
      {l.previousLineId && <div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Correction amounts">
          <thead><tr><th scope="col">Corrected amount</th><th scope="col">Submitted less corrected</th>
            <th scope="col">Originally paid</th><th scope="col">Paid less corrected</th></tr></thead>
          <tbody><tr><td data-label="Corrected amount">{amount(l.correctedAmount)}</td>
            <td data-label="Submitted less corrected">{amount(l.correctionDifference)}</td>
            <td data-label="Originally paid">{amount(l.originalPaidAmount)}</td>
            <td data-label="Paid less corrected">{amount(l.paidDifference)}</td></tr></tbody>
        </table>
      </div>}
      {data.resolution && <p>Closed {time(data.resolution.knownAt)}:{' '}
        {dispositionLabel(data.resolution.disposition).toLowerCase()}. {data.resolution.reason}
        {' '}({reference(data.resolution.evidenceId)})</p>}
    </Panel>

    <Panel title="Who may bill this day">
      <div className="fact-line">
        <p>Payer route: <strong>{data.authority.route ? routeLabels[data.authority.route] : 'Unknown'}</strong></p>
        <p>Billing entity: {data.authority.entity
          ? `${data.authority.entity.name} (${data.authority.entity.providerNumber}), ${basisLabels[data.authority.entity.basis].toLowerCase()}`
          : 'None'}</p>
        <p>Agreement: {data.authority.agreement?.reference ?? 'None'}</p>
        <p>Enrollment: {data.authority.enrollment?.reference ?? 'None'}</p>
      </div>
      {data.authority.people.length > 0 && <ul>{data.authority.people.map(p => <li key={p.accountId}>
        {p.name}: {p.enrolled ? 'enrolled on this day' : 'not enrolled on this day'}</li>)}</ul>}
      {data.authority.holds.filter(h => !l.holdReasons.includes(h)).map(h =>
        <p key={h} className="muted">{authorityHolds[h] ?? words(h)}</p>)}
      {data.authority.submitted?.map(s => <p key={`${s.lineId}-${s.revision}`}>Submitted with{' '}
        {s.authority.route ? routeLabels[s.authority.route].toLowerCase() : 'no route'} and{' '}
        {s.authority.entity?.name ?? 'no billing entity'} on {time(s.at)} ({s.lineId}).</p>)}
    </Panel>

    <Panel title="Before release">
      <ul>{data.checks.map(c => <li key={c.kind}>{checkKinds[c.kind]}:{' '}
        {c.result === null ? 'not checked yet' : <>{c.result === 'passed' ? 'passed' : <strong>failed</strong>}
          {' '}({c.reference}, {c.reviewerId}{c.note && `: ${c.note}`})</>}</li>)}</ul>
      <p>{filingLine(data.filing)}</p>
      {data.filing.holds.filter(h => !l.holdReasons.includes(h)).map(h =>
        <p key={h} className="muted">{releaseHolds[h] ?? words(h)}</p>)}
      {data.filing.relief && <p>Relief recorded by {data.filing.relief.recordedBy}: notice sent{' '}
        {data.filing.relief.noticeSentOn}, acknowledged {data.filing.relief.acknowledgedOn}{' '}
        ({data.filing.relief.acknowledgment}). {data.filing.relief.documentation}</p>}
    </Panel>

    {children}

    {data.transfers.length > 0 && <Panel title="Deliveries to the payer">
      <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Deliveries">
        <thead><tr><th scope="col">Delivery</th><th scope="col">Sent to</th><th scope="col">Outcome</th>
          <th scope="col">Receipt or reason</th><th scope="col">Last recorded</th></tr></thead>
        <tbody>{data.transfers.map(t => <tr key={t.attemptId}>
          <td data-label="Delivery">{t.attemptId}</td><td data-label="Sent to">{t.destination}</td>
          <td data-label="Outcome">{deliveries[t.status] ?? t.status}</td>
          <td data-label="Receipt or reason">{t.receiptReference ?? t.reason ?? '-'}</td>
          <td data-label="Last recorded" className="nowrap">{time(t.knownAt)}</td>
        </tr>)}</tbody>
      </table></div>
    </Panel>}

    {data.payments.length > 0 && <Panel title="Payments and reversals">
      <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Payments and reversals">
        <thead><tr><th scope="col">Entry</th><th scope="col">Amount</th><th scope="col">Effective</th>
          <th scope="col">Recorded</th><th scope="col">Source</th></tr></thead>
        <tbody>
          {data.payments.map(p => <tr key={p.remittanceId}>
            <td data-label="Entry">Remittance {p.remittanceId}</td><td data-label="Amount">{amount(p.amount)}</td>
            <td data-label="Effective" className="nowrap">{time(p.effectiveAt)}</td>
            <td data-label="Recorded" className="nowrap">{time(p.knownAt)}</td>
            <td data-label="Source">{reference(p.evidenceId)}</td></tr>)}
          {data.reversals.map(r => <tr key={r.reversalId}>
            <td data-label="Entry">Reversal {r.reversalId}<small>{r.reason}</small></td>
            <td data-label="Amount">{amount(-r.amount)}</td>
            <td data-label="Effective" className="nowrap">{time(r.effectiveAt)}</td>
            <td data-label="Recorded" className="nowrap">{time(r.knownAt)}</td>
            <td data-label="Source">{reference(r.evidenceId)}</td></tr>)}
        </tbody>
      </table></div>
    </Panel>}

    <Panel title="Calculation">
      <div className="fact-line">
        <p>Policy {data.policyId} v{data.policyVersion}</p><p>Rate {data.rateId} v{data.rateVersion}</p>
        <p>Records as of {time(data.knownAsOf)}</p>
        <p>Excluded recorded minutes: {excludedMinutes ?? 'Incomplete'}</p>
      </div>
      <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Calculation activities">
        <thead><tr><th scope="col">Activity</th><th scope="col">Time</th><th scope="col">Recorded</th>
          <th scope="col">Observed</th><th scope="col">Counted</th><th scope="col">Result</th>
          <th scope="col">Author and source</th></tr></thead>
        <tbody>{data.trace.map(t => {
          const entry = source.get(t.eventId);
          return <tr key={t.eventId} data-event-id={t.eventId}>
            <td data-label="Activity">{entry ? words(entry.kind) : t.eventId}
              <small>{t.eventId}{entry && `, ${words(entry.channel)}`}</small>
              {entry?.previousEventId && <small>Previous event: {entry.previousEventId}</small>}</td>
            <td data-label="Time">{entry?.start ? time(entry.start) : 'No start'}
              <small>to {entry?.end ? time(entry.end) : 'no end'}</small></td>
            <td data-label="Recorded">{entry?.recordedMinutes ?? '-'} min</td>
            <td data-label="Observed">{t.observedMinutes} min</td>
            <td data-label="Counted">{t.countedMinutes} min</td>
            <td data-label="Result">{words(t.disposition)}</td>
            <td data-label="Author and source">{entry?.authorId ?? '-'}
              <small>{entry?.sourceBlobId ?? 'No source document'}</small></td>
          </tr>;
        })}</tbody>
      </table></div>
    </Panel>

    <Panel title="History">
      <p>{data.auditExport
        ? <>Audit export {data.auditExport.id.slice(0, 12)} of {time(data.auditExport.at)} {data.auditExport.includesLastChange
          ? 'includes the last change of this line.' : 'is older than the last change of this line.'}</>
        : 'No audit export of this case exists yet.'}{' '}
        <span className="muted">Audit exports of the case include every step below.</span></p>
      <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Line history">
        <thead><tr><th scope="col">Revision</th><th scope="col">Step</th><th scope="col">State after it</th>
          <th scope="col">When</th><th scope="col">By</th></tr></thead>
        <tbody>{data.history.map(h => <tr key={h.revision}>
          <td data-label="Revision">{h.revision}</td><td data-label="Step">{operations[h.operation] ?? h.operation}</td>
          <td data-label="State after it">{stateLabel(h.state)}</td>
          <td data-label="When" className="nowrap">{time(h.at)}</td><td data-label="By">{h.actorId}</td>
        </tr>)}</tbody>
      </table></div>
      {Object.keys(data.references).length > 0 && <details><summary>Supervisor decisions on this line</summary>
        <ul>{data.registeredEvidence.map(e => <li key={e.id}>{evidenceLabel(e.kind)}, not used yet:
          {' '}{reference(e.id)}</li>)}
          {Object.entries(data.references).filter(([id]) => !data.registeredEvidence.some(e => e.id === id))
            .map(([id, r]) => <li key={id}>{r.reference ?? id}, by {r.reviewerId}{r.note && `: ${r.note}`}</li>)}</ul>
      </details>}
    </Panel>
  </>;
}
