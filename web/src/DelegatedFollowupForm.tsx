import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, browserRequest, recoveryAcknowledged, recoveryPath } from './auth';
import type { RecoverySnapshot, Session } from './auth';
import { Notice } from './WorkspaceComponents';

type LinkReceipt = { eventId: string; recordedAt: string; reportId: string; caseId: string;
  closureAuthority: 'unchanged'; status: 'primary_followup_documented' };
type ReconciliationReceipt = { eventId: string; originalEventId: string; reviewId: string;
  reviewerId: string; recordedAt: string; reportId: string; caseId: string;
  closureAuthority: 'unchanged'; status: 'primary_followup_reconciled' };
export type FollowupState = { reportId: string; status: 'awaiting_handoff' | 'correction_hold' |
  'awaiting_primary_followup' | 'primary_followup_documented' | 'superseded_evidence_hold' |
  'primary_followup_reconciled'; link: LinkReceipt | null; reconciliation?: ReconciliationReceipt };

export default function DelegatedFollowupForm({ state, caseId, path, session, onPendingChange,
  onSessionExpired, onDenied, onSaved }: {
  state: FollowupState; caseId: string; path: string; session: Session;
  onPendingChange: (pending: boolean)=>void; onSessionExpired: ()=>void;
  onDenied: ()=>void; onSaved: ()=>Promise<void>;
}) {
  const [eventId,setEventId]=useState('');
  const [reviewId,setReviewId]=useState('');
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [pending,setPending]=useState<{key:string;body:{eventId:string;reviewId?:string}}|null>(null);
  const active=useRef(false);
  const reconcile=state.status==='superseded_evidence_hold';
  const editable=state.status==='awaiting_primary_followup' || reconcile;
  const labels: Record<FollowupState['status'],string>={
    awaiting_handoff:'Primary handoff required', correction_hold:'Delegated report correction required',
    awaiting_primary_followup:'Awaiting actual primary follow-up',
    primary_followup_documented:'Primary follow-up evidence linked',
    superseded_evidence_hold:'Corrected evidence requires independent reconciliation',
    primary_followup_reconciled:'Independent reconciliation acknowledged'
  };

  useEffect(()=>{
    if (!pending) return;
    const ack=(event:Event)=>{
      if ((event as CustomEvent<{key:string}>).detail?.key!==pending.key) return;
      setPending(null);onPendingChange(false);
    };
    const warn=(event:BeforeUnloadEvent)=>{event.preventDefault();event.returnValue='';};
    window.addEventListener(recoveryAcknowledged,ack);
    window.addEventListener('beforeunload',warn);
    return ()=>{
      window.removeEventListener(recoveryAcknowledged,ack);
      window.removeEventListener('beforeunload',warn);
    };
  },[pending,onPendingChange]);

  async function send(request:NonNullable<typeof pending>) {
    if (active.current) return;
    active.current=true;setBusy(true);setPending(request);onPendingChange(true);setError('');
    try {
      const receipt=await browserRequest<LinkReceipt|ReconciliationReceipt>(
        path+(reconcile?'/reconcile':'/link'),{
          method:'POST',csrf:session.csrfToken,write:{key:request.key,version:'new'},body:request.body
        });
      if (receipt.caseId!==caseId || receipt.reportId!==state.reportId ||
          receipt.eventId!==request.body.eventId || receipt.closureAuthority!=='unchanged' ||
          receipt.status!==(reconcile?'primary_followup_reconciled':'primary_followup_documented') ||
          (reconcile && (!('reviewId' in receipt) || receipt.reviewId!==request.body.reviewId)))
        throw new Error('Unconfirmed follow-up receipt');
      setPending(null);onPendingChange(false);await onSaved();
    } catch (failure) {
      if (failure instanceof ApiError && failure.status===401) {onSessionExpired();return;}
      if (failure instanceof ApiError && failure.status===403) {onDenied();return;}
      if (failure instanceof ApiError && [400,409,415,428,429].includes(failure.status)) {
        try {
          if ((await browserRequest<RecoverySnapshot>(recoveryPath)).pending===null) {
            setPending(null);onPendingChange(false);
            setError('Evidence was not accepted. Verify the exact current record and independent review.');return;
          }
        } catch { /* Preserve unknown outcome. */ }
      }
      setError('Outcome not confirmed. Recover the original submission before retrying.');
    } finally {active.current=false;setBusy(false);}
  }

  return <section>
    <h3>Primary follow-up evidence</h3>
    <p role="status">{labels[state.status]}</p>
    {state.link && <p>Original evidence event: {state.link.eventId} | Linked {new Date(state.link.recordedAt).toLocaleString()}</p>}
    {state.reconciliation && <p>Current reviewed evidence: {state.reconciliation.eventId} |
      Independent review: {state.reconciliation.reviewId} | Reviewer: {state.reconciliation.reviewerId}</p>}
    <Notice>Linking or acknowledging evidence does not close a task, change its deadline or ownership, or confer clinical approval.</Notice>
    {editable && <>
      {reconcile ? <p>Use the exact current corrected event and independently verified historical reconciliation receipt. The original evidence link is retained.</p> :
        <p>First document the actual primary family contact in the <Link to={'/cases/'+encodeURIComponent(caseId)+'/coordinator'}>ordinary case workspace</Link>.
          Include the delegated report reference and your factual finding under Confirmed facts.
          Return here with the exact saved evidence event reference.</p>}
      <form className="operational-form" onSubmit={e=>{
        e.preventDefault();
        if (pending || active.current || !eventId.trim() || (reconcile && !reviewId.trim())) return;
        void send({key:crypto.randomUUID().replaceAll('-',''),
          body:{eventId:eventId.trim(),...(reconcile?{reviewId:reviewId.trim()}:{})}});
      }}>
        <fieldset disabled={busy || pending!==null}>
          <legend>{reconcile?'Acknowledge reviewed correction':'Associate actual primary contact'}</legend>
          <label htmlFor="primary-evidence-event">Evidence event reference</label>
          <input id="primary-evidence-event" required maxLength={200} value={eventId}
            onChange={e=>setEventId(e.target.value)} />
          {reconcile && <>
            <label htmlFor="primary-evidence-review">Independent reconciliation receipt reference</label>
            <input id="primary-evidence-review" required maxLength={200} value={reviewId}
              onChange={e=>setReviewId(e.target.value)} />
          </>}
          <button type="submit" className="primary-button" disabled={!eventId.trim() || (reconcile && !reviewId.trim())}>
            {reconcile?'Acknowledge reviewed correction':'Link primary follow-up evidence'}</button>
        </fieldset>
        {error && <p role="alert" className="error-message">{error}</p>}
        {pending && <button className="secondary-button" type="button" disabled={busy}
          onClick={()=>void send(pending)}>Retry identical evidence submission</button>}
      </form>
    </>}
  </section>;
}
