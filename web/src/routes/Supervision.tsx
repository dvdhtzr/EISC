import { useEffect, useState } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Task = {taskId:string;kind:string;recordedOwnerId:string;dueAt:string;
  deadlineBasis:string;overdue:boolean;blocked:boolean};
type Case = {caseId:string;referralDate:string;primaryId:string|null;
  assignmentStatus:'assigned'|'unassigned'|'blocked';tasks:Task[]};
type Snapshot = {knownAt:string;timeZone:string;cases:Case[]};
const labels:Record<string,string> = {
  initial_contact:'Initial family contact',initial_appointment:'Initial appointment',
  referral_day_45:'Day-45 follow-up',coordinator_followup:'Coordinator follow-up'
};

export default function Supervision() {
  const {session,onSessionExpired}=useOutletContext<{session:Session;onSessionExpired:()=>void}>();
  const [snapshot,setSnapshot]=useState<Snapshot|null>(null);
  const [error,setError]=useState('');
  const [revision,setRevision]=useState(0);
  const [attentionOnly,setAttentionOnly]=useState(true);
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
      {(attentionOnly?attention:cases).map(c=><Panel key={c.caseId} title={'Case '+c.caseId}>
        <p>Original referral: {c.referralDate}</p>
        {c.assignmentStatus==='unassigned'?<p role="status">Unassigned primary coordinator</p>:
          <p>Primary: {c.primaryId} {c.assignmentStatus==='blocked'&&<strong> — Assignment blocked</strong>}</p>}
        {c.tasks.length===0?<p>No open coordination tasks in this view.</p>:<ul>
          {c.tasks.map(t=><li key={t.taskId} className="commitment-row">
            <strong>{labels[t.kind]??t.kind}</strong>
            <p>Task reference: {t.taskId}</p>
            <p>Recorded owner: {t.recordedOwnerId} | Due: {format(t.dueAt)}</p>
            <p>{t.deadlineBasis}</p>
            {t.overdue&&<strong>Overdue </strong>}{t.blocked&&<strong>Blocked — review assignment</strong>}
          </li>)}
        </ul>}
      </Panel>)}
    </>}
  </>;
}
