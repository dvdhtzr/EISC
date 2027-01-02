import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { AssignmentQueue } from '../AssignmentQueue';
import { ClaimQueue } from '../ClaimQueue';
import type { AssignmentQueueData } from '../AssignmentQueue';
import { deadlineLabel } from '../queue';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Task = {taskId:string;kind:string;recordedOwnerId:string;dueAt:string;
  deadlineBasis:string;overdue:boolean;blocked:boolean;serviceId:string|null};
type Case = {caseId:string;referralDate:string;primaryId:string|null;
  assignmentStatus:'assigned'|'unassigned'|'blocked';tasks:Task[]};
type Snapshot = {knownAt:string;timeZone:string;cases:Case[]};
type ExportCase = {caseId:string;status:string;exports:number;lastExportAt:string|null};
type DocumentCase = {caseId:string;status:string;waiting:number;documents:number;names:number;plans:number;consents:number;packet:number;findings:number;changes:number;reviews:number;reviewsLate:number};
type BillingReviewCase = {caseId:string;lines:number;openLines:number};
const labels:Record<string,string> = {
  initial_contact:'Initial family contact',initial_appointment:'Initial appointment',
  referral_day_45:'Day-45 follow-up',coordinator_followup:'Coordinator follow-up',
  confirm_first_visit:'Confirm first visit'
};

