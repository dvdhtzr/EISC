import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { DeliveryForm, EventForm } from '../SubmissionForms';
import { actions, methods, steps } from '../submission';
import type { SubmittedReport, Submission as SubmissionData, SubmissionStep } from '../submission';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();

export default function Submission() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['evaluator', 'coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Evaluator, coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/submission`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<SubmissionData | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const { busy, error, notice, setError, save } = useCaseSaves<SubmissionData>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<SubmissionData>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the evaluation of this case.' : 'The submission could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const back = session.roles.includes('evaluator') ? ['evaluation', 'Evaluation']
    : session.roles.includes('coordinator') ? ['coordinator', 'Case'] : ['packet', 'Evaluation packet'];

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={`${pages}/${back[0]}`}>{back[1]}</Link> / Submission and delivery</p>
    <PageHeading eyebrow={data.caseId} title={`Submission and delivery of ${data.childName}`}
      description="Record what happened to each version of the report. EISC sends nothing. You submit and deliver in the official systems." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its submission can be read and not changed.</p>}
    <p role="status" data-open-deliveries>{data.openDeliveries === 0 ? 'Every verified version reached the parent.'
      : `${data.openDeliveries} verified ${data.openDeliveries === 1 ? 'version has' : 'versions have'} not reached the parent yet.`}</p>

    {data.reports.length === 0 && <p>No report is filed yet. File it in the <Link to={`${pages}/packet`}>evaluation packet</Link>.</p>}
    {data.reports.map((report, index) => <ReportPanel key={report.documentId} report={report} version={data.reports.length - index}
      records={data.records} busy={busy} open={open} setOpen={setOpen} findingsPath={`${pages}/findings`}
      onEvent={content => save('/events', content, () => ({ documentId: report.documentId, ...content }), `${steps[content.event]}: recorded.`)}
      onDelivery={content => save('/delivery', content, () => ({ documentId: report.documentId, ...content }),
        content.step === 'sent' ? 'The delivery was recorded.' : 'The receipt was recorded.')} />)}
  </>;
}

function ReportPanel({ report, version, records, busy, open, setOpen, findingsPath, onEvent, onDelivery }: {
  report: SubmittedReport; version: number; records: boolean; busy: boolean; open: string | null; setOpen: (value: string | null) => void;
  findingsPath: string;
  onEvent: (content: { event: SubmissionStep; occurredOn: string; reference: string; note: string | null }) => void;
  onDelivery: Parameters<typeof DeliveryForm>[0]['onSubmit'];
}) {
  const earliest = new Date(report.filedAt).toLocaleDateString('en-CA');
  const name = `report version ${version}`;
  const toggle = (key: string) => setOpen(open === key ? null : key);
  const { sent, received } = report.delivery;
  const deliveryStep = !sent ? 'sent' : !received ? 'received' : null;

  return <section className="panel" data-report-version={version} aria-labelledby={`version-${report.documentId}`}>
    <h2 id={`version-${report.documentId}`}>Report version {version}{report.current ? '' : ' (replaced)'}</h2>
    <p className="muted">Filed {time(report.filedAt)}.</p>
    {report.status === 'waiting' && <p>A supervisor must verify this version first.</p>}
    {report.status === 'rejected' && <p>Not usable. A supervisor rejected it.</p>}
    {report.status === 'verified' && !report.ready && report.current &&
      <p>Before submitting, the supervisor records the <Link to={findingsPath}>conclusion of the team</Link> for this version.</p>}

    {report.events.length > 0 && <ol>{report.events.map(item => <li key={item.event}>
      <strong>{steps[item.event]}</strong> on {item.occurredOn}, reference {item.reference}.{item.note && ` ${item.note}`}
      <span className="muted"> Recorded by {item.by}.</span></li>)}</ol>}
    {records && report.next.length > 0 && <div className="action-row">{report.next.map(step =>
      <button key={step} type="button" className="secondary-button" aria-expanded={open === `${step}:${report.documentId}`}
        onClick={() => toggle(`${step}:${report.documentId}`)}>{actions[step]}: {name}</button>)}</div>}
    {report.next.map(step => open === `${step}:${report.documentId}` &&
      <EventForm key={step} id={report.documentId} step={step} busy={busy} earliest={earliest} onSubmit={onEvent} />)}

    {report.status === 'verified' && <>
      <h3>Delivery to the parent</h3>
      {sent && <p>Sent on {sent.occurredOn} to {sent.recipient}, {methods[sent.method ?? 'mail'].toLowerCase()}. {sent.note}</p>}
      {received && <p>Received on {received.occurredOn}. {received.note}</p>}
      {report.deliveryOpen && <p role="note"><strong>Open:</strong> the parent has not confirmed receiving this version.</p>}
      {records && deliveryStep && <>
        <div className="action-row"><button type="button" className="secondary-button" aria-expanded={open === `delivery:${report.documentId}`}
          onClick={() => toggle(`delivery:${report.documentId}`)}>{deliveryStep === 'sent' ? 'Record sending' : 'Record the receipt'}: {name}</button></div>
        {open === `delivery:${report.documentId}` &&
          <DeliveryForm id={report.documentId} step={deliveryStep} busy={busy} earliest={earliest} onSubmit={onDelivery} />}
      </>}
    </>}
  </section>;
}
