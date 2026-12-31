import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { RequestForm, StepForm } from '../ChangeForms';
import { actions, kinds, steps, waiting } from '../changes';
import type { ChangeRequest, PlanChanges } from '../changes';
import { disciplines } from '../plan';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

export default function Changes() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/changes`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<PlanChanges | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<PlanChanges>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<PlanChanges>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The plan changes could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied || data?.hasAccess === false) return <PageHeading eyebrow={caseId} title="Plan changes" description="You need access to the plan of this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const back = session.roles.includes('coordinator') ? ['coordinator', 'Case'] : ['plan', 'Family plan'];
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={`${pages}/${back[0]}`}>{back[1]}</Link> / Plan changes</p>
    <PageHeading eyebrow={data.caseId} title={`Plan changes of ${data.childName}`}
      description="Record what the family or a provider asks for, where it was sent and what was decided. The plan and its authorizations stay as they are."
      actions={data.records && data.plan && open !== 'request'
        ? <button type="button" className="primary-button" disabled={busy} onClick={() => setOpen('request')}>Record a change request</button> : undefined} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its changes can be read and not added.</p>}

    {data.plan
      ? <section className="panel" aria-labelledby="current-plan">
        <h2 id="current-plan">Current plan, version {data.plan.version}</h2>
        <p className="muted">In effect from {data.plan.effectiveFrom}{data.plan.effectiveTo ? ` to ${data.plan.effectiveTo}` : ''}.</p>
        <ul>{data.services.map(service => <li key={service.id}>
          <strong>{disciplines[service.discipline]}</strong>: {service.frequency}, {service.minutes} minutes.{' '}
          {service.authorization
            ? `Authorized ${service.authorization.startsOn} to ${service.authorization.endsOn}, ${service.authorization.units} units.`
            : 'No authorization yet.'}
        </li>)}</ul>
      </section>
      : <p>This case has no approved plan yet. Enter it on the <Link to={`${pages}/plan`}>family plan</Link> first.</p>}

    {open === 'request' && data.plan &&
      <section className="panel" aria-labelledby="new-request"><h2 id="new-request">Change request</h2>
        <RequestForm services={data.services} today={data.today} busy={busy} onCancel={() => setOpen(null)}
          onSubmit={content => save('/requests', content, id => ({ id, ...content }), 'The change request was recorded.')} />
      </section>}

    {data.requests.length === 0 && <p>No change was asked for.</p>}
    {data.requests.map(request => <RequestPanel key={request.id} request={request} today={data.today} busy={busy} open={open} setOpen={setOpen}
      onStep={content => save(`/requests/${request.id}/steps`, content, () => content, `${steps[content.step]}: recorded.`)} />)}
  </>;
}

function RequestPanel({ request, today, busy, open, setOpen, onStep }: {
  request: ChangeRequest; today: string; busy: boolean; open: string | null; setOpen: (value: string | null) => void;
  onStep: Parameters<typeof StepForm>[0]['onSubmit'];
}) {
  const name = `${kinds[request.kind].toLowerCase()}, ${disciplines[request.discipline].toLowerCase()}`;
  return <section className="panel" data-change-request={request.id} aria-labelledby={`request-${request.id}`}>
    <h2 id={`request-${request.id}`}>{kinds[request.kind]}: {disciplines[request.discipline]}</h2>
    <p>{request.askedBy} asked on {request.askedOn}: {request.requested}{request.weeklyVisits !== null && ` (${request.weeklyVisits} a week)`}, from {request.wantedFrom}.</p>
    <p className="muted">Why: {request.reason}. Now: {request.currentDelivery}. What matters to the family: {request.familyPriority}.</p>
    {request.waitingFor && <p role="note"><strong>{steps[request.status as keyof typeof steps] ?? 'Requested'}.</strong> {waiting[request.waitingFor]}</p>}
    {request.steps.length > 0 && <ol>{request.steps.map(item => <li key={item.step}>
      <strong>{steps[item.step]}</strong> on {item.occurredOn}{item.reference && `, reference ${item.reference}`}.{item.note && ` ${item.note}.`}
      {item.rightsFollowUp && ` Rights follow-up: ${item.rightsFollowUp}.`}<span className="muted"> Recorded by {item.by}.</span></li>)}</ol>}
    {request.next.length > 0 && <div className="action-row">{request.next.map(step =>
      <button key={step} type="button" className="secondary-button" aria-expanded={open === `${step}:${request.id}`}
        onClick={() => setOpen(open === `${step}:${request.id}` ? null : `${step}:${request.id}`)}>{actions[step]}: {name}</button>)}</div>}
    {request.next.map(step => open === `${step}:${request.id}` &&
      <StepForm key={step} id={request.id} step={step} earliest={request.askedOn} today={today} busy={busy} onSubmit={onStep} />)}
  </section>;
}
