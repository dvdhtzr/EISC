import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { deliveryMethods, dueReason, dueText } from '../inspections';
import type { InspectionQueue, InspectionRequest, Inspections as Data } from '../inspections';
import { DeliveryForm, DisputeForm, RequestForm } from '../InspectionForms';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const allowed = (session: Session) => session.roles.some(role => ['coordinator', 'supervisor'].includes(role));

// The parent inspection requests of one case.
export default function Inspections() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return allowed(context.session)
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/inspections`;
  const [data, setData] = useState<Data | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<Data>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<Data>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The inspection requests could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied) return <PageHeading eyebrow={caseId} title="Parent inspection requests" description="You need access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const toggle = (key: string) => setOpen(open === key ? null : key);
  const button = (key: string, label: string) => <button type="button" className="secondary-button" aria-expanded={open === key}
    disabled={busy} onClick={() => toggle(key)}>{label}</button>;
  const supervisor = data.actingAs === 'supervisor';
  const pages = `/cases/${encodeURIComponent(caseId)}`;

  const request = (item: InspectionRequest) => <section className="commitment-row" key={item.id} data-inspection={item.id}
    data-inspection-status={item.status}>
    <h3>{item.scope}</h3>
    <p>Asked by {item.requestedBy}, received {item.receivedOn}. <strong>{dueText(item)}</strong></p>
    <p className="muted">{dueReason(item)}</p>
    {item.delivery && <p>Given {deliveryMethods[item.delivery.method].toLowerCase()} from the export prepared
      for parent inspection. {item.delivery.redactions ? `Withheld: ${item.delivery.redactions}.` : 'Nothing was withheld.'}</p>}
    {item.disputes.length > 0 && <ul>{item.disputes.map(dispute => <li key={dispute.id} data-dispute={dispute.id}>
      Dispute received {dispute.receivedOn}: {dispute.note}.</li>)}</ul>}
    <div className="action-row">
      {supervisor && !item.delivery && button(`delivery-${item.id}`, `Record the delivery of ${item.scope}`)}
      {button(`dispute-${item.id}`, `Record a dispute about ${item.scope}`)}
    </div>
    {supervisor && !item.delivery && open === `delivery-${item.id}` && (data.exports.length === 0
      ? <p className="muted">No export of this case was prepared for parent inspection. <Link to={`${pages}/exports`}>Prepare
        one on the exports page</Link>, with the purpose Parent inspection.</p>
      : <DeliveryForm requestId={item.id} receivedOn={item.receivedOn} data={data} busy={busy}
        onSubmit={content => save('', content, id => ({ kind: 'delivery', id, ...content }), 'The delivery was recorded. The request is closed.')} />)}
    {open === `dispute-${item.id}` && <DisputeForm requestId={item.id} receivedOn={item.receivedOn} today={data.today} busy={busy}
      onSubmit={content => save('', content, id => ({ kind: 'dispute', id, ...content }), 'The dispute was recorded.')} />}
  </section>;

  return <>
    <p className="case-breadcrumb"><Link to="/inspections">Inspection requests</Link> / {data.caseId} / <Link
      to={`${pages}/records`}>Retention and holds</Link></p>
    <PageHeading eyebrow={data.caseId} title={`Parent inspection requests for ${data.childName}`}
      description="A parent may inspect the early intervention record. Each request is due within 10 days, before any meeting or hearing, and within five working days when mediation or a hearing was asked for. Weekends do not count as working days. Agency holidays are not known to EISC, so count them yourself." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. A parent may still ask to inspect its records.</p>}
    <Panel title="Requests">
      {data.requests.length === 0 && <EmptyState message="No inspection request recorded." />}
      {data.requests.map(request)}
      <div className="action-row">{button('request', 'Record an inspection request')}</div>
      {open === 'request' && <RequestForm today={data.today} busy={busy}
        onSubmit={content => save('', content, id => ({ kind: 'request', id, ...content }), 'The request was recorded.')} />}
    </Panel>
    {!supervisor && <p className="muted">A supervisor with the case&apos;s audit export records the delivery.</p>}
  </>;
}

// The requests not yet delivered, on every case the person may record them for.
export function InspectionQueuePage() {
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [data, setData] = useState<InspectionQueue | null>(null);
  const [error, setError] = useState('');
  const load = useCallback(async () => {
    try {
      setData(await browserRequest<InspectionQueue>('/api/workspace/inspections'));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('The inspection requests could not be loaded.');
    }
  }, [onSessionExpired]);
  useEffect(() => { void load(); }, [load]);
  if (!allowed(session)) return <ErrorState message="Coordinator or supervisor access required." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;
  return <>
    <PageHeading eyebrow="RECORDS" title="Inspection requests"
      description="Parent requests to inspect a record that are not yet delivered, the soonest due first. Record a new request on the case." />
    <Panel title="Waiting for delivery">
      {data.requests.length === 0 && <EmptyState message="No inspection request is waiting." />}
      {data.requests.length > 0 && <ul>{data.requests.map(item => <li key={item.id} data-inspection={item.id}
        data-inspection-status={item.status}>
        <Link to={`/cases/${encodeURIComponent(item.caseId)}/inspections`}>Case {item.caseId}: {item.scope}</Link>. {dueText(item)}
      </li>)}</ul>}
    </Panel>
  </>;
}
