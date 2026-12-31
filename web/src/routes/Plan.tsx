import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, downloadFile } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { originalName } from '../documents';
import { describeService, disciplines, planStatus } from '../plan';
import type { CasePlan, PlanEntry } from '../plan';
import { EarlyOffers, OfferForm } from '../EarlyOffers';
import { OriginalDecisionForm } from '../OriginalDecisionForm';
import { AuthorizationForm, PlanForm } from '../PlanForms';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

const time = (value: string) => new Date(value).toLocaleString();

export default function Plan() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'coordinator' || role === 'supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}`;
  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const [data, setData] = useState<CasePlan | null>(null);
  const [entering, setEntering] = useState(false);
  const [authorizing, setAuthorizing] = useState(false);
  const [offering, setOffering] = useState(false);
  const [ending, setEnding] = useState('');
  const { busy, error, notice, setError, clear, run, save } = useCaseSaves<CasePlan>(root, session, onSessionExpired, saved => {
    setData(saved);
    setEntering(false);
    setAuthorizing(false);
    setOffering(false);
    setEnding('');
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<CasePlan>(`${root}/plan`));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setError(status === 403 ? 'You do not have access to the plan of this case.' : 'The plan could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  const openOriginal = ({ document }: Pick<PlanEntry, 'document'>) => void run(async () => {
    await downloadFile(`${root}/documents/${document.id}/original`, originalName(document));
    setData(await browserRequest<CasePlan>(`${root}/plan`));
  }, `The original was downloaded as ${originalName(document)}. Open it from your downloads.`, 'The original could not be opened. Try again.');

  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const [latest] = data.entries;
  const canAuthorize = data.hasAccess && data.isOpen && session.roles.includes('coordinator')
    && data.waiting.some(item => !data.authorizations.some(entry => entry.serviceId === item.id && entry.status === 'pending'));

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link>
      {session.roles.includes('coordinator') && <> / <Link to={`${pages}/coordinator`}>Case workspace</Link></>}
      {' '}/ Family plan</p>
    <PageHeading eyebrow={data.caseId} title={data.childName ?? 'Family plan'} description={`Family plan. Referral: ${data.referralDate}.`}
      actions={<div className="action-row">
        {data.canEnter && !entering &&
          <button className="primary-button" disabled={busy} onClick={() => { clear(); setEntering(true); }}>Enter the signed plan</button>}
        {data.canOffer && !offering &&
          <button className="secondary-button" disabled={busy} onClick={() => { clear(); setOffering(true); }}>Record an offer</button>}
        {canAuthorize && !authorizing &&
          <button className="primary-button" disabled={busy} onClick={() => { clear(); setAuthorizing(true); }}>Add an authorization</button>}
        <Link className="secondary-button" to={`${pages}/changes`}>Plan changes</Link>
        <Link className="secondary-button" to={`${pages}/follow-up`}>Reviews and follow-up</Link>
        <Link className="secondary-button" to={`${pages}/service-visits`}>Service starts and visits</Link>
        <Link className="secondary-button" to={`${pages}/documents`}>Documents</Link>
      </div>} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its plan can be read and not changed.</p>}
    {!data.hasAccess && <div className="notice">You need access to the plan of this case. An administrator can grant it under Case assignments, as Family plan.</div>}

    {entering && data.canEnter && <PlanForm plan={data} earlier={latest} busy={busy} onCancel={() => setEntering(false)}
      onSubmit={content => save('/plan/entries', content, id => ({ id, ...content }), 'The plan was sent. It counts when a supervisor approves it.')} />}

    {authorizing && canAuthorize && <AuthorizationForm plan={data} busy={busy} onCancel={() => setAuthorizing(false)}
      onSubmit={fields => save('/plan/authorizations', fields, id => ({ id, ...fields }), 'The authorization was sent. It counts when a supervisor approves it.')} />}

    {offering && data.canOffer && <OfferForm plan={data} busy={busy} onCancel={() => setOffering(false)}
      onSubmit={fields => save('/plan/offers', fields, id => ({ id, ...fields }), 'The offer was saved. It approves no visits.')} />}

    {(data.waiting.length > 0 || data.authorizations.length > 0) && <Panel title="Authorizations after the plan">
      {data.waiting.length > 0 && <p>No authorization yet: {data.waiting.map(item => disciplines[item.discipline].toLowerCase()).join(', ')}.
        These services cannot be staffed.</p>}
      {data.authorizations.map(entry => <article className="commitment-row" key={entry.id} data-authorization={entry.status}>
        <h3>{disciplines[entry.discipline]}: {entry.number}</h3>
        <p><strong>{planStatus[entry.status]}</strong> · {entry.startsOn} to {entry.endsOn}, {entry.units} units</p>
        <p>Entered by {entry.enteredBy}, {time(entry.enteredAt)}, from {entry.document.label}.</p>
        {entry.review && <p>{planStatus[entry.status]} by {entry.review.by}, {time(entry.review.at)}: {entry.review.finding}</p>}
        <div className="action-row"><button className="secondary-button" disabled={busy}
          aria-label={`Open original of ${entry.document.label}, entered ${time(entry.enteredAt)}`} onClick={() => openOriginal(entry)}>Open original</button></div>
        {entry.canReview && <OriginalDecisionForm id={entry.id} opened={entry.document.openedByMe} busy={busy}
          approve="Approve: everything matches the authorization" reject="Reject: something differs"
          onSubmit={fields => save(`/plan/authorizations/${entry.id}/reviews`, fields, id => ({ id, ...fields }), fields.decision === 'approved'
            ? 'The authorization is approved. The service can be staffed while it is valid.' : 'The authorization was rejected. The coordinator can enter it again.')} />}
      </article>)}
    </Panel>}

    {data.hasAccess && <Panel title="Entered plans">
      {data.entries.length === 0 && <EmptyState message={data.hasPlan ? 'The plan of this case was not entered on this page.' : 'No plan was entered.'} />}
      {data.entries.map(entry => <article className="commitment-row" key={entry.id} data-plan-entry={entry.status}>
        <h3>Plan signed on {entry.signedOn}</h3>
        <p><strong>{planStatus[entry.status]}</strong> · {entry.document.label}</p>
        <p>Effective from {entry.effectiveFrom}{entry.effectiveTo && ` to ${entry.effectiveTo}`}.
          Entered by {entry.enteredBy}, {time(entry.enteredAt)}.</p>
        {entry.review && <p>{planStatus[entry.status]} by {entry.review.by}, {time(entry.review.at)}: {entry.review.finding}</p>}
        <h4>Outcomes</h4>
        <ul>{entry.outcomes.map((text, index) => <li key={index}>{text}</li>)}</ul>
        <div className="queue-table-wrap"><table className="queue-table data-table" aria-label={`Services of the plan signed on ${entry.signedOn}`}>
          <thead><tr><th scope="col">Service</th><th scope="col">Schedule</th><th scope="col">Family</th><th scope="col">First authorization</th></tr></thead>
          <tbody>{entry.services.map((item, index) => <tr key={index}>
            <td data-label="Service">{disciplines[item.discipline]}</td>
            <td data-label="Schedule">{describeService(item)}</td>
            <td data-label="Family">{item.accepted ? 'Accepted' : 'Declined'}</td>
            <td data-label="First authorization">{item.authorization
              ? <>{item.authorization.number}<small>{item.authorization.startsOn} to {item.authorization.endsOn}, {item.authorization.units} units</small></>
              : item.accepted ? 'Not known yet' : 'None'}</td>
          </tr>)}</tbody>
        </table></div>
        <div className="action-row"><button className="secondary-button" disabled={busy}
          aria-label={`Open original of ${entry.document.label}, entered ${time(entry.enteredAt)}`} onClick={() => openOriginal(entry)}>Open original</button></div>
        {entry.canReview && <OriginalDecisionForm id={entry.id} opened={entry.document.openedByMe} busy={busy}
          approve="Approve: everything matches the signed plan" reject="Reject: something differs"
          onSubmit={fields => save(`/plan/entries/${entry.id}/reviews`, fields, id => ({ id, ...fields }), fields.decision === 'approved'
            ? 'The plan is approved. Its accepted services are on the case.' : 'The plan was rejected. The coordinator can enter it again.')} />}
      </article>)}
    </Panel>}

    {data.hasAccess && (!data.hasPlan || data.offers.length > 0) && <EarlyOffers plan={data} busy={busy} ending={ending}
      onEnding={id => { clear(); setEnding(id); }}
      onEnd={(offerId, fields) => save(`/plan/offers/${offerId}/ends`, fields, id => ({ id, ...fields }), 'The offer was ended. It stays in the history.')} />}
  </>;
}
