import { useCallback, useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { OfficialForm, RequestForm, StepForm } from '../ChangeForms';
import { SupplementalAuthorizationForm, SupplementalEventForm } from '../SupplementalForms';
import { actions, kinds, steps, supplementalEvents, waiting } from '../changes';
import type { ChangeDocument, ChangeRequest, OfficialChange, PlanChanges, SupplementalEvaluation, SupplementalEventKind } from '../changes';
import { originalName } from '../documents';
import { OriginalDecisionForm } from '../OriginalDecisionForm';
import { disciplines, places } from '../plan';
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
  const { busy, error, notice, setError, run, save } = useCaseSaves<PlanChanges>(root, session, onSessionExpired, saved => {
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

  const openOriginal = (document: ChangeDocument) => void run(async () => {
    await downloadFile(`/api/workspace/cases/${encodeURIComponent(caseId)}/documents/${document.id}/original`, originalName(document));
    setData(await browserRequest<PlanChanges>(root));
  }, `The original was downloaded as ${originalName(document)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  if (denied || data?.hasAccess === false) return <PageHeading eyebrow={caseId} title="Plan changes" description="You need access to the plan of this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const back = session.roles.includes('coordinator') ? ['coordinator', 'Case'] : ['plan', 'Family plan'];
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={`${pages}/${back[0]}`}>{back[1]}</Link> / Plan changes</p>
    <PageHeading eyebrow={data.caseId} title={`Plan changes of ${data.childName}`}
      description="Record what the family or a provider asks for, where it was sent and what was decided. The plan and its authorizations change only when an approved official change is put in effect."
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

    {data.billingFlags.length > 0 && <section className="panel" aria-labelledby="billing-flags">
      <h2 id="billing-flags">Claims to check again</h2>
      <p className="muted">These claims are dated on or after the date a change took effect, and were made with the earlier authorization.</p>
      <ul>{data.billingFlags.map(flag => <li key={flag.lineId} data-billing-flag={flag.lineId}>Claim {flag.lineId} for {flag.serviceDate}.</li>)}</ul>
    </section>}

    {data.requests.length === 0 && <p>No change was asked for.</p>}
    {data.requests.map(request => <RequestPanel key={request.id} request={request} today={data.today} busy={busy} open={open} setOpen={setOpen}
      onStep={content => save(`/requests/${request.id}/steps`, content, () => content, `${steps[content.step]}: recorded.`)}>
      <Official request={request} data={data} busy={busy} open={open} setOpen={setOpen} openOriginal={openOriginal}
        onEnter={content => save(`/requests/${request.id}/official`, content, id => ({ id, ...content }), 'The official change was entered. A supervisor compares it next.')}
        onReview={fields => save(`/requests/${request.id}/official/review`, fields, id => ({ id, ...fields }), fields.decision === 'approved'
          ? 'The official change is approved. It is put in effect on or after its date.' : 'The official change was rejected. The coordinator can enter it again.')}
        onEffect={() => save(`/requests/${request.id}/official/effect`, {}, () => ({}), 'The change is in effect. The plan has a new version.')} />
      {request.supplemental && <Supplemental request={request} evaluation={request.supplemental} data={data} busy={busy} open={open} setOpen={setOpen}
        openOriginal={openOriginal}
        onEnter={content => save(`/requests/${request.id}/supplemental/authorization`, content, id => ({ id, ...content }),
          'The authorization was entered. A supervisor compares it with the letter next.')}
        onReview={fields => save(`/requests/${request.id}/supplemental/authorization/review`, fields, id => ({ id, ...fields }), fields.decision === 'approved'
          ? 'The authorization is approved. The 30 days of the evaluation start from its date.' : 'The authorization was rejected. The coordinator can enter it again.')}
        onEvent={content => save(`/requests/${request.id}/supplemental/events`, content, id => ({ id, ...content }), `${supplementalEvents[content.kind].done}: recorded.`)} />}
    </RequestPanel>)}
  </>;
}

function RequestPanel({ request, today, busy, open, setOpen, onStep, children }: {
  request: ChangeRequest; today: string; busy: boolean; open: string | null; setOpen: (value: string | null) => void;
  onStep: Parameters<typeof StepForm>[0]['onSubmit']; children: ReactNode;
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
    {children}
  </section>;
}

function Official({ request, data, busy, open, setOpen, openOriginal, onEnter, onReview, onEffect }: {
  request: ChangeRequest; data: PlanChanges; busy: boolean; open: string | null; setOpen: (value: string | null) => void;
  openOriginal: (document: ChangeDocument) => void; onEnter: Parameters<typeof OfficialForm>[0]['onSubmit'];
  onReview: Parameters<typeof OriginalDecisionForm>[0]['onSubmit']; onEffect: () => void;
}) {
  const name = `${kinds[request.kind].toLowerCase()}, ${disciplines[request.discipline].toLowerCase()}`;
  const official = request.official;
  const key = `official:${request.id}`;
  return <>
    {official && <OfficialSummary request={request} official={official} busy={busy} openOriginal={openOriginal} />}
    {official?.canReview && <OriginalDecisionForm id={official.id} busy={busy}
      opened={official.planDocument.openedByMe && official.authorizationDocument.openedByMe}
      approve="Approve: the plan, authorization, request and consent agree" reject="Reject: something differs" onSubmit={onReview} />}
    {official?.canPutInEffect && <div className="action-row"><button type="button" className="primary-button" disabled={busy}
      onClick={onEffect}>Put the change in effect: {name}</button></div>}
    {request.canEnterOfficial && <div className="action-row"><button type="button" className="secondary-button" aria-expanded={open === key}
      onClick={() => setOpen(open === key ? null : key)}>Enter the official change: {name}</button></div>}
    {request.canEnterOfficial && open === key && <OfficialForm id={request.id} request={request} documents={data.documents} busy={busy}
      service={data.services.find(item => item.id === request.serviceId)} onSubmit={onEnter} />}
  </>;
}

function Supplemental({ request, evaluation, data, busy, open, setOpen, openOriginal, onEnter, onReview, onEvent }: {
  request: ChangeRequest; evaluation: SupplementalEvaluation; data: PlanChanges; busy: boolean; open: string | null;
  setOpen: (value: string | null) => void; openOriginal: (document: ChangeDocument) => void;
  onEnter: Parameters<typeof SupplementalAuthorizationForm>[0]['onSubmit']; onReview: Parameters<typeof OriginalDecisionForm>[0]['onSubmit'];
  onEvent: Parameters<typeof SupplementalEventForm>[0]['onSubmit'];
}) {
  const name = disciplines[request.discipline].toLowerCase();
  const authorization = evaluation.authorization;
  const done = new Set(evaluation.events.map(item => item.kind));
  const next: SupplementalEventKind[] = !evaluation.canRecord ? [] : [
    ...(done.has('justification') ? [] : ['justification' as const]),
    ...(evaluation.clockStarted && !done.has('appointment') ? ['appointment' as const] : []),
    ...(done.has('appointment') && !done.has('completed') ? ['completed' as const] : [])];
  const earliest = (kind: SupplementalEventKind) =>
    kind === 'appointment' ? evaluation.authorizedOn ?? request.askedOn : kind === 'completed' ? evaluation.appointmentOn ?? request.askedOn : request.askedOn;
  return <div data-supplemental={request.id}>
    <h3>Supplemental evaluation</h3>
    <p>{evaluation.clockStarted
      ? <><strong>Due {evaluation.dueOn}.</strong> Authorized on {evaluation.authorizedOn}; it is done within 30 days of that date.</>
      : <><strong>No due date yet.</strong> The 30 days start only from the date of an approved authorization. The request, a prescription or a justification do not start them.</>}</p>
    {evaluation.events.length > 0 && <ul>{evaluation.events.map(item => <li key={item.kind}>
      <strong>{supplementalEvents[item.kind].done}</strong> on {item.occurredOn}: {item.detail}.<span className="muted"> Recorded by {item.by}.</span></li>)}</ul>}
    {authorization && <div data-supplemental-authorization={authorization.id}>
      <p>Authorization {authorization.number} of {authorization.authorizedOn}: {authorization.status === 'pending' ? 'waiting for a supervisor' : authorization.status}.
        {' '}Entered by {authorization.enteredBy}.</p>
      <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
        aria-label={`Open original of ${authorization.document.label}`} onClick={() => openOriginal(authorization.document)}>
        Open original of {authorization.document.label}</button></div>
      {authorization.review && <p>{authorization.review.decision === 'approved' ? 'Approved' : 'Rejected'} by {authorization.review.by}: {authorization.review.finding}</p>}
      {authorization.canReview && <OriginalDecisionForm id={authorization.id} busy={busy} opened={authorization.document.openedByMe}
        approve="Approve: the letter authorizes this evaluation on that date" reject="Reject: something differs" onSubmit={onReview} />}
    </div>}
    {evaluation.canEnterAuthorization && <div className="action-row"><button type="button" className="secondary-button"
      aria-expanded={open === `supplemental:${request.id}`} onClick={() => setOpen(open === `supplemental:${request.id}` ? null : `supplemental:${request.id}`)}>
      Enter the authorization: {name}</button></div>}
    {evaluation.canEnterAuthorization && open === `supplemental:${request.id}` &&
      <SupplementalAuthorizationForm request={request} documents={data.documents} today={data.today} busy={busy} onSubmit={onEnter} />}
    {next.length > 0 && <div className="action-row">{next.map(kind => <button key={kind} type="button" className="secondary-button"
      aria-expanded={open === `${kind}:${request.id}`} onClick={() => setOpen(open === `${kind}:${request.id}` ? null : `${kind}:${request.id}`)}>
      {supplementalEvents[kind].label}: {name}</button>)}</div>}
    {next.map(kind => open === `${kind}:${request.id}` && <SupplementalEventForm key={kind} request={request} kind={kind} earliest={earliest(kind)}
      today={data.today} busy={busy} onSubmit={onEvent} />)}
  </div>;
}

function OfficialSummary({ request, official, busy, openOriginal }: {
  request: ChangeRequest; official: OfficialChange; busy: boolean; openOriginal: (document: ChangeDocument) => void;
}) {
  const differs = [
    official.effectiveOn !== request.wantedFrom && `It takes effect on ${official.effectiveOn}; the family asked from ${request.wantedFrom}.`,
    request.weeklyVisits !== null && official.weeklyVisits !== request.weeklyVisits &&
      `It has ${official.weeklyVisits} visits a week; the family asked for ${request.weeklyVisits}.`,
    official.consent === 'missing' && 'The family has no signed consent for this service that counts today.'
  ].filter((item): item is string => Boolean(item));
  return <div data-official-change={official.id}>
    <h3>Official change: {official.status === 'pending' ? 'waiting for a supervisor' : official.status}</h3>
    <p>From {official.effectiveOn}: {official.frequency} ({official.weeklyVisits} a week), {official.minutes} minutes, {(places[official.mode as keyof typeof places] ?? official.mode).toLowerCase()}{official.location === official.mode ? '' : ` (${official.location})`}.
      {' '}Authorized to {official.authorizationEndsOn}, {official.authorizationUnits} units. Entered by {official.enteredBy}.</p>
    {differs.length > 0 ? <ul className="attention-list">{differs.map(item => <li key={item}>{item}</li>)}</ul>
      : <p className="muted">It matches the request, and the signed consent counts.</p>}
    <div className="action-row">{[official.planDocument, official.authorizationDocument].map(document =>
      <button key={document.id} type="button" className="secondary-button" disabled={busy} aria-label={`Open original of ${document.label}`}
        onClick={() => openOriginal(document)}>Open original of {document.label}</button>)}</div>
    {official.review && <p>{official.review.decision === 'approved' ? 'Approved' : 'Rejected'} by {official.review.by}: {official.review.finding}</p>}
    {official.effect && <p>In effect: plan version {official.effect.planVersion}, authorization version {official.effect.authorizationVersion}. Put in effect by {official.effect.by}.</p>}
  </div>;
}
