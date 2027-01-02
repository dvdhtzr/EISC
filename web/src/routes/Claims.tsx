import { useCallback, useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { money } from '../billing';
import { useCaseSaves } from '../caseSaves';
import { holdLabel } from '../claims';
import type { ClaimableEvaluation, ClaimableVisit, ClaimEvaluator, Claims as ClaimData, EvaluationClaim, VisitClaim } from '../claims';
import { disciplines } from '../plan';
import { ErrorState, LoadingState, PageHeading } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Save = ReturnType<typeof useCaseSaves<ClaimData>>['save'];

export default function Claims() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.includes('biller')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Biller access required." />;
}

const evaluationName = (item: { evaluation: string; requestId: string | null }, data: ClaimData) => {
  if (item.evaluation === 'core') return 'Core evaluation';
  const discipline = data.evaluations.find(e => e.requestId === item.requestId)?.discipline;
  return `Supplemental evaluation: ${discipline ? disciplines[discipline].toLowerCase() : 'unknown'}`;
};

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/claims`;
  const [data, setData] = useState<ClaimData | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<ClaimData>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<ClaimData>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The claims could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied) return <PageHeading eyebrow={caseId} title="Claims" description="You need billing access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const toggle = (key: string) => setOpen(open === key ? null : key);
  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / Claims</p>
    <PageHeading eyebrow={data.caseId} title={`Claims of ${data.childName}`}
      description="One claim for each evaluation, however many visits it took, and one for each delivered visit. What holds a claim says who must act. EISC sends nothing." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {!data.isOpen && <p className="muted">This case is closed. Its claims can be read and not changed.</p>}
    <section className="panel" aria-labelledby="claim-evaluations">
      <h2 id="claim-evaluations">Evaluations</h2>
      {data.evaluations.map(item =>
        <Evaluation key={item.requestId ?? 'core'} item={item} data={data} busy={busy} open={open} toggle={toggle} save={save} />)}
    </section>
    <section className="panel" aria-labelledby="claim-list">
      <h2 id="claim-list">Evaluation claims</h2>
      {data.claims.length === 0 && <p>No claim is open yet.</p>}
      {data.claims.map(claim =>
        <Claim key={claim.id} claim={claim} data={data} busy={busy} open={open} toggle={toggle} save={save} />)}
    </section>
    <section className="panel" aria-labelledby="claim-visits">
      <h2 id="claim-visits">Delivered visits</h2>
      {data.visits.length === 0 && <p>No delivered visit is recorded yet.</p>}
      {data.visits.map(visit => <Visit key={visit.id} visit={visit} isOpen={data.isOpen} busy={busy} save={save} />)}
    </section>
    <section className="panel" aria-labelledby="claim-visit-list">
      <h2 id="claim-visit-list">Visit claims</h2>
      {data.visitClaims.length === 0 && <p>No visit claim is open yet.</p>}
      {data.visitClaims.map(claim =>
        <VisitClaimRow key={claim.id} claim={claim} isOpen={data.isOpen} busy={busy} open={open} toggle={toggle} save={save} />)}
    </section>
  </>;
}

function Evaluation({ item, data, busy, open, toggle, save }: {
  item: ClaimableEvaluation; data: ClaimData; busy: boolean; open: string | null; toggle: (key: string) => void; save: Save;
}) {
  const name = evaluationName(item, data);
  const key = `open:${item.requestId ?? 'core'}`;
  const visits = item.visits;
  return <div className="commitment-row" data-evaluation={item.requestId ?? 'core'}>
    <h3>{name}</h3>
    {visits && <p>{visits.completed} completed · {visits.cancelled} cancelled · {visits.open} without an outcome</p>}
    {item.claimId ? <p>Claimed. The claim is listed below.</p>
      : !item.completed ? <p className="muted">Not completed yet. It can be claimed once it is.</p>
      : data.isOpen && <>
        <button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
          onClick={() => toggle(key)}>Open a claim: {name.toLowerCase()}</button>
        {open === key && <OpenForm item={item} evaluators={data.evaluators} busy={busy}
          onSubmit={content => save('/evaluations', content, id => ({ id, ...content }), 'The claim was opened.')} />}
      </>}
  </div>;
}

function OpenForm({ item, evaluators, busy, onSubmit }: {
  item: ClaimableEvaluation; evaluators: ClaimEvaluator[]; busy: boolean;
  onSubmit: (content: { evaluation: string; requestId: string | null; evaluatorId: string | null }) => void;
}) {
  const [evaluator, setEvaluator] = useState('');
  const supplemental = item.evaluation === 'supplemental';
  const id = `claim-${item.requestId ?? 'core'}`;
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ evaluation: item.evaluation, requestId: item.requestId, evaluatorId: supplemental ? evaluator : null });
  }}>
    {supplemental ? <>
      <label htmlFor={`${id}-evaluator`}>Evaluator who did it</label>
      <select id={`${id}-evaluator`} required value={evaluator} disabled={busy} onChange={e => setEvaluator(e.target.value)}>
        <option value="">Choose</option>
        {evaluators.map(e => <option key={e.accountId} value={e.accountId}>{e.name}</option>)}
      </select>
    </> : <p className="muted">The evaluators are those of the completed visits.</p>}
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Open the claim</button></div>
  </form>;
}

function Claim({ claim, data, busy, open, toggle, save }: {
  claim: EvaluationClaim; data: ClaimData; busy: boolean; open: string | null; toggle: (key: string) => void; save: Save;
}) {
  const facts = claim.facts;
  const name = evaluationName(claim, data);
  const key = `withdraw:${claim.id}`;
  const holds = facts.holds ?? [];
  return <article className="commitment-row" data-claim={claim.id} aria-labelledby={`claim-${claim.id}`}>
    <h3 id={`claim-${claim.id}`}>{name}{claim.withdrawal && ' (withdrawn)'}</h3>
    <p>Opened by {claim.openedBy} on {new Date(claim.openedAt).toLocaleString()}.</p>
    {facts.completed ? <>
      <p>Day of service {facts.serviceOn}. {facts.amount != null
        ? <>Amount {money(facts.amount)}: the rate of {money(facts.baseAmount ?? null)}
          {facts.modifier?.applies ? `, with the ${facts.modifier.percent}% modifier` : ', with no modifier'}.</>
        : 'No amount until a rate is approved.'}</p>
      <p>Evaluators: {(facts.evaluators ?? []).map(e => `${e.name}${e.enrolled ? '' : ' (not enrolled)'}`).join(', ')}.</p>
      {holds.length === 0 ? <p>Nothing holds this claim.</p>
        : <ul aria-label={`Holds of the claim for the ${name.toLowerCase()}`}>
          {holds.map(hold => <li key={hold.code}>{holdLabel(hold)}</li>)}
        </ul>}
    </> : <p className="muted">The evaluation is no longer completed.</p>}
    {claim.withdrawal
      ? <p>Withdrawn by {claim.withdrawal.by}: {claim.withdrawal.reason}</p>
      : data.isOpen && <>
        <button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
          onClick={() => toggle(key)}>Withdraw the claim: {name.toLowerCase()}</button>
        {open === key && <WithdrawForm claimId={claim.id} busy={busy}
          onSubmit={content => save(`/evaluations/${claim.id}/withdrawal`, content, () => content, 'The claim was withdrawn.')} />}
      </>}
  </article>;
}

function WithdrawForm({ claimId, busy, onSubmit }: {
  claimId: string; busy: boolean; onSubmit: (content: { reason: string }) => void;
}) {
  const [reason, setReason] = useState('');
  return <form className="operational-form" onSubmit={event => { event.preventDefault(); onSubmit({ reason: reason.trim() }); }}>
    <label htmlFor={`withdraw-claim-${claimId}`}>Why it was opened by mistake</label>
    <input id={`withdraw-claim-${claimId}`} required minLength={10} maxLength={500} autoComplete="off" value={reason} disabled={busy}
      onChange={e => setReason(e.target.value)} />
    <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Withdraw the claim</button></div>
  </form>;
}

const modeLabels: Record<string, string> = {
  home: 'at home', community: 'in the community', facility: 'at a facility', telehealth: 'by video'
};

const visitName = (visit: { discipline: string; visitedOn: string }) =>
  `${disciplines[visit.discipline as keyof typeof disciplines] ?? visit.discipline} visit on ${visit.visitedOn}`;

function Visit({ visit, isOpen, busy, save }: { visit: ClaimableVisit; isOpen: boolean; busy: boolean; save: Save }) {
  const name = visitName(visit);
  let action;
  if (visit.source === 'parent') action = <p className="muted">Reported by {visit.reportedBy}. A parent's report is not billable.</p>;
  else if (visit.withdrawn) action = <p className="muted">The visit was withdrawn. It cannot be claimed.</p>;
  else if (visit.claimId) action = <p>Claimed. The claim is listed below.</p>;
  else if (isOpen) action = <button type="button" className="secondary-button" disabled={busy}
    onClick={() => save('/visits', { visitId: visit.id }, id => ({ id, visitId: visit.id }), 'The claim was opened.')}>
    Open a claim: {name.toLowerCase()}</button>;
  return <div className="commitment-row" data-visit={visit.id}>
    <h3>{name}</h3>
    {visit.source === 'session_note' && <p>{visit.minutes} minutes {modeLabels[visit.mode ?? ''] ?? visit.mode}, by {visit.provider}.</p>}
    {action}
  </div>;
}

function VisitClaimRow({ claim, isOpen, busy, open, toggle, save }: {
  claim: VisitClaim; isOpen: boolean; busy: boolean; open: string | null; toggle: (key: string) => void; save: Save;
}) {
  const facts = claim.facts;
  const name = visitName({ discipline: facts.discipline, visitedOn: facts.serviceOn });
  const key = `withdraw:${claim.id}`;
  return <article className="commitment-row" data-visit-claim={claim.id} aria-labelledby={`visit-claim-${claim.id}`}>
    <h3 id={`visit-claim-${claim.id}`}>{name}{claim.withdrawal && ' (withdrawn)'}</h3>
    <p>{facts.minutes} of {facts.authorizedMinutes} authorized minutes, {modeLabels[facts.mode] ?? facts.mode}, by {facts.provider.name}.</p>
    <p>{facts.amount != null
      ? <>Amount {money(facts.amount)}: the visit rate of {money(facts.baseAmount)}
        {facts.modifier?.applies ? `, with the ${facts.modifier.percent}% modifier` : ', with no modifier'}.</>
      : 'No amount until a visit rate is approved.'}</p>
    {facts.authorization && <p>Authorization {facts.authorization.id}: unit {facts.authorization.position} of {facts.authorization.units}.</p>}
    {facts.holds.length === 0 ? <p>Nothing holds this claim.</p>
      : <ul aria-label={`Holds of the claim for the ${name.toLowerCase()}`}>
        {facts.holds.map(hold => <li key={hold.code}>{holdLabel(hold)}</li>)}
      </ul>}
    {claim.withdrawal
      ? <p>Withdrawn by {claim.withdrawal.by}: {claim.withdrawal.reason}</p>
      : isOpen && <>
        <button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy}
          onClick={() => toggle(key)}>Withdraw the claim: {name.toLowerCase()}</button>
        {open === key && <WithdrawForm claimId={claim.id} busy={busy}
          onSubmit={content => save(`/visits/${claim.id}/withdrawal`, content, () => content, 'The claim was withdrawn.')} />}
      </>}
  </article>;
}
