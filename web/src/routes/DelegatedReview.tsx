import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest, recoveryAcknowledged, recoveryPath } from '../auth';
import type { RecoverySnapshot, Session } from '../auth';
import DelegatedFollowupForm from '../DelegatedFollowupForm';
import type { FollowupState } from '../DelegatedFollowupForm';
import { PageHeading, Panel, Notice, LoadingState, ErrorState, EmptyState } from '../WorkspaceComponents';

type Status = 'awaiting_primary_review' | 'received_for_followup' | 'needs_correction';
type Decision = Exclude<Status,'awaiting_primary_review'>;
type ReportRow = { reportId: string; taskId: string; activity: string; occurredAt: string; status: Status };
type Inbox = { caseId: string; reports: ReportRow[]; nextCursor: string | null };
type Handoff = { reportId: string; caseId: string; reviewerId: string; decision: Decision;
  finding: string; status: 'handoff_only'; recordedAt: string };
type Detail = {
  status: Status;
  report: Omit<ReportRow,'status'> & { caseId: string; proposalId: string; actorId: string;
    summary: string; nextAction: string; retryAt: string | null; originalOwnerId: string;
    originalDueAt: string; originalDeadlineBasis: string; participantId: string | null };
  handoff: Handoff | null;
};
const labels: Record<Status,string> = {
  awaiting_primary_review: 'Awaiting primary review',
  received_for_followup: 'Received for follow-up',
  needs_correction: 'Needs correction'
};
const activities: Record<string,string> = {
  contact_attempt: 'Contact attempt', voicemail: 'Voicemail',
  written_update: 'Written update', reported_live_contact: 'Reported live contact'
};
const format = (value: string) => new Date(value).toLocaleString();
const pathFor = (id: string) => '/api/workspace/cases/' + encodeURIComponent(id) + '/delegated-reports';

export default function DelegatedReview() {
  const { caseId } = useParams();
  return <ReviewWorkspace key={caseId ?? 'lookup'} initialCase={caseId ?? ''} />;
}

