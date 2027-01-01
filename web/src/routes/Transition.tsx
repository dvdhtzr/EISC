import { useCallback, useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { familyChoices, noticeMethods, permissionCovers, stepKinds } from '../transition';
import type { Transition as Data, TransitionStep } from '../transition';
import { NoticeForm, ObjectionForm, StepForm } from '../TransitionForms';
import { PermissionForm, ReceiptForm, TransferForm } from '../TransferForms';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

export default function Transition() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function notificationText(data: Data): ReactNode {
  const { status, allowedFrom, notifiedAt } = data.notification;
  switch (status) {
    case 'notified': return <><strong>The district was notified</strong> on {notifiedAt?.slice(0, 10)}.</>;
    case 'written_objection': return <><strong>The family objected in writing.</strong> The district must not be notified. Everything else in the transition goes on.</>;
    case 'written_opt_out': return <><strong>The family opted out in writing.</strong> The opt-out is on the Evidence page. The district must not be notified.</>;
    case 'transition_notice_required': return <><strong>No notice on file.</strong> The district cannot be notified until the parent has had the notice for 30 full days.</>;
    case 'objection_period_running': return <><strong>The 30 days for a written objection are running.</strong> The district can be notified from {allowedFrom}, unless the family objects in writing.</>;
    default: return <><strong>The 30 days have passed with no objection.</strong> The district can be notified on the closing page.</>;
  }
}

function stepText(step: TransitionStep): string {
  const detail = step.kind === 'committee_decision' ? (step.eligible ? ' Eligible.' : ' Not eligible.')
    : step.kind === 'family_choice' && step.choice ? ` ${familyChoices[step.choice]}.`
    : step.kind === 'placement' ? ` ${step.place}.`
    : step.kind === 'evaluation_update' ? ` Assessments ${step.assessmentsDone ? 'finished' : 'not finished'}.${step.missing ? ` Still missing: ${step.missing}.` : ''} The parent ${step.parentJoined ? 'took part' : 'did not take part'}.`
    : '';
  return `${step.occurredOn}: ${stepKinds[step.kind]}.${detail} ${step.note} (${step.source}).`;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/transition`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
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
      else setError('The transition could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied || data?.hasAccess === false) return <PageHeading eyebrow={caseId} title="Transition to preschool" description="You need access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const toggle = (key: string) => setOpen(open === key ? null : key);
  const button = (key: string, label: string) => <button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
    onClick={() => toggle(key)}>{label}</button>;
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case</Link></>} / Transition to preschool</p>
    <PageHeading eyebrow={data.caseId} title={`Transition to preschool of ${data.childName}`}
      description="The notice to the parent, any written objection, when the school district (CPSE) may be notified, each step to the preschool start, and the documents sent to the district." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its records can be read and not added.</p>}

    <section className="panel" aria-labelledby="notice-heading">
      <h2 id="notice-heading">Notice and objection</h2>
      <p data-notification={data.notification.status}>{notificationText(data)}</p>
      {data.notices.length === 0 ? <p>No notice recorded.</p> : <ul>{data.notices.map(item => <li key={item.id}>
        Notice {noticeMethods[item.method].toLowerCase()} on {item.givenOn}.{item.note && ` ${item.note}.`}</li>)}</ul>}
      {data.objections.length > 0 && <ul>{data.objections.map(item => <li key={item.id} data-objection={item.id}>
        Written objection received on {item.receivedOn}, signed by {item.signedBy}: {item.note}.</li>)}</ul>}
      {data.records && <div className="action-row">
        {button('notice', 'Record the notice to the parent')}
        {!['notified', 'written_objection', 'written_opt_out'].includes(data.notification.status) && button('objection', 'Record a written objection')}
      </div>}
      {data.records && open === 'notice' && <NoticeForm earliest={data.referralDate} today={data.today} busy={busy}
        onSubmit={content => save('/notices', content, id => ({ id, ...content }), 'The notice was recorded. The 30 days count from the day after it.')} />}
      {data.records && open === 'objection' && <ObjectionForm earliest={data.referralDate} today={data.today} busy={busy}
        onSubmit={content => save('/objections', content, id => ({ id, ...content }), 'The objection was recorded. The district will not be notified.')} />}
      <p><Link to={`${pages}/closing`}>Closing this case</Link> records the district notification itself.</p>
    </section>

    <section className="panel" aria-labelledby="steps-heading">
      <h2 id="steps-heading">From the conference to the preschool start</h2>
      <ul data-transition-summary>
        <li>{data.summary.conferenceHeld ? 'Conference held.' : data.summary.conferenceInvited ? 'Conference invited, not yet held.' : 'No conference yet.'}</li>
        <li>{data.summary.referralSigned ? 'The parent signed the preschool referral.'
          : data.summary.referralDeclined ? 'The parent declined the preschool referral. EI services go on.' : 'No preschool referral yet.'}</li>
        <li>{data.summary.decision ? `Committee decision on ${data.summary.decision.on}: ${data.summary.decision.eligible ? 'eligible' : 'not eligible'}.`
          : 'No committee decision recorded.'}</li>
        <li>{data.summary.preschoolStartOn ? `Preschool services started on ${data.summary.preschoolStartOn}.` : 'Preschool services have not started.'}</li>
      </ul>
      {data.steps.length > 0 && <ol>{data.steps.map(step => <li key={step.id} data-transition-step={step.kind}>{stepText(step)}</li>)}</ol>}
      {data.records && <div className="action-row">{button('step', 'Record a transition step')}</div>}
      {data.records && open === 'step' && <StepForm earliest={data.referralDate} today={data.today} busy={busy}
        onSubmit={content => save('/steps', content, id => ({ id, ...content }), 'The step was recorded.')} />}
    </section>

    <section className="panel" aria-labelledby="transfer-heading">
      <h2 id="transfer-heading">Documents sent to the district</h2>
      <p>A document counts as delivered only when a receipt lists it. EISC sends nothing itself.</p>
      {data.permissions.length === 0 ? <p>No permission to send documents is on file.</p>
        : <ul>{data.permissions.map(p => <li key={p.id}>{permissionCovers[p.covers]}: signed by {p.signedBy} on {p.signedOn}.{p.note ? ` ${p.note}` : ''}</li>)}</ul>}
      {data.transfers.map(transfer => <div key={transfer.id} data-transfer={transfer.id}>
        <h3>Sent on {transfer.sentOn} by {transfer.channel}</h3>
        <ul>{transfer.documents.map(document => <li key={document.name}>
          {document.name}{document.category === 'evaluation_report' ? ' (evaluation report)' : ''}: <strong>{document.delivered ? 'delivered' : 'no receipt yet'}</strong>
        </li>)}</ul>
        {transfer.receipts.map(receipt => <p key={receipt.id}>Receipt {receipt.reference} on {receipt.receivedOn} lists {receipt.documents.length} of {transfer.documents.length}.</p>)}
        {data.records && transfer.documents.some(document => !document.delivered) && <div className="action-row">
          {button(`receipt-${transfer.id}`, `Record a receipt for the transfer of ${transfer.sentOn}`)}</div>}
        {data.records && open === `receipt-${transfer.id}` && <ReceiptForm transfer={transfer} today={data.today} busy={busy}
          onSubmit={content => save('/receipts', content, id => ({ id, ...content }), 'The receipt was recorded.')} />}
      </div>)}
      {data.records && <div className="action-row">
        {button('permission', 'Record a permission')}
        {button('transfer', 'Record a transfer')}
      </div>}
      {data.records && open === 'permission' && <PermissionForm earliest={data.referralDate} today={data.today} busy={busy}
        onSubmit={content => save('/permissions', content, id => ({ id, ...content }), 'The permission was recorded.')} />}
      {data.records && open === 'transfer' && <TransferForm earliest={data.referralDate} today={data.today} busy={busy}
        onSubmit={content => save('/transfers', content, id => ({ id, ...content }), 'The transfer was recorded.')} />}
    </section>
  </>;
}
