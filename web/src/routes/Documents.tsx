import { useCallback, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { FilingForm, RequestForm, ReviewForm, StepForm } from '../DocumentForms';
import type { FilingFields, RequestFields, Step } from '../DocumentForms';
import { documentStatus, kindLabels, originalName, requestStatus, size } from '../documents';
import type { CaseDocument, CaseDocuments, DocumentRequest, Review } from '../documents';
import { rejectionReason } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Open = { form: 'file'; request: DocumentRequest | null } | { form: 'request' }
  | { form: Step; request: DocumentRequest } | null;

const time = (value: string) => new Date(value).toLocaleString();
const stepLabels: Record<Step, string> = { sent: 'Sent', returned: 'Returned', withdrawn: 'Withdrawn' };

export default function Documents() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'coordinator' || role === 'supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<CaseDocuments | null>(null);
  const [open, setOpen] = useState<Open>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  // Kept until the server answers, so that a retry repeats the same save.
  const retained = useRef<{ content: string; id: string } | null>(null);

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<CaseDocuments>(`${root}/documents`));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the documents of this case.'
        : 'The documents could not be loaded.');
    }
  }, [root, onSessionExpired]);

  useEffect(() => { void load(); }, [load]);

  async function run(work: () => Promise<void>, done: string, uncertain: string) {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await work();
      setNotice(done);
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409, 413].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Not allowed. Your assignment may have ended, or another person must decide.'
          : status === 400 ? 'Some entries were not accepted. Check the dates and the text.' : uncertain));
    } finally {
      setBusy(false);
    }
  }

  // A repeated save sends the same ID, so it is stored once.
  function save(path: string, content: unknown, body: (id: string) => unknown, done: string) {
    const key = JSON.stringify([path, content]);
    if (retained.current?.content !== key)
      retained.current = { content: key, id: crypto.randomUUID().replaceAll('-', '') };
    const id = retained.current.id;
    void run(async () => {
      setData(await browserRequest<CaseDocuments>(root + path, { method: 'POST', csrf: session.csrfToken, body: body(id) }));
      retained.current = null;
      setOpen(null);
    }, done, 'The outcome is uncertain. Choose the same action again. It is saved only once.');
  }

  function file(chosen: File, fields: FilingFields) {
    save('/documents', [chosen.name, chosen.size, chosen.lastModified, fields], id => {
      const form = new FormData();
      form.append('details', JSON.stringify({ id, ...fields }));
      form.append('file', chosen, 'document');
      return form;
    }, 'The document was filed. A supervisor must verify it.');
  }

  const openOriginal = (item: CaseDocument) => void run(async () => {
    await downloadFile(`${root}/documents/${item.id}/original`, originalName(item));
    setData(await browserRequest<CaseDocuments>(`${root}/documents`));
  }, `The original was downloaded as ${originalName(item)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  function show(next: Open) {
    setError('');
    setNotice('');
    setOpen(next);
  }

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const requestLabel = (id: string | null) => data.requests.find(request => request.id === id)?.label;

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`/cases/${encodeURIComponent(caseId)}/coordinator`}>Case workspace</Link></>}
      {' '}/ Documents</p>
    <PageHeading eyebrow={data.caseId} title={`Documents of ${data.childName}`}
      description="File what arrived and ask for what is missing. A supervisor decides what each document is."
      actions={data.isOpen && <div className="action-row">
        <button className="primary-button" disabled={busy} onClick={() => show({ form: 'file', request: null })}>File a document</button>
        <button className="secondary-button" disabled={busy} onClick={() => show({ form: 'request' })}>Ask for a document</button>
      </div>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its documents can be read and not changed.</p>}

    {open?.form === 'file' && <FilingForm key={open.request?.id ?? 'new'} request={open.request} today={data.today} busy={busy}
      onSubmit={file} onCancel={() => setOpen(null)} />}
    {open?.form === 'request' && <RequestForm today={data.today} busy={busy} onCancel={() => setOpen(null)}
      onSubmit={(fields: RequestFields) => save('/document-requests', fields, id => ({ id, ...fields }), 'The request was saved. Record when you send it.')} />}

    <Panel title="Requests">
      {data.requests.length === 0 && <EmptyState message="No documents were asked for." />}
      {data.requests.map(request => <article className="commitment-row" key={request.id} data-request={request.id}>
        <h3>{request.label}</h3>
        <p><strong>{requestStatus[request.status]}</strong> · {kindLabels[request.kind]} from {request.recipient}</p>
        <ul>
          <li>Requested {request.requestedOn} by {request.requestedBy}</li>
          {request.steps.map(step => <li key={step.step}>{stepLabels[step.step]} {step.occurredOn}, recorded by {step.by}
            {step.reason && `: ${step.reason}`}</li>)}
        </ul>
        {data.isOpen && !['verified', 'withdrawn'].includes(request.status) && (
          open && 'request' in open && open.request?.id === request.id && open.form !== 'file'
            ? <StepForm key={open.form} request={request} step={open.form} today={data.today} busy={busy} onCancel={() => setOpen(null)}
                onSubmit={(occurredOn, reason) => save(`/document-requests/${request.id}/steps`, [open.form, occurredOn, reason],
                  () => ({ step: open.form, occurredOn, reason }), `${request.label}: the request was updated.`)} />
            : <div className="action-row">
                {request.status === 'requested' &&
                  <button className="secondary-button" disabled={busy}
                  aria-label={`Record as sent: ${request.label}`} onClick={() => show({ form: 'sent', request })}>Record as sent</button>}
                {request.status !== 'requested' && <button className="secondary-button" disabled={busy}
                  aria-label={`File the answer to ${request.label}`}
                  onClick={() => show({ form: 'file', request })}>File the answer</button>}
                {request.status === 'sent' && <button className="secondary-button" disabled={busy}
                  aria-label={`Record as returned: ${request.label}`} onClick={() => show({ form: 'returned', request })}>Record as returned</button>}
                {!request.hasDocument && <button className="secondary-button" disabled={busy}
                  aria-label={`Withdraw: ${request.label}`} onClick={() => show({ form: 'withdrawn', request })}>Withdraw</button>}
              </div>)}
      </article>)}
    </Panel>

    <Panel title="Documents">
      {data.documents.length === 0 && <EmptyState message="No documents were filed." />}
      {data.documents.map(item => <article className="commitment-row" key={item.id} data-document={item.id}>
        <h3>{item.label}</h3>
        <p><strong>{documentStatus[item.status]}</strong>
          {item.kind ? `: ${kindLabels[item.kind]}` : ''} · filed as {kindLabels[item.filedAs].toLowerCase()}</p>
        <p>Received {item.receivedOn}. Filed by {item.filedBy}, {time(item.filedAt)}. {size(item.bytes)}.
          {item.requestId && ` For the request: ${requestLabel(item.requestId)}.`}</p>
        <div className="action-row"><button className="secondary-button" disabled={busy} aria-label={`Open original of ${item.label}`}
          onClick={() => openOriginal(item)}>Open original</button></div>
        {item.canReview && <Decision item={item}>
          <ReviewForm key={item.state} item={item} requests={data.requests} busy={busy}
            onSubmit={fields => save(`/documents/${item.id}/reviews`, [item.state, fields],
              id => ({ id, state: item.state, ...fields }), `${item.label}: your decision was recorded.`)} />
        </Decision>}
        {(item.openings.length > 0 || item.reviews.length > 0) && <details>
          <summary>History</summary>
          <ul>
            {item.reviews.map(review => <li key={review.id}>{decided(review)} by {review.by}, {time(review.at)}: {review.finding}
              {review.requestId && ` It completes: ${requestLabel(review.requestId)}.`}</li>)}
            {item.openings.map((opening, index) => <li key={index}>Opened by {opening.by}, {time(opening.at)}</li>)}
          </ul>
        </details>}
      </article>)}
    </Panel>
  </>;
}

const decided = (review: Review) => review.kind ? `Verified as ${kindLabels[review.kind].toLowerCase()}` : 'Rejected';

// The first decision is in view. Correcting one is rare, so it stays folded.
function Decision({ item, children }: { item: CaseDocument; children: ReactNode }) {
  return item.status === 'waiting' ? <>{children}</>
    : <details><summary>Correct this decision</summary>{children}</details>;
}