function ReviewWorkspace({ initialCase }: { initialCase: string }) {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session; onSessionExpired: () => void;
  }>();
  const [input,setInput] = useState(initialCase);
  const [inbox,setInbox] = useState<Inbox|null>(null);
  const [detail,setDetail] = useState<Detail|null>(null);
  const [followup,setFollowup] = useState<FollowupState|null>(null);
  const [loading,setLoading] = useState(false);
  const [locked,setLocked] = useState(false);
  const [error,setError] = useState('');
  const sequence = useRef(0);
  const controller = useRef<AbortController|null>(null);
  function begin() {
    controller.current?.abort();
    const next = new AbortController();
    controller.current = next;
    setLoading(true);
    setError('');
    return { id: ++sequence.current, signal: next.signal };
  }
  function clear() {
    controller.current?.abort();
    ++sequence.current;
    setInbox(null); setDetail(null); setFollowup(null); setError(''); setLoading(false);
  }
  function failure(e: unknown) {
    setInbox(null); setDetail(null); setFollowup(null);
    if (e instanceof ApiError && e.status === 401) onSessionExpired();
    else setError('No authorized primary delegated reports are available for this case.');
  }
  async function lookup(caseId: string, after?: string) {
    if (!caseId) return;
    const request = begin();
    setDetail(null); setFollowup(null);
    setInbox(null);
    try {
      const result = await browserRequest<Inbox>(pathFor(caseId) +
        (after ? '?after=' + encodeURIComponent(after) : ''), { signal: request.signal });
      if (request.id !== sequence.current) return;
      if (result.caseId !== caseId || !Array.isArray(result.reports)) throw new Error('Invalid report list');
      setInbox(result);
    } catch (e) {
      if (request.id === sequence.current) failure(e);
    } finally {
      if (request.id === sequence.current) setLoading(false);
    }
  }
  async function inspect(caseId: string, reportId: string) {
    const request = begin();
    setDetail(null); setFollowup(null);
    try {
      const result = await browserRequest<Detail>(pathFor(caseId) + '/' +
        encodeURIComponent(reportId) + '/handoff', { signal: request.signal });
      if (request.id !== sequence.current) return;
      if (result.report.caseId !== caseId || result.report.reportId !== reportId)
        throw new Error('Invalid delegated report');
      const state = await browserRequest<FollowupState>(pathFor(caseId)+'/'+
        encodeURIComponent(reportId)+'/followup',{signal:request.signal});
      if (request.id !== sequence.current) return;
      if (state.reportId!==reportId) throw new Error('Invalid follow-up state');
      setFollowup(state);
      setDetail(result);
    } catch (e) {
      if (request.id === sequence.current) failure(e);
    } finally {
      if (request.id === sequence.current) setLoading(false);
    }
  }
  useEffect(() => {
    if (initialCase && session.roles.includes('coordinator')) void lookup(initialCase);
    return () => { controller.current?.abort(); ++sequence.current; };
    // Initial lookup is bound to this keyed case workspace.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [initialCase]);

  if (!session.roles.includes('coordinator')) return <ErrorState message="Coordinator access required." />;
  return <>
    <PageHeading title="Delegated reports" description="Review reported activities for cases for which you retain primary coordinator responsibility." />
    <Panel title="Find delegated reports">
      <form onSubmit={e => { e.preventDefault(); if (!locked) void lookup(input.trim()); }}>
        <label htmlFor="review-case">Case identifier</label>
        <input id="review-case" value={input} disabled={locked} required maxLength={100}
          onChange={e => { clear(); setInput(e.target.value); }} />
        <button type="submit" className="primary-button" disabled={locked || loading || !input.trim()}>Find reports</button>
      </form>
      {error && <ErrorState message={error} />}
      {loading && <LoadingState message="Checking current primary authorization..." />}
    </Panel>
    {inbox && <Panel title="Reports for primary review">
      <div className="action-row">
        <button className="secondary-button" disabled={locked || loading}
          onClick={() => void lookup(inbox.caseId)}>Refresh reports</button>
      </div>
      {inbox.reports.length === 0 && <EmptyState message="No authorized reports for this case." />}
      <ul>{inbox.reports.map(row => <li key={row.reportId}>
        <strong>{activities[row.activity] ?? row.activity}</strong>
        <p>{format(row.occurredAt)} | {labels[row.status]}</p>
        <p>Task reference: {row.taskId}</p>
        <button className="secondary-button" disabled={locked || loading}
          onClick={() => void inspect(inbox.caseId,row.reportId)}>
          Review report {row.reportId}
        </button>
      </li>)}</ul>
      {inbox.nextCursor && <button className="secondary-button" disabled={locked || loading}
        onClick={() => void lookup(inbox.caseId,inbox.nextCursor!)}>Load older reports</button>}
    </Panel>}
    {detail && <Panel title="Selected delegated report">
      <p><strong>{labels[detail.status]}</strong></p>
      <p>Report reference: {detail.report.reportId}</p>
      <p>Reported by: {detail.report.actorId} | {activities[detail.report.activity] ?? detail.report.activity}</p>
      <p>Activity time: {format(detail.report.occurredAt)}</p>
      <h3>Activity summary</h3><p>{detail.report.summary}</p>
      <h3>Next action</h3><p>{detail.report.nextAction}</p>
      {detail.report.retryAt && <p>Retry commitment: {format(detail.report.retryAt)}</p>}
      <p>Original owner: {detail.report.originalOwnerId} | Original deadline: {format(detail.report.originalDueAt)}</p>
      <p>Deadline basis: {detail.report.originalDeadlineBasis}</p>
      <Notice>This is a self-reported activity. A handoff is not task closure, clinical approval, or evidence of a completed milestone.</Notice>
      {detail.handoff ? <>
        <h3>Recorded handoff</h3>
        <p>{labels[detail.handoff.decision]} — {detail.handoff.finding}</p>
        <p>Reviewer: {detail.handoff.reviewerId} | {format(detail.handoff.recordedAt)}</p>
        {followup && <DelegatedFollowupForm key={detail.report.reportId+':'+followup.status}
          state={followup} caseId={detail.report.caseId}
          path={pathFor(detail.report.caseId)+'/'+encodeURIComponent(detail.report.reportId)+'/followup'}
          session={session} onPendingChange={setLocked} onSessionExpired={onSessionExpired}
          onDenied={()=>{setLocked(false);failure(new ApiError(403));}}
          onSaved={()=>inspect(detail.report.caseId,detail.report.reportId)} />}
      </> : <HandoffForm key={detail.report.reportId} detail={detail}
        session={session} onPendingChange={setLocked}
        onSessionExpired={onSessionExpired}
        onDenied={() => { setLocked(false); failure(new ApiError(403)); }}
        onSaved={async () => {
          setLocked(false);
          await lookup(detail.report.caseId);
          await inspect(detail.report.caseId,detail.report.reportId);
        }} />}
    </Panel>}
  </>;
}

function HandoffForm({ detail,session,onSaved,onPendingChange,onDenied,onSessionExpired }: {
  detail: Detail; session: Session; onSaved: () => Promise<void>;
  onPendingChange: (value: boolean) => void; onDenied: () => void; onSessionExpired: () => void;
}) {
  const [decision,setDecision] = useState<Decision|' '>(' ');
  const [finding,setFinding] = useState('');
  const [pending,setPending] = useState<{key:string;body:{decision:Decision;finding:string}}|null>(null);
  const [busy,setBusy] = useState(false);
  const [error,setError] = useState('');
  const active = useRef(false);

  useEffect(() => {
    if (!pending) return;
    const acknowledge = (event: Event) => {
      if ((event as CustomEvent<{key:string}>).detail?.key !== pending.key) return;
      setPending(null); onPendingChange(false);
    };
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue=''; };
    window.addEventListener(recoveryAcknowledged,acknowledge);
    window.addEventListener('beforeunload',warn);
    return () => {
      window.removeEventListener(recoveryAcknowledged,acknowledge);
      window.removeEventListener('beforeunload',warn);
    };
  },[pending,onPendingChange]);

  async function send(request: NonNullable<typeof pending>) {
    if (active.current) return;
    active.current=true; setBusy(true); setPending(request); onPendingChange(true); setError('');
    try {
      const result=await browserRequest<Handoff>(pathFor(detail.report.caseId)+'/'+
        encodeURIComponent(detail.report.reportId)+'/handoff',{
        method:'POST',csrf:session.csrfToken,write:{key:request.key,version:'new'},body:request.body
      });
      if (result.reportId!==detail.report.reportId || result.caseId!==detail.report.caseId ||
          result.reviewerId!==session.actorId || result.decision!==request.body.decision ||
          result.status!=='handoff_only') throw new Error('Unconfirmed handoff');
      setPending(null); onPendingChange(false); await onSaved();
    } catch (e) {
      if (e instanceof ApiError && e.status===401) { onSessionExpired(); return; }
      if (e instanceof ApiError && e.status===403) { onDenied(); return; }
      if (e instanceof ApiError && [400,409,415,428,429].includes(e.status)) {
        try {
          if ((await browserRequest<RecoverySnapshot>(recoveryPath)).pending===null) {
            setPending(null); onPendingChange(false); setError('Handoff rejected; review the current report.'); return;
          }
        } catch { /* Unknown outcome: retain the original submission. */ }
      }
      setError('Outcome not confirmed. Recover the original handoff; do not create a replacement.');
    } finally { active.current=false; setBusy(false); }
  }
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (pending || active.current || decision===' ' || !finding.trim()) return;
    void send({ key:crypto.randomUUID().replaceAll('-',''),body:{decision,finding:finding.trim()} });
  }
  return <form className="operational-form" onSubmit={submit}>
    <fieldset disabled={busy || pending!==null}>
      <legend>Primary handoff decision</legend>
      <label htmlFor="handoff-decision">Disposition</label>
      <select id="handoff-decision" value={decision} required
        onChange={e => setDecision(e.target.value as Decision|' ')}>
        <option value=" ">Choose a disposition</option>
        <option value="received_for_followup">Received for follow-up</option>
        <option value="needs_correction">Needs correction</option>
      </select>
      <label htmlFor="handoff-finding">Review finding</label>
      <textarea id="handoff-finding" rows={3} required maxLength={4000}
        value={finding} onChange={e => setFinding(e.target.value)} />
      <button type="submit" className="primary-button" disabled={decision===' ' || !finding.trim()}>Record handoff</button>
    </fieldset>
    {error && <p role="alert" className="error-message">{error}</p>}
    {pending && <button className="secondary-button" type="button" disabled={busy}
      onClick={() => void send(pending)}>Retry identical handoff</button>}
  </form>;
}
