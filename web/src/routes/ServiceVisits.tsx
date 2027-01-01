import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { disciplines } from '../plan';
import { documentState, leaveStatus, modeLabels } from '../serviceVisits';
import type { DeliveredVisit, ServiceVisits as Visits, VisitService } from '../serviceVisits';
import { CaregiverLogForm, DeliveredForm, WithdrawForm } from '../DeliveredVisitForms';
import { LeaveForm, MakeUpForm, MissedForm, ResumedForm, StartForm } from '../ServiceVisitForms';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Save = ReturnType<typeof useCaseSaves<Visits>>['save'];

export default function ServiceVisits() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/service-visits`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<Visits | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<Visits>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<Visits>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The service starts and visits could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied || data?.hasAccess === false) return <PageHeading eyebrow={caseId} title="Service starts and visits" description="You need access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const toggle = (key: string) => setOpen(open === key ? null : key);
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case</Link></>} / Service starts and visits</p>
    <PageHeading eyebrow={data.caseId} title={`Service starts and visits of ${data.childName}`}
      description="For each service: its first visit, the start-status form, delivered visits, provider leave, missed visits and the visit that made up each one." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its records can be read and not added.</p>}
    {data.services.length === 0 && <p>The current plan has no services yet.</p>}
    {data.services.map(service => <ServicePanel key={service.id} service={service} data={data} busy={busy} open={open} toggle={toggle} save={save} />)}
  </>;
}

function ServicePanel({ service, data, busy, open, toggle, save }: {
  service: VisitService; data: Visits; busy: boolean; open: string | null; toggle: (key: string) => void; save: Save;
}) {
  const name = disciplines[service.discipline];
  const lower = name.toLowerCase();
  const key = (action: string) => `${action}:${service.id}`;
  const earliest = '2000-01-01';
  const filed = service.startSteps.find(item => item.step === 'filed');
  const drafted = service.startSteps.find(item => item.step === 'draft');
  const next = service.startStatus === 'none' ? 'draft' : service.startStatus === 'draft' && service.canFile ? 'filed' : null;
  const button = (action: string, label: string) => <button type="button" className="secondary-button" aria-expanded={open === key(action)} disabled={busy}
    onClick={() => toggle(key(action))}>{label}: {lower}</button>;
  const outstanding = service.missed - service.madeUp;
  return <section className="panel" data-visit-service={service.id} aria-labelledby={`service-${service.id}`}>
    <h2 id={`service-${service.id}`}>{name}</h2>
    <p>{service.firstVisitOn ? <>First completed visit on <strong>{service.firstVisitOn}</strong>, verified from the attendance record.</>
      : <><strong>No completed visit on file.</strong> The start-status form can be drafted, not filed.</>}</p>

    <h3>Start-status form</h3>
    <p data-start-status={service.startStatus}>{filed ? <><strong>Filed</strong> on {filed.occurredOn}, receipt {filed.reference}.</>
      : drafted ? <><strong>Draft only, not filed.</strong> Drafted on {drafted.occurredOn}.</> : 'Not drafted yet.'}</p>
    {data.records && next && <div className="action-row">{button('start', next === 'draft' ? 'Record the draft' : 'Record the filing')}</div>}
    {data.records && next && open === key('start') && <StartForm serviceId={service.id} step={next}
      earliest={next === 'filed' ? (service.firstVisitOn ?? earliest) : earliest} today={data.today} busy={busy}
      onSubmit={content => save('/start-status', content, id => ({ id, ...content }),
        content.step === 'draft' ? 'The draft was recorded. It is not filed.' : 'The filing and its receipt were recorded.')} />}

    <h3>Delivered visits</h3>
    <p className="muted">Recorded from the provider's signed session note. A parent's report is kept as the parent's and is never billed.</p>
    {service.delivered.length === 0 ? <p>No delivered visit recorded.</p>
      : <ul>{service.delivered.map(visit => <Delivered key={visit.id} visit={visit} data={data} busy={busy} open={open} toggle={toggle} save={save} />)}</ul>}
    {data.records && <div className="action-row">{button('delivered', 'Record a delivered visit')}</div>}
    {data.records && open === key('delivered') && <DeliveredForm serviceId={service.id} earliest={earliest} today={data.today} busy={busy}
      providers={data.providers.filter(p => p.discipline === service.discipline)} documents={data.documents}
      onSubmit={content => save('/delivered', content, id => ({ id, ...content }),
        content.source === 'parent' ? "The parent's report was recorded. It is not billed." : 'The visit was recorded.')} />}

    <h3>Provider leave</h3>
    {service.leave.length === 0 ? <p>No leave announced.</p> : <ul>{service.leave.map(item => <li key={item.id} data-leave={item.status}>
      {item.provider}, from {item.startsOn}{item.endsOn && ` to ${item.endsOn}`}. {leaveStatus[item.status]} {item.note}.</li>)}</ul>}
    {data.records && <div className="action-row">{button('leave', 'Record provider leave')}</div>}
    {data.records && open === key('leave') && <LeaveForm serviceId={service.id} earliest={earliest} busy={busy}
      onSubmit={content => save('/leave', content, id => ({ id, ...content }), 'The leave was recorded.')} />}

    <h3>Missed and make-up visits</h3>
    <p data-missed={service.missed} data-made-up={service.madeUp}>{service.missed} missed, {service.madeUp} made up.
      {outstanding > 0 && ` ${outstanding} still to make up.`}</p>
    {service.visits.length > 0 && <ul>{service.visits.map(visit => <li key={visit.id} data-missed-visit={visit.id}>
      Missed on {visit.missedOn}: {visit.reason}.{' '}
      {visit.makeUp ? `Made up on ${visit.makeUp.heldOn} (${visit.makeUp.reference}).` : 'Not made up.'}
      {data.records && !visit.makeUp && <>
        {' '}<button type="button" className="secondary-button" aria-expanded={open === `make-up:${visit.id}`} disabled={busy}
          onClick={() => toggle(`make-up:${visit.id}`)}>Record the make-up visit: {lower}, {visit.missedOn}</button>
        {open === `make-up:${visit.id}` && <MakeUpForm missedId={visit.id} earliest={visit.missedOn} today={data.today} busy={busy}
          onSubmit={content => save(`/missed/${visit.id}/make-up`, content, () => content, 'The make-up visit was recorded.')} />}
      </>}
    </li>)}</ul>}
    {service.resumptions.length > 0 && <ul>{service.resumptions.map(item => <li key={`${item.resumedOn}:${item.at}`}>
      Resumed on {item.resumedOn}, reported by {item.reportedBy}: {item.note}. This makes up no missed visit.</li>)}</ul>}
    {data.records && <div className="action-row">
      {button('missed', 'Record a missed visit')}
      {button('resumed', 'Record that it resumed')}
    </div>}
    {data.records && open === key('missed') && <MissedForm serviceId={service.id} earliest={earliest} today={data.today} busy={busy}
      onSubmit={content => save('/missed', content, id => ({ id, ...content }), 'The missed visit was recorded.')} />}
    {data.records && open === key('resumed') && <ResumedForm serviceId={service.id} earliest={earliest} today={data.today} busy={busy}
      onSubmit={content => save('/resumptions', content, id => ({ id, ...content }), 'The resumption was recorded. Missed visits stay missed until each is made up.')} />}
  </section>;
}

function Delivered({ visit, data, busy, open, toggle, save }: {
  visit: DeliveredVisit; data: Visits; busy: boolean; open: string | null; toggle: (key: string) => void; save: Save;
}) {
  const time = visit.startsAt && new Date(visit.startsAt).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  const action = (kind: string, label: string) => <button type="button" className="secondary-button" aria-expanded={open === `${kind}:${visit.id}`}
    disabled={busy} onClick={() => toggle(`${kind}:${visit.id}`)}>{label}, {visit.visitedOn}</button>;
  const canChange = data.records && !visit.void;
  return <li data-delivered-visit={visit.id} data-source={visit.source}>
    {visit.source === 'parent'
      ? <>{visit.visitedOn}: reported by {visit.reportedBy}: {visit.note}. <strong>A parent's report. It is not billed.</strong></>
      : <>{visit.visitedOn} at {time}, {visit.minutes} minutes, {modeLabels[visit.mode ?? 'home'].toLowerCase()}, by {visit.provider?.name}.{' '}
        Session note: {visit.sessionNote && documentState(visit.sessionNote, 'session_note')}.{' '}
        {visit.caregiverLog ? `Caregiver log: ${documentState(visit.caregiverLog, 'caregiver_log')}.` : 'No caregiver log.'}
        {visit.progress && ` Progress: ${visit.progress}.`}</>}
    {visit.void && <> <strong>Withdrawn:</strong> {visit.void.reason}.</>}
    {canChange && <div className="action-row">
      {visit.source === 'session_note' && !visit.caregiverLog && action('log', 'Add the caregiver log')}
      {action('withdraw', 'Withdraw the visit')}
    </div>}
    {canChange && open === `log:${visit.id}` && <CaregiverLogForm visitId={visit.id} documents={data.documents} busy={busy}
      onSubmit={content => save(`/delivered/${visit.id}/caregiver-log`, content, () => content, 'The caregiver log was added.')} />}
    {canChange && open === `withdraw:${visit.id}` && <WithdrawForm visitId={visit.id} busy={busy}
      onSubmit={content => save(`/delivered/${visit.id}/withdrawal`, content, () => content, 'The visit was withdrawn. It stays on record.')} />}
  </li>;
}
