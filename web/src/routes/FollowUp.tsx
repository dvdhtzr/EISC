import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { consentPurpose } from '../consent';
import { reviewKinds, reviewStatus, withdrawalActions } from '../followUp';
import type { PlanFollowUp, PlanReview, Withdrawal } from '../followUp';
import { ReceiptForm, ReportForm, ReviewForm, WithdrawalForm } from '../FollowUpForms';
import { disciplines } from '../plan';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

export default function FollowUp() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/follow-up`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<PlanFollowUp | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<PlanFollowUp>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<PlanFollowUp>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The reviews and follow-up could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied || data?.hasAccess === false) return <PageHeading eyebrow={caseId} title="Reviews and follow-up" description="You need access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const toggle = (key: string) => setOpen(open === key ? null : key);
  const earliest = data.plan?.effectiveFrom ?? data.today;
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case</Link></>} / Reviews and follow-up</p>
    <PageHeading eyebrow={data.caseId} title={`Reviews and follow-up of ${data.childName}`}
      description="The reviews of the plan, the progress reports asked for, and what was done after the family withdrew a consent." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its records can be read and not added.</p>}

    <section className="panel" aria-labelledby="plan-reviews">
      <h2 id="plan-reviews">Plan reviews</h2>
      {data.plan?.effectiveTo
        ? <p className="muted">Plan version {data.plan.version}, in effect to {data.plan.effectiveTo}. Each review appears in the queue 30 days before it is due, and is late from 14 days.</p>
        : <p>This case has no plan with an end date yet.</p>}
      {data.reviews.map(review => <ReviewRow key={review.kind} review={review} records={data.records} today={data.today} earliest={earliest}
        busy={busy} open={open} toggle={toggle}
        onSubmit={content => save('/reviews', content, id => ({ id, ...content }),
          content.step === 'booked' ? `${reviewKinds[content.kind]}: booked.` : `${reviewKinds[content.kind]}: recorded as held.`)} />)}
    </section>

    <section className="panel" aria-labelledby="progress-reports">
      <h2 id="progress-reports">Progress reports</h2>
      {data.records && open !== 'report' && data.services.length > 0 && <div className="action-row">
        <button type="button" className="secondary-button" disabled={busy} onClick={() => toggle('report')}>Ask for a progress report</button></div>}
      {open === 'report' && <ReportForm services={data.services} earliest={earliest} today={data.today} busy={busy} onCancel={() => setOpen(null)}
        onSubmit={content => save('/reports', content, id => ({ id, ...content }), 'The request for a progress report was recorded.')} />}
      {data.reports.length === 0 && <p>No progress report was asked for.</p>}
      <ul>{data.reports.map(report => <li key={report.id} data-progress-report={report.id}>
        <strong>{disciplines[report.discipline]}</strong>: asked of {report.askedOf} on {report.askedOn}, {report.reason}.{' '}
        {report.status === 'received' ? `Received on ${report.receivedOn}: ${report.receivedNote}.` : 'Not received yet.'}
        {data.records && report.status === 'asked' && <>
          {' '}<button type="button" className="secondary-button" aria-expanded={open === `receipt:${report.id}`} disabled={busy}
            onClick={() => toggle(`receipt:${report.id}`)}>Record the receipt: {disciplines[report.discipline].toLowerCase()}</button>
          {open === `receipt:${report.id}` && <ReceiptForm id={report.id} earliest={report.askedOn} today={data.today} busy={busy}
            onSubmit={content => save(`/reports/${report.id}/receipt`, content, () => content, 'The progress report was recorded as received.')} />}
        </>}
      </li>)}</ul>
    </section>

    {data.withdrawals.length > 0 && <section className="panel" aria-labelledby="withdrawals">
      <h2 id="withdrawals">Withdrawn consents</h2>
      {data.withdrawals.map(item => <WithdrawalRow key={item.consentId} item={item} follows={data.followsConsent} today={data.today} busy={busy}
        open={open} toggle={toggle}
        onSubmit={content => save(`/withdrawals/${encodeURIComponent(item.consentId)}`, content, () => content, 'The follow-up was recorded.')} />)}
    </section>}
  </>;
}

function ReviewRow({ review, records, today, earliest, busy, open, toggle, onSubmit }: {
  review: PlanReview; records: boolean; today: string; earliest: string; busy: boolean; open: string | null; toggle: (key: string) => void;
  onSubmit: Parameters<typeof ReviewForm>[0]['onSubmit'];
}) {
  const step = review.bookedOn === null ? 'booked' : review.heldOn === null && review.bookedOn <= today ? 'held' : null;
  const key = `review:${review.kind}`;
  const name = reviewKinds[review.kind];
  return <div data-plan-review={review.kind} data-status={review.status}>
    <h3>{name}, due {review.dueOn}</h3>
    <p><strong>{reviewStatus[review.status]}.</strong>{review.bookedOn && ` Meeting on ${review.bookedOn}.`}{review.heldOn && ` Held on ${review.heldOn}.`}</p>
    {review.steps.filter(item => item.note).map(item => <p key={item.step} className="muted">{item.note} ({item.by})</p>)}
    {records && step && <div className="action-row"><button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
      onClick={() => toggle(key)}>{step === 'booked' ? `Book the review: ${name.toLowerCase()}` : `Record that it was held: ${name.toLowerCase()}`}</button></div>}
    {records && step && open === key &&
      <ReviewForm kind={review.kind} step={step} earliest={review.bookedOn ?? earliest} today={today} busy={busy} onSubmit={onSubmit} />}
  </div>;
}

function WithdrawalRow({ item, follows, today, busy, open, toggle, onSubmit }: {
  item: Withdrawal; follows: boolean; today: string; busy: boolean; open: string | null; toggle: (key: string) => void;
  onSubmit: Parameters<typeof WithdrawalForm>[0]['onSubmit'];
}) {
  const key = `withdrawal:${item.consentId}`;
  const name = `${disciplines[item.discipline]}, ${consentPurpose(item.purpose).toLowerCase()}`;
  return <div data-withdrawal={item.consentId}>
    <h3>{name}</h3>
    <p>Withdrawn on {item.withdrawnOn}, recorded on {item.recordedOn}. Only this service is affected.</p>
    {item.followUp
      ? <p>Followed up on {item.followUp.doneOn} by {item.followUp.by}: {item.followUp.actions.map(action => withdrawalActions[action].toLowerCase()).join(', ')}. {item.followUp.note}.</p>
      : <p role="note"><strong>Follow up today.</strong> Tell the provider, stop the visits that need this consent, and tell the family what happens next.</p>}
    {follows && !item.followUp && <div className="action-row"><button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
      onClick={() => toggle(key)}>Record the follow-up: {name.toLowerCase()}</button></div>}
    {follows && !item.followUp && open === key &&
      <WithdrawalForm id={item.consentId} earliest={item.withdrawnOn} today={today} busy={busy} onSubmit={onSubmit} />}
  </div>;
}
