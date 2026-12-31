import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { consentPurpose, consentStatus, describeScope } from '../consent';
import type { CaseConsents, FamilyAnswer } from '../consent';
import { ConsentForm, RefusalForm, WithdrawalForm } from '../ConsentForms';
import { originalName } from '../documents';
import { OriginalDecisionForm } from '../OriginalDecisionForm';
import { disciplines } from '../plan';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();

const answerTitle = ({ answer, status, purpose, discipline }: FamilyAnswer) => `${answer === 'refused' ? 'Refused' : answer === 'withdrawn' ? 'Withdrawn'
  : status === 'pending' ? 'Waiting for a supervisor' : status === 'approved' ? 'Consent approved' : 'Consent rejected'}: ${
  consentPurpose(purpose).toLowerCase()}, ${disciplines[discipline].toLowerCase()}`;

export default function Consents() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'coordinator' || role === 'supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<CaseConsents | null>(null);
  // The open form: a new consent, a refusal, or the withdrawal of one consent.
  const [form, setForm] = useState('');
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<CaseConsents>(root, session, onSessionExpired, saved => {
    setData(saved);
    setForm('');
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<CaseConsents>(`${root}/consents`));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the consents of this case.' : 'The consents could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  const openOriginal = (document: NonNullable<FamilyAnswer['document']>) => void run(async () => {
    await downloadFile(`${root}/documents/${document.id}/original`, originalName(document));
    setData(await browserRequest<CaseConsents>(`${root}/consents`));
  }, `The original was downloaded as ${originalName(document)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const show = (next: string) => { clear(); setForm(next); };

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case workspace</Link></>}
      {' '}/ Consent</p>
    <PageHeading eyebrow={data.caseId} title={data.childName ?? 'Consent'} description="What the family allowed, refused or withdrew, for each service."
      actions={<div className="action-row">
        {data.canEnter && <>
          <button className="primary-button" disabled={busy} onClick={() => show('consent')}>Record a signed consent</button>
          <button className="secondary-button" disabled={busy} onClick={() => show('refusal')}>Record a refusal</button>
        </>}
        <Link className="secondary-button" to={`${pages}/documents`}>Documents</Link>
      </div>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its consents can be read and not changed.</p>}
    {!data.hasAccess && <div className="notice">You need access to the consents of this case. An administrator can grant it under Case assignments, as Consent.</div>}

    {data.canEnter && form === 'consent' && <ConsentForm data={data} busy={busy} onCancel={() => setForm('')}
      onSubmit={fields => save('/consents/entries', fields, id => ({ id, ...fields }), 'The consent was sent. It counts when a supervisor approves it.')} />}
    {data.canEnter && form === 'refusal' && <RefusalForm data={data} busy={busy} onCancel={() => setForm('')}
      onSubmit={fields => save('/consents/refusals', fields, id => ({ id, ...fields }), 'The refusal was recorded and counts now.')} />}

    {data.hasAccess && <Panel title="Consents">
      {data.consents.length === 0 && <EmptyState message="No consent is on file." />}
      {data.consents.map(item => <article className="commitment-row" key={item.id} data-consent={item.id}>
        <h3>{consentPurpose(item.purpose)}: {disciplines[item.discipline].toLowerCase()}</h3>
        <p><strong>{consentStatus[item.status]}</strong> · Signed by {item.signer} on {item.signedOn}
          {item.withdrawnOn && `, withdrawn on ${item.withdrawnOn}`}</p>
        <p>{describeScope(item)}</p>
        {item.status === 'review_required' && <p className="muted">
          The authority of the person who signed ended or changed, or the original was replaced. Ask a supervisor.</p>}
        {data.canEnter && item.status !== 'withdrawn' && (form === item.id
          ? <WithdrawalForm item={item} today={data.today} busy={busy} onCancel={() => setForm('')}
              onSubmit={fields => save(`/consents/${encodeURIComponent(item.id)}/withdrawals`, fields, id => ({ id, ...fields }),
                'The withdrawal was recorded. The consent no longer counts.')} />
          : <div className="action-row"><button className="secondary-button" disabled={busy} onClick={() => show(item.id)}
              aria-label={`Withdraw consent: ${consentPurpose(item.purpose).toLowerCase()}, ${disciplines[item.discipline].toLowerCase()}, signed on ${item.signedOn}`}>
              Withdraw</button></div>)}
      </article>)}
    </Panel>}

    {data.hasAccess && <Panel title="Answers of the family">
      {data.entries.length === 0 && <EmptyState message="No answer was entered on this page." />}
      {data.entries.map(item => <article className="commitment-row" key={item.id} data-answer={item.answer} data-status={item.status}>
        <h3>{answerTitle(item)}</h3>
        <p>{item.answer === 'given' ? `Signed by ${item.signer} on ${item.answeredOn}` : `Told on ${item.answeredOn}. ${item.source}`}.
          Entered by {item.enteredBy}, {time(item.enteredAt)}.</p>
        {item.recipients && item.fields && item.channel && <p>{describeScope({ recipients: item.recipients, fields: item.fields, channel: item.channel })}</p>}
        {item.review && <p>{item.status === 'approved' ? 'Approved' : 'Rejected'} by {item.review.by}, {time(item.review.at)}: {item.review.finding}</p>}
        {item.document && <div className="action-row"><button className="secondary-button" disabled={busy}
          aria-label={`Open original of ${item.document.label}, entered ${time(item.enteredAt)}`}
          onClick={() => openOriginal(item.document!)}>Open original</button></div>}
        {item.canReview && item.document && <OriginalDecisionForm id={item.id} opened={item.document.openedByMe} busy={busy}
          approve="Approve: everything matches the signed form" reject="Reject: something differs"
          onSubmit={fields => save(`/consents/entries/${item.id}/reviews`, fields, id => ({ id, ...fields }), fields.decision === 'approved'
            ? 'The consent is approved and counts now.' : 'The consent was rejected. The coordinator can enter it again.')} />}
      </article>)}
    </Panel>}
  </>;
}