export default function Supervision() {
  const {session,onSessionExpired}=useOutletContext<{session:Session;onSessionExpired:()=>void}>();
  const [snapshot,setSnapshot]=useState<Snapshot|null>(null);
  const [error,setError]=useState('');
  const [revision,setRevision]=useState(0);
  const [attentionOnly,setAttentionOnly]=useState(true);
  const [billing,setBilling]=useState<BillingReviewCase[]>([]);
  const [documentCases,setDocumentCases]=useState<DocumentCase[]>([]);
  const [checks,setChecks]=useState<AssignmentQueueData|null>(null);
  const [checksFailed,setChecksFailed]=useState(false);
  const [exportCases,setExportCases]=useState<ExportCase[]>([]);
  useEffect(()=>{
    const controller=new AbortController();
    setSnapshot(null);setError('');
    if (!session.roles.includes('supervisor')) return ()=>controller.abort();
    browserRequest<Snapshot>('/api/workspace/supervision/queue',{signal:controller.signal})
      .then(value=>{if (!controller.signal.aborted) setSnapshot(value);})
      .catch(failure=>{
        if (controller.signal.aborted) return;
        if (failure instanceof ApiError && failure.status===401) onSessionExpired();
        else setError('Unable to load authorized supervision work.');
      });
    setChecks(null);setChecksFailed(false);
    browserRequest<AssignmentQueueData>('/api/workspace/supervision/assignment-checks',{signal:controller.signal})
      .then(value=>{if (!controller.signal.aborted) setChecks(value);})
      .catch(()=>{if (!controller.signal.aborted) {setChecks(null);setChecksFailed(true);}});
    browserRequest<{cases:BillingReviewCase[]}>('/api/workspace/billing/reviews',{signal:controller.signal})
      .then(value=>{if (!controller.signal.aborted) setBilling(value.cases);})
      .catch(()=>{if (!controller.signal.aborted) setBilling([]);});
    browserRequest<{cases:DocumentCase[]}>('/api/workspace/documents/cases',{signal:controller.signal})
      .then(value=>{if (!controller.signal.aborted) setDocumentCases(value.cases);})
      .catch(()=>{if (!controller.signal.aborted) setDocumentCases([]);});
    browserRequest<{cases:ExportCase[]}>('/api/workspace/exports/cases',{signal:controller.signal})
      .then(value=>{if (!controller.signal.aborted) setExportCases(value.cases);})
      .catch(()=>{if (!controller.signal.aborted) setExportCases([]);});
    return ()=>controller.abort();
  },[revision,session.actorId,session.roles,onSessionExpired]);
  if (!session.roles.includes('supervisor')) return <ErrorState message="Supervisor access required."/>;

  const cases=snapshot?.cases??[];
  const attention=cases.filter(c=>c.assignmentStatus!=='assigned'||c.tasks.some(t=>t.overdue||t.blocked));
  const due=cases.flatMap(c=>c.tasks).filter(t=>t.overdue).length;
  const blocked=cases.flatMap(c=>c.tasks).filter(t=>t.blocked).length;
  const format=(date:string)=>new Date(date).toLocaleString(undefined,{timeZone:snapshot?.timeZone});
  function refresh(){setSnapshot(null);setError('');setRevision(v=>v+1);}
  return <>
    <PageHeading title="Supervision work queue" actions={<button className="secondary-button" onClick={refresh}>Refresh supervision queue</button>}/>
    {error && <ErrorState message={error} retry={refresh}/>}
    {!snapshot&&!error&&<LoadingState/>}
    {snapshot&&<>
      <Panel title="Operational attention">
        <p>{due} overdue tasks · {blocked} blocked tasks · {cases.filter(c=>c.assignmentStatus==='unassigned').length} unassigned cases</p>
        <p className="muted">As of {format(snapshot.knownAt)} ({snapshot.timeZone}). Blocked means ownership or required scope is unavailable; original deadlines are unchanged.</p>
        <label><input type="checkbox" checked={attentionOnly} onChange={e=>setAttentionOnly(e.target.checked)}/> Show only cases needing attention</label>
      </Panel>
      {cases.length===0&&<EmptyState message="No currently authorized supervision cases."/>}
      {cases.length>0&&attentionOnly&&attention.length===0&&<EmptyState message="No assignment or deadline attention identified."/>}
      {(attentionOnly?attention:cases).length>0&&<Panel title="Cases"><div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Supervised cases">
          <thead><tr>
            <th scope="col">Case</th><th scope="col">Primary coordinator</th><th scope="col">Task</th>
            <th scope="col">Due</th><th scope="col">Recorded owner</th><th scope="col">Status</th>
          </tr></thead>
          {(attentionOnly?attention:cases).map(c=><tbody key={c.caseId} data-case-id={c.caseId}>
            {(c.tasks.length?c.tasks:[null]).map((t,index)=><tr key={t?.taskId??'none'}>
              {index===0&&<>
                <td data-label="Case" rowSpan={c.tasks.length||1}>
                  <Link to={`/cases/${encodeURIComponent(c.caseId)}/supervision`}>{c.caseId}</Link>
                  <small>Referral {c.referralDate}</small>
                </td>
                <td data-label="Primary" rowSpan={c.tasks.length||1}>
                  {c.primaryId??<span className="attention-item">Unassigned primary coordinator</span>}
                  {c.assignmentStatus==='blocked'&&<span className="attention-item">Assignment blocked</span>}
                </td>
              </>}
              {t?<>
                <td data-label="Task"><strong>{labels[t.kind]??t.kind}</strong><small>{t.serviceId??t.taskId}</small></td>
                <td data-label="Due" className="nowrap">{format(t.dueAt)}<small>{deadlineLabel(t.deadlineBasis)}</small></td>
                <td data-label="Owner">{t.recordedOwnerId}</td>
                <td data-label="Status">
                  {t.overdue&&<span className="task-status overdue">Overdue</span>}
                  {t.blocked&&<span className="attention-item">Blocked: review assignment</span>}
                  {!t.overdue&&!t.blocked&&'On time'}
                </td>
              </>:<td colSpan={4} className="muted">No open coordination tasks in this view.</td>}
            </tr>)}
          </tbody>)}
        </table>
      </div></Panel>}
      {checksFailed&&<ErrorState message="The assignment checks could not be loaded." retry={refresh}/>}
      {checks&&<AssignmentQueue data={checks}/>}
      {documentCases.length>0&&<Panel title="Document review"><div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Document review cases">
          <thead><tr><th scope="col">Case</th><th scope="col">Waiting for a decision</th><th scope="col">All documents</th><th scope="col">Name corrections</th><th scope="col">Family plan</th><th scope="col">Consent</th><th scope="col">Evaluation packet</th><th scope="col">Team and findings</th><th scope="col">Plan changes</th><th scope="col">Plan reviews</th><th scope="col">Evidence</th></tr></thead>
          <tbody>{documentCases.map(c=><tr key={c.caseId}>
            <td data-label="Case"><Link to={`/cases/${encodeURIComponent(c.caseId)}/documents`}
              aria-label={`Documents of ${c.caseId}`}>{c.caseId}</Link></td>
            <td data-label="Waiting">{c.waiting}</td>
            <td data-label="All documents">{c.documents}</td>
            <td data-label="Name corrections"><Link to={`/cases/${encodeURIComponent(c.caseId)}/family`}
              aria-label={`${c.names} waiting, child and family of ${c.caseId}`}>{c.names} waiting</Link></td>
            <td data-label="Family plan"><Link to={`/cases/${encodeURIComponent(c.caseId)}/plan`}
              aria-label={`${c.plans} waiting, family plan of ${c.caseId}`}>{c.plans} waiting</Link></td>
            <td data-label="Consent"><Link to={`/cases/${encodeURIComponent(c.caseId)}/consents`}
              aria-label={`${c.consents} waiting, consent of ${c.caseId}`}>{c.consents} waiting</Link></td>
            <td data-label="Evaluation packet"><Link to={`/cases/${encodeURIComponent(c.caseId)}/packet`}
              aria-label={`${c.packet} waiting, evaluation packet of ${c.caseId}`}>{c.packet} waiting</Link></td>
            <td data-label="Team and findings"><Link to={`/cases/${encodeURIComponent(c.caseId)}/findings`}
              aria-label={`${c.findings} waiting, team and findings of ${c.caseId}`}>{c.findings} waiting</Link></td>
            <td data-label="Plan changes"><Link to={`/cases/${encodeURIComponent(c.caseId)}/changes`}
              aria-label={`${c.changes} waiting, plan changes of ${c.caseId}`}>{c.changes} waiting</Link></td>
            <td data-label="Plan reviews"><Link to={`/cases/${encodeURIComponent(c.caseId)}/follow-up`}
              aria-label={`${c.reviews} due${c.reviewsLate > 0 ? `, ${c.reviewsLate} late` : ''}, plan reviews of ${c.caseId}`}>
              {c.reviews} due{c.reviewsLate > 0 ? `, ${c.reviewsLate} late` : ''}</Link></td>
            <td data-label="Evidence">{c.status==='open'?<Link to={`/cases/${encodeURIComponent(c.caseId)}/evidence`}
              aria-label={`Review evidence of ${c.caseId}`}>Review evidence</Link>:'Case closed'}</td>
          </tr>)}</tbody>
        </table>
      </div></Panel>}
      {billing.length>0&&<Panel title="Billing review"><div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Billing review cases">
          <thead><tr><th scope="col">Case</th><th scope="col">Open billing lines</th><th scope="col">All billing lines</th></tr></thead>
          <tbody>{billing.map(c=><tr key={c.caseId}>
            <td data-label="Case"><Link to={`/cases/${encodeURIComponent(c.caseId)}/billing-review`}
              aria-label={`Review billing of ${c.caseId}`}>{c.caseId}</Link></td>
            <td data-label="Open billing lines">{c.openLines}</td>
            <td data-label="All billing lines">{c.lines}</td>
          </tr>)}</tbody>
        </table>
      </div></Panel>}
      {billing.length>0&&<ClaimQueue path="/api/workspace/claims/review" title="Claims to review" revision={revision}
        onSessionExpired={onSessionExpired}/>}
      {exportCases.length>0&&<Panel title="Reviewer exports"><div className="queue-table-wrap">
        <table className="queue-table data-table" aria-label="Reviewer export cases">
          <thead><tr><th scope="col">Case</th><th scope="col">Status</th><th scope="col">Exports</th><th scope="col">Last prepared</th></tr></thead>
          <tbody>{exportCases.map(c=><tr key={c.caseId}>
            <td data-label="Case"><Link to={`/cases/${encodeURIComponent(c.caseId)}/exports`}
              aria-label={`Reviewer exports of ${c.caseId}`}>{c.caseId}</Link></td>
            <td data-label="Status">{c.status}</td>
            <td data-label="Exports">{c.exports}</td>
            <td data-label="Last prepared">{c.lastExportAt?format(c.lastExportAt):'Never'}</td>
          </tr>)}</tbody>
        </table>
      </div></Panel>}
    </>}
  </>;
}
