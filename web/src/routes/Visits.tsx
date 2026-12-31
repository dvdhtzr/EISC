import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { domains } from '../findings';
import { packetLabels } from '../packet';
import type { PacketKind } from '../packet';
import { CancelVisitForm, CompleteVisitForm, PlanVisitForm, ReportDetailsForm } from '../VisitForms';
import { cancellers, flagLabels, places, states } from '../visits';
import type { Flag, Report, Visit, Visits as VisitsData } from '../visits';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();
const label = (kind: string) => packetLabels[kind as PacketKind] ?? kind;

export default function Visits() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['evaluator', 'coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Evaluator, coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/visits`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<VisitsData | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const { busy, error, notice, setError, save } = useCaseSaves<VisitsData>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<VisitsData>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the evaluation of this case.' : 'The visits could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const back = session.roles.includes('evaluator') ? ['evaluation', 'Evaluation']
    : session.roles.includes('coordinator') ? ['coordinator', 'Case'] : ['packet', 'Evaluation packet'];
  const { counts } = data;

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={`${pages}/${back[0]}`}>{back[1]}</Link> / Visits and reports</p>
    <PageHeading eyebrow={data.caseId} title={`Visits and reports of ${data.childName}`}
      description="Planned, cancelled and completed visits are kept apart. Where reports disagree, EISC names each one and corrects none." />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its visits and reports can be read and not changed.</p>}

    <section className="panel" aria-labelledby="visits-heading">
      <h2 id="visits-heading">Visits</h2>
      <p role="status" data-visit-counts>
        {counts.planned} planned · {counts.completed} completed · {counts.cancelled} cancelled · {counts.uncertain} uncertain</p>
      {counts.uncertain > 0 && <p className="muted">An uncertain visit began and nobody recorded what happened. It counts neither as completed nor as
        cancelled.</p>}
      {data.plans && <PlanVisitForm evaluators={data.evaluators} busy={busy}
        onSubmit={content => save('', content, id => ({ id, ...content }), 'The visit was planned.')} />}
      {data.visits.length === 0 && <p>No visit is planned yet.</p>}
      {data.visits.map(visit => <VisitRow key={visit.id} visit={visit} open={open} setOpen={setOpen} busy={busy}
        onCancel={content => save(`/${visit.id}/cancel`, content, () => content, 'The cancellation was recorded.')}
        onComplete={content => save(`/${visit.id}/complete`, content, () => content, 'The visit was recorded as completed.')} />)}
    </section>

    {data.flags && <section className="panel" aria-labelledby="flags-heading">
      <h2 id="flags-heading">Where the reports disagree</h2>
      {data.flags.length === 0 ? <p>No disagreement in the details that were typed in.</p>
        : <>
          <p className="muted">EISC changes none of the reports. A correction is a new version of the report, filed in the{' '}
            <Link to={`${pages}/packet`}>evaluation packet</Link>.</p>
          {data.flags.map(flag => <FlagRow key={`${flag.kind}:${flag.subject ?? ''}`} flag={flag} />)}
        </>}
    </section>}

    {data.reports && <section className="panel" aria-labelledby="reports-heading">
      <h2 id="reports-heading">Report details</h2>
      {data.reports.length === 0 && <p>No report is filed yet. File it in the <Link to={`${pages}/packet`}>evaluation packet</Link>.</p>}
      {data.reports.map(report => <ReportRow key={report.documentId} report={report} busy={busy}
        onSubmit={content => save('/report-details', content, () => ({ documentId: report.documentId, ...content }), 'The report details were saved.')} />)}
    </section>}
  </>;
}

function VisitRow({ visit, open, setOpen, busy, onCancel, onComplete }: {
  visit: Visit; open: string | null; setOpen: (value: string | null) => void; busy: boolean;
  onCancel: (content: { cancelledBy: string; reason: string }) => void; onComplete: (content: { note: string }) => void;
}) {
  const what = `${time(visit.start)}, ${visit.minutes} minutes`;
  return <article className="commitment-row" data-visit={visit.id}>
    <h3>{what}</h3>
    <p><strong>{states[visit.state]}.</strong> {places[visit.place]}, with {visit.evaluatorId}. Planned by {visit.plannedBy}.</p>
    {visit.outcome && <p className="muted">
      {visit.outcome.cancelledBy && `Cancelled by ${cancellers[visit.outcome.cancelledBy].toLowerCase()}. `}
      Recorded by {visit.outcome.by}, {time(visit.outcome.at)}: {visit.outcome.note}</p>}
    <div className="action-row">
      {visit.canComplete && <button type="button" className="secondary-button" aria-expanded={open === `complete:${visit.id}`}
        onClick={() => setOpen(open === `complete:${visit.id}` ? null : `complete:${visit.id}`)}>Took place: {what}</button>}
      {visit.canCancel && <button type="button" className="secondary-button" aria-expanded={open === `cancel:${visit.id}`}
        onClick={() => setOpen(open === `cancel:${visit.id}` ? null : `cancel:${visit.id}`)}>Cancelled: {what}</button>}
    </div>
    {open === `complete:${visit.id}` && <CompleteVisitForm id={visit.id} busy={busy} onSubmit={onComplete} />}
    {open === `cancel:${visit.id}` && <CancelVisitForm id={visit.id} busy={busy} onSubmit={onCancel} />}
  </article>;
}

function FlagRow({ flag }: { flag: Flag }) {
  const subject = flag.kind === 'instrument' ? domains[flag.subject ?? ''] ?? flag.subject : flag.subject;
  return <article className="commitment-row" data-flag={flag.kind}>
    <h3>{flagLabels[flag.kind]}{subject && `: ${subject}`}</h3>
    <ul>{flag.documents.map(document => <li key={document.id}><strong>{label(document.kind)}:</strong> {document.value}</li>)}</ul>
  </article>;
}

function ReportRow({ report, busy, onSubmit }: {
  report: Report; busy: boolean; onSubmit: Parameters<typeof ReportDetailsForm>[0]['onSubmit'];
}) {
  const { details } = report;
  return <article className="commitment-row" data-report={report.documentId}>
    <h3>{label(report.kind)}, filed {time(report.filedAt)}</h3>
    {report.status === 'rejected' && <p>Not usable. A supervisor rejected it.</p>}
    {details && <>
      <p>{details.childName}, born {details.birthDate}. Evaluated on {details.evaluatedOn}
        {details.ageMonths !== null && `, at ${details.ageMonths} months`}.</p>
      {details.measurements.length > 0 && <ul>{details.measurements.map(row =>
        <li key={`${row.domain}:${row.instrument}`}>{domains[row.domain]}: {row.instrument}, in {row.unit}</li>)}</ul>}
      <p className="muted">Typed in by {details.by}, {time(details.at)}.</p>
    </>}
    {!details && report.status !== 'rejected' && (report.canEnter
      ? <ReportDetailsForm id={report.documentId} busy={busy} onSubmit={onSubmit} />
      : <p className="muted">Not typed in yet. An evaluator of the case does this.</p>)}
  </article>;
}
