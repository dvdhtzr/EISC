import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import type { CaseEvent } from './coordinator';
import { workspacePath } from './coordinator';

const reasons = {
  exceptional_family_circumstances: 'Exceptional family circumstances',
  consent_unavailable_after_efforts: 'Consent unavailable despite documented efforts',
  staffing_shortage: 'Staffing shortage (ordinary delay)',
  other: 'Other delay (not an exception)'
} as const;
type Reason = keyof typeof reasons;
type EvidenceType = Reason | 'unsuccessful_effort' | 'cleared';
const labels: Record<EvidenceType, string> = {
  ...reasons, unsuccessful_effort: 'Unsuccessful consent effort', cleared: 'Barrier cleared'
};
const statuses: Record<string,string> = {
  no_exception_report: 'No exception reported',
  ordinary_delay_no_exception: 'Ordinary delay — not an exception',
  repeated_unsuccessful_efforts_not_established: 'Repeated unsuccessful consent efforts not established',
  independent_exception_review_required: 'Independent review required',
  exception_evidence_rejected: 'Independent reviewer rejected evidence',
  reviewed_barrier_reported: 'Barrier evidence independently reviewed',
  reviewed_barrier_cleared: 'Clearance evidence independently reviewed',
  source_revision_hold: 'Source corrected — new report and review required'
};

interface Report {
  revisionId: string; reason: Reason; sourceEvidenceId: string; beganOn: string;
  clearedOn: string | null; clearanceEvidenceId: string | null;
  recordedAt: string; efforts: { evidenceId: string; occurredOn: string }[];
}
interface Attention {
  originalDeadline: { due: string; anchor: string; policyId: string; policyVersion: number };
  originalDeadlineElapsed: boolean; status: string;
  resumeActionRequired: boolean; interimPlanConsiderationRequired: boolean;
}
interface Receipt { version: number; report: Report; atAdmission: Attention }
interface Review {
  id: string; reportRevisionId: string; reviewerId: string; finding: string;
  decision: string; recordedAt: string; version: number; sourceCurrent: boolean;
}
interface Projection { history: Receipt[]; currentSourceEvidence: boolean; currentAttention: Attention | null; reviews: Review[] }

function eventType(event: CaseEvent): EvidenceType | undefined {
  const id = event.confirmedFacts[0]?.id;
  if (event.confirmedFacts.length !== 1 || !id) return undefined;
  if (id === 'referral_consent_effort_unsuccessful') return 'unsuccessful_effort';
  const candidate = id.replace(/^referral_exception_/, '') as EvidenceType;
  return id.startsWith('referral_exception_') && Object.hasOwn(labels, candidate) ? candidate : undefined;
}

