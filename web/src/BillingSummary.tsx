import { Link } from 'react-router-dom';
import type { BillingDetail } from './billing';

export default function BillingSummary({ data }: { data: BillingDetail }) {
  const l = data.line;
  const sourceById = new Map(
    data.sourceEntries.map(entry => [entry.id, entry])
  );

  const excludedRecorded = data.trace
    .filter(t => t.disposition === 'excluded_activity')
    .map(t => sourceById.get(t.eventId)?.recordedMinutes);

  const excludedMinutes = excludedRecorded.every(
    minutes => minutes !== null && minutes !== undefined
  ) ? excludedRecorded.reduce<number>(
    (sum, minutes) => sum + (minutes ?? 0), 0
  ) : null;

  const localTime = (value: string) =>
    new Intl.DateTimeFormat('en-US', {
      dateStyle: 'medium',
      timeStyle: 'short',
      timeZone: data.timeZone
    }).format(new Date(value));
  const money = (value: number | null) => value === null ? 'Unavailable' :
    new Intl.NumberFormat('en-US', { style: 'currency', currency: data.currency }).format(value);
  const known = new Intl.DateTimeFormat(undefined, {
    dateStyle: 'medium', timeStyle: 'short', timeZone: data.timeZone
  }).format(new Date(data.knownAsOf));

  return <div className="evaluation-grid">
    <section className="evaluation-panel">
      <h2>Authoritative calculation</h2>
      <p>Case {l.caseId} | Service {l.serviceId}</p>
      <p>{l.serviceDate} | Revision {l.revision}</p>
      <strong>{l.state}</strong>
      <dl>
        <dt>Computed minutes</dt><dd>{l.computedMinutes}</dd>
        <dt>Counted minutes</dt><dd>{l.countedMinutes}</dd>
        <dt>Units</dt><dd>{l.units ?? 'Unavailable'}</dd>
        <dt>Amount</dt><dd><strong>{money(l.amount)}</strong></dd>
        <dt>Policy</dt><dd>{data.policyId} v{data.policyVersion}</dd>
        <dt>Rate</dt><dd>{data.rateId} v{data.rateVersion}</dd>
      </dl>
      <p>Calculation known as of {known}</p>
    </section>
    <section className="evaluation-panel">
      <h2>Submission and payment history</h2>
      <dl>
        <dt>Submission reference</dt><dd>{l.submissionId ?? 'Not recorded'}</dd>
        <dt>Submitted amount</dt><dd>{money(l.submittedAmount)}</dd>
        <dt>Paid amount</dt><dd>{money(l.paidAmount)}</dd>
        <dt>Payment records</dt><dd>{l.paymentCount}</dd>
        <dt>Remaining units</dt><dd>{l.remainingUnits ?? 'Unavailable'}</dd>
      </dl>
      <p>Recorded financial history. No external transmission or payment initiation.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Correction lineage</h2>
      {l.previousLineId ? <>
        <Link to={`/billing/lines/${encodeURIComponent(l.previousLineId)}`}>
          View original revenue line
        </Link>
        <dl>
          <dt>Original paid amount</dt><dd>{money(l.originalPaidAmount)}</dd>
          <dt>Corrected amount</dt><dd>{money(l.correctedAmount)}</dd>
          <dt>Submission difference</dt><dd>{money(l.correctionDifference)}</dd>
          <dt>Paid difference</dt><dd>{money(l.paidDifference)}</dd>
        </dl>
      </> : <p>No predecessor line recorded.</p>}
      <p>Corrections preserve the original immutable financial record.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Hold reasons and calculation evidence</h2>
      {l.holdReasons.map((reason,i) => <p key={i}>{reason.replaceAll('_',' ')}</p>)}
      {data.calculationHolds.map((hold,i) => <p key={i}>
        {hold.eventId}: {hold.reason.replaceAll('_',' ')}
      </p>)}
      {l.holdReasons.length === 0 && data.calculationHolds.length === 0 &&
        <p>No hold reasons recorded.</p>}
      <p>Excluded recorded minutes: {excludedMinutes ?? 'Incomplete'}</p>
      <p className="muted">
        Recorded activity time is not necessarily eligible
        or billable time.
      </p>

      {data.trace.map(t => {
        const source = sourceById.get(t.eventId);

        return <article key={t.eventId} className="evaluation-record">
          <strong>Event {t.eventId}</strong>
          <p>{t.disposition.replaceAll('_',' ')}</p>
          <p>
            Recorded: {source?.recordedMinutes ?? 'Unavailable'} min
            {' | '}Observed: {t.observedMinutes} min
            {' | '}Counted: {t.countedMinutes} min
          </p>

          {source && <details>
            <summary>Source interval and provenance</summary>
            <p>Activity: {source.kind.replaceAll('_',' ')}</p>
            <p>Channel: {source.channel.replaceAll('_',' ')}</p>
            <p>Author: {source.authorId}</p>
            <p>Start: {source.start
              ? localTime(source.start) : 'Unavailable'}</p>
            <p>End: {source.end
              ? localTime(source.end) : 'Unavailable'}</p>
            <p>Source reference: {
              source.sourceBlobId ?? 'Not recorded'
            }</p>
            {source.previousEventId && <p>
              Previous event: {source.previousEventId}
            </p>}
          </details>}
        </article>;
      })}
    </section>
  </div>;
}