export default function ReferralExceptionForm({
  caseId, events, session, blocked, onPendingChange, onSessionExpired, onSaved
}: {
  caseId: string; events: CaseEvent[]; session: Session; blocked: boolean;
  onPendingChange: (pending: boolean) => void; onSessionExpired: () => void; onSaved: (message: string) => void;
}) {
  const [projection,setProjection] = useState<Projection | null>(null);
  const [error,setError] = useState('');
  const [editor,setEditor] = useState<'source' | 'report' | null>(null);
  const [sourceType,setSourceType] = useState<EvidenceType>('exceptional_family_circumstances');
  const [sourceText,setSourceText] = useState('');
  const [time,setTime] = useState('');
  const [predecessor,setPredecessor] = useState<CaseEvent | null>(null);
  const [reason,setReason] = useState<Reason>('exceptional_family_circumstances');
  const [sourceId,setSourceId] = useState('');
  const [began,setBegan] = useState('');
  const [clearance,setClearance] = useState('');
  const [efforts,setEfforts] = useState<string[]>([]);
  const [confirmed,setConfirmed] = useState(false);
  const [busy,setBusy] = useState(false);
  const running=useRef(false);
  const sources=events.filter(e=>eventType(e) && e.authorId===session.actorId);
  const latest=projection?.history.at(-1);
  const attention=projection?.currentAttention;

  useEffect(()=>{
    const controller=new AbortController();
    setProjection(null);
    setError('');
    void browserRequest<Projection>(`${workspacePath(caseId)}/referral-exception`,{signal:controller.signal})
      .then(value=>{if(!controller.signal.aborted) setProjection(value);})
      .catch(failure=>{
        if(controller.signal.aborted) return;
        if(failure instanceof ApiError && failure.status===401) onSessionExpired();
        else setError(failure instanceof ApiError && failure.status===403
          ? 'Exception evidence is not available within your current assignment.'
          : 'An original admitted referral clock is required. Exception evidence is unavailable.');
      });
    return ()=>controller.abort();
  },[caseId,session.actorId,onSessionExpired]);

  function sourceEditor(event?:CaseEvent) {
    setError(''); setConfirmed(false); setEditor('source'); setPredecessor(event ?? null);
    setSourceType(event ? eventType(event)! : 'exceptional_family_circumstances');
    setSourceText(event?.confirmedFacts[0]?.text ?? '');
    setTime(event?.businessEffectiveAt ?? '');
  }

  function reportEditor() {
    setError(''); setConfirmed(false); setEditor('report');
    setReason(latest?.report.reason ?? 'exceptional_family_circumstances');
    setSourceId(latest?.report.sourceEvidenceId ?? '');
    setBegan(latest?.report.beganOn ?? '');
    setClearance(latest?.report.clearanceEvidenceId ?? '');
    setEfforts(latest?.report.efforts.map(e=>e.evidenceId) ?? []);
  }

  async function save(path:string,version:string,body:unknown,message:string) {
    if(running.current || blocked || !confirmed) return;
    running.current=true; setBusy(true); onPendingChange(true); setError('');
    try {
      await browserRequest(`${workspacePath(caseId)}/${path}`,{
        method:'POST',csrf:session.csrfToken,write:{key:crypto.randomUUID(),version},body
      });
      setEditor(null);
      onSaved(message);
    } catch(failure) {
      if(failure instanceof ApiError && failure.status===401) onSessionExpired();
      else setError('Submission not confirmed. Check recovery and current source evidence before retrying.');
    } finally {
      running.current=false; setBusy(false); onPendingChange(false);
    }
  }
  function submitSource(e:FormEvent) {
    e.preventDefault();
    if(!/(Z|[+-]\d\d:\d\d)$/.test(time) || !Number.isFinite(Date.parse(time))) {
      setError('Enter the recorded occurrence timestamp with its UTC offset.'); return;
    }
    void save('referral-exception-source',predecessor?.id ?? 'new',{
      evidenceType:sourceType,text:sourceText.trim(),businessEffectiveAt:time,previousEventId:predecessor?.id ?? null
    },'Exception source recorded. No exception was approved.');
  }
  function submitReport(e:FormEvent) {
    e.preventDefault();
    if(!sources.some(s=>s.id===sourceId && eventType(s)===reason) ||
      (clearance && !sources.some(s=>s.id===clearance && eventType(s)==='cleared')) ||
      efforts.some(id=>!sources.some(s=>s.id===id && eventType(s)==='unsuccessful_effort'))) {
      setError('Select current exact evidence for every reference.'); return;
    }
    void save('referral-exception',String(latest?.version ?? 0),{
      reason,sourceEventId:sourceId,beganOn:began,clearanceEventId:clearance || null,unsuccessfulEffortEventIds:efforts
    },'Exception report recorded. Independent review is separate.');
  }

  const sourceLabel=(event:CaseEvent)=>`${event.businessEffectiveAt.slice(0,10)} — ${event.confirmedFacts[0].text}`;

  return <section className="panel" aria-label="Referral exceptions" data-referral-exception>
    <h2>Referral exceptions and resumption</h2>
    <p>Report documented family barriers and unsuccessful consent efforts. Review never changes the original deadline or approves an interim plan.</p>
    {error && <p role="alert">{error}</p>}
    {!projection && !error && <p>Loading referral exception evidence…</p>}
    {projection && <>
      {attention && <div data-exception-status={attention.status}>
        <h3>{statuses[attention.status] ?? 'Review required'}</h3>
        <p>Original day-45 deadline: <strong>{attention.originalDeadline.due}</strong>
          {attention.originalDeadlineElapsed ? ' — original deadline elapsed' : ''}</p>
        {attention.resumeActionRequired && <p role="status">Barrier clearance reported — resume outstanding work as soon as possible.</p>}
        {attention.interimPlanConsiderationRequired && <p>Consider whether an interim plan is appropriate with the authorized team. This is not approval.</p>}
      </div>}
      {latest && <p>Current report {latest.version}: {labels[latest.report.reason]}, began {latest.report.beganOn}
        {latest.report.clearedOn && `; clearance reported ${latest.report.clearedOn}`}.
        {' '}{latest.report.efforts.length} documented unsuccessful effort(s).</p>}
      {projection.history.length>0 && <details>
        <summary>Retained report and independent review history</summary>
        {[...projection.history].reverse().map(item=><article key={item.report.revisionId}>
          <h4>Report {item.version}: {labels[item.report.reason]}</h4>
          <p>Recorded {item.report.recordedAt}; barrier began {item.report.beganOn}</p>
          <p>Original deadline: {item.atAdmission.originalDeadline.due}; clearance: {item.report.clearedOn ?? 'Not reported'}</p>
          <p>Source: {item.report.sourceEvidenceId}</p>
          <p>Consent efforts: {item.report.efforts.map(e=>e.occurredOn).join(', ') || 'None reported'}</p>
          {projection.reviews.filter(r=>r.reportRevisionId===item.report.revisionId).map(review=><div key={review.id}>
            <p>Independent review {review.version}: {review.decision} — {review.finding}</p>
            <p>Reviewed {review.recordedAt}; reviewer {review.reviewerId}{!review.sourceCurrent && ' — source superseded'}</p>
          </div>)}
        </article>)}
      </details>}
      <details>
        <summary>Current documented source events ({sources.length})</summary>
        {sources.map(event=><article key={event.id}>
          <p><strong>{labels[eventType(event)!]}</strong> — {sourceLabel(event)}</p>
          {event.kind==='written_update' && !editor && !blocked && <button type="button" className="secondary-button"
            onClick={()=>sourceEditor(event)}>Correct source narrative</button>}
        </article>)}
      </details>
      {!editor && !blocked && <div className="actions">
        <button className="secondary-button" onClick={()=>sourceEditor()}>Record exception source</button>
        <button className="secondary-button" onClick={reportEditor}>{latest ? 'Record revised exception report' : 'Record exception report'}</button>
      </div>}
      {editor==='source' && <form className="contact-form" onSubmit={submitSource} data-exception-source-form>
        <h3>{predecessor ? 'Correct source narrative' : 'Record source evidence'}</h3>
        <p>Record what actually happened or was reported. This written update does not represent a completed contact or grant consent.</p>
        <label>Evidence type<select value={sourceType} disabled={!!predecessor || busy}
          onChange={e=>setSourceType(e.target.value as EvidenceType)}>
          {Object.entries(labels).map(([key,label])=><option key={key} value={key}>{label}</option>)}
        </select></label>
        <label>Occurrence timestamp with UTC offset<input required value={time} readOnly={!!predecessor}
          placeholder="2026-09-10T09:00:00-04:00" onChange={e=>setTime(e.target.value)}/></label>
        <label>Documented fact<textarea required maxLength={4000} value={sourceText}
          onChange={e=>setSourceText(e.target.value)}/></label>
        <label><input type="checkbox" checked={confirmed}
          onChange={e=>setConfirmed(e.target.checked)}/> I confirm this is an accurate reported fact.</label>
        <button type="submit" className="primary-button" disabled={busy || blocked || !confirmed || !sourceText.trim()}>Save exception source</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={()=>setEditor(null)}>Cancel</button>
      </form>}
      {editor==='report' && <form className="contact-form" onSubmit={submitReport} data-exception-report-form>
        <h3>{latest ? 'Record revised exception report' : 'Record exception report'}</h3>
        <label>Reported reason<select value={reason} onChange={e=>{setReason(e.target.value as Reason);setSourceId('');}}>
          {Object.entries(reasons).map(([key,label])=><option key={key} value={key}>{label}</option>)}
        </select></label>
        <label>Exact barrier source<select required value={sourceId} onChange={e=>setSourceId(e.target.value)}>
          <option value="">Select current source</option>
          {sources.filter(s=>eventType(s)===reason).map(s=><option key={s.id} value={s.id}>{sourceLabel(s)}</option>)}
        </select></label>
        <label>Barrier began on<input type="date" required value={began} onChange={e=>setBegan(e.target.value)}/></label>
        <fieldset><legend>Documented unsuccessful consent efforts</legend>
          {sources.filter(s=>eventType(s)==='unsuccessful_effort').map(s=><label key={s.id}>
            <input type="checkbox" checked={efforts.includes(s.id)}
              onChange={e=>setEfforts(old=>e.target.checked ? [...old,s.id] : old.filter(id=>id!==s.id))}/>
            {sourceLabel(s)}</label>)}
          {!sources.some(s=>eventType(s)==='unsuccessful_effort') && <p>No current effort sources.</p>}
          {efforts.some(id=>!sources.some(s=>s.id===id)) && <button type="button" className="secondary-button"
            onClick={()=>setEfforts(old=>old.filter(id=>sources.some(s=>s.id===id)))}>Remove superseded effort selections</button>}
        </fieldset>
        <label>Separate clearance source, if reported<select value={clearance} onChange={e=>setClearance(e.target.value)}>
          <option value="">No clearance reported</option>
          {sources.filter(s=>eventType(s)==='cleared').map(s=><option key={s.id} value={s.id}>{sourceLabel(s)}</option>)}
        </select></label>
        <label><input type="checkbox" checked={confirmed}
          onChange={e=>setConfirmed(e.target.checked)}/> I confirm the report links the exact source evidence.</label>
        <button type="submit" className="primary-button" disabled={busy || blocked || !confirmed}>Save exception report</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={()=>setEditor(null)}>Cancel</button>
      </form>}
    </>}
  </section>;
}
