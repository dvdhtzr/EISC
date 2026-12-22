import { useRef,useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError,browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type {
  StaffingService,MonthlyMonitoring,
  MonthlyMonitoringEntry,MonitoringServiceResponse
} from './coordinator';
import { humanize } from './queue';

const questions=[
  ['dailyRoutines','Child progress in daily routines'],
  ['familyStrategies','Strategies the family reports using'],
  ['requestedSupport','Support requested by the family'],
  ['pendingServices','Pending services and staffing concerns'],
  ['preschoolPlanning','Preschool and transition steps'],
  ['coordinationConcerns','Service coordination concerns']
] as const;

type Question=typeof questions[number][0];

function newResponse(
  service:StaffingService
):MonitoringServiceResponse {
  return {
    binding:{
      serviceId:service.serviceId,
      planId:service.planId,
      planVersion:service.planVersion,
      authorizationId:service.authorizationId,
      authorizationVersion:service.authorizationVersion
    },
    delivery:'not_discussed',
    missedVisits:'not_discussed',
    satisfaction:'not_discussed',
    reportedFacts:null
  };
}

function ReportReadback({entry}:{
  entry:MonthlyMonitoringEntry
}) {
  const report=entry.report;

  return <article data-monitoring-version={entry.version}>
    <h5>
      {humanize(report.contactOutcome)} — {entry.reportMonth.slice(0,7)}
    </h5>

    <p>{report.contactFacts}</p>

    {report.contactOutcome==='attempt' ? <p className="muted">
      Contact attempt only. No current family answers established.
    </p> : <>
      <p>Reported family speaker: {report.participantId}</p>

      {report.services.map(item=><div
        key={item.binding.serviceId}
        data-monitoring-response={item.binding.serviceId}>

        <h6>{item.binding.serviceId}</h6>
        <p>Delivery: {humanize(item.delivery)}</p>
        <p>Missed visits: {humanize(item.missedVisits)}</p>
        <p>Satisfaction: {humanize(item.satisfaction)}</p>
        <p>{item.reportedFacts ?? 'No further facts reported.'}</p>
      </div>)}

      {questions.map(([key,label])=><p key={key}>
        <strong>{label}:</strong> {report[key] ?? 'Not discussed'}
      </p>)}
    </>}

    {report.newConcern && <p>
      New outstanding concern: {report.newConcern}
    </p>}

    {report.resolutions.map(item=><p key={item.concernId}>
      Reported resolution of {item.concernId}: {item.reportedResolution}
    </p>)}

    <p>
      Next contact: {report.nextContactOn} — {report.nextContactBasis}
    </p>

    <p className="muted">
      Owner {entry.ownerId}; retained source {entry.sourceEventId}
    </p>
  </article>;
}

export default function MonthlyMonitoringForm({
  caseId,services,monitoring,session,onSessionExpired,blocked
}:{
  caseId:string;
  services:StaffingService[];
  monitoring:MonthlyMonitoring;
  session:Session;
  onSessionExpired:()=>void;
  blocked:boolean;
}) {
  const [editing,setEditing]=useState<
    'conversation' | 'attempt' | null
  >(null);

  const rosterServices=monitoring.currentRoster.flatMap(binding=>{
    const service=services.find(s=>s.serviceId===binding.serviceId);
    return service ? [{...service,...binding}] : [];
  });

  const rosterAvailable=
    rosterServices.length===monitoring.currentRoster.length;

  return <section data-monthly-monitoring={monitoring.status}
    className="evaluation-record">

    <h3>Monthly family monitoring</h3>

    <div className="fact-line">
      <p>Review month: {monitoring.currentMonth.slice(0,7)}</p>
      <p>Status: {humanize(monitoring.status)}</p>

      <p>
        Next contact: {monitoring.nextContactOn ?? 'Not scheduled'}
      </p>

      {monitoring.nextContactOn && <p>
        Owner: {monitoring.nextContactOwnerId}
        {' — '}{monitoring.nextContactBasis}
      </p>}
    </div>

    {monitoring.nextContactOverdue && <p role="alert">
      Recorded next contact is overdue.
    </p>}

    {monitoring.sourceReviewRequired && <p role="alert">
      A retained source has been corrected.
      Review the history before recording a successor.
    </p>}

    <h4>Outstanding questions for the family</h4>

    {monitoring.openConcerns.length===0
      ? <p>No outstanding reported concerns recorded.</p>
      : <ul>{monitoring.openConcerns.map(item=>
          <li key={item.id}>{item.question}</li>
        )}</ul>}

    {monitoring.currentConversation
      ? <ReportReadback entry={monitoring.currentConversation}/>
      : <p role="alert">
          No family conversation recorded for this month.
          Earlier satisfaction is not a current answer.
        </p>}

    <p className="muted">
      The monitoring roster follows the effective signed plan
      and recorded authorization lineage. Historical services
      remain separately readable.
    </p>

    {monitoring.rosterStatus!=='current_plan' && <p role="alert">
      Effective plan roster requires review.
      These records are not established as the current service plan.
    </p>}

    {!rosterAvailable && <p role="alert">
      Service roster changed. Refresh the case before documenting
      a new monitoring conversation.
    </p>}

    {!blocked && !editing && rosterAvailable &&
      !monitoring.sourceReviewRequired &&
      <div className="actions">
        <button type="button" className="primary-button"
          onClick={()=>setEditing('conversation')}>
          Record monthly conversation
        </button>

        <button type="button" className="secondary-button"
          onClick={()=>setEditing('attempt')}>
          Record unsuccessful monitoring attempt
        </button>
      </div>}

    {editing && <MonitoringEditor key={editing}
      {...{caseId,monitoring,session,onSessionExpired}}
      services={rosterServices}
      outcome={editing} onCancel={()=>setEditing(null)}/>}

    {monitoring.history.length>0 && <details>
      <summary>Retained monthly monitoring history</summary>
      {monitoring.history.map(entry=><ReportReadback
        key={entry.version} entry={entry}/>)}
    </details>}
  </section>;
}

function MonitoringEditor({
  caseId,services,monitoring,session,onSessionExpired,outcome,onCancel
}:{
  caseId:string; services:StaffingService[];
  monitoring:MonthlyMonitoring; session:Session;
  onSessionExpired:()=>void;
  outcome:'conversation' | 'attempt';
  onCancel:()=>void;
}) {
  const conversation=outcome==='conversation';

  const [speaker,setSpeaker]=useState('');
  const [reportedAt,setReportedAt]=useState('');
  const [facts,setFacts]=useState('');

  // Intentionally empty at the beginning of every conversation.
  // Never initialize this month's answers from a previous month.
  const [responses,setResponses]=useState(
    ()=>services.map(newResponse));

  const [answers,setAnswers]=useState<Record<Question,string>>({
    dailyRoutines:'',
    familyStrategies:'',
    requestedSupport:'',
    pendingServices:'',
    preschoolPlanning:'',
    coordinationConcerns:''
  });

  const [concern,setConcern]=useState('');
  const [resolutions,setResolutions]=useState<Record<string,string>>({});
  const [nextDate,setNextDate]=useState('');
  const [nextBasis,setNextBasis]=useState('');
  const [confirmed,setConfirmed]=useState(false);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const active=useRef(false);

  const optional=(value:string)=>value.trim() || null;

  function update(
    index:number,values:Partial<MonitoringServiceResponse>
  ) {
    setResponses(items=>items.map((item,i)=>
      i===index ? {...item,...values} : item));
  }

  async function submit(event:FormEvent) {
    event.preventDefault();

    if (active.current || !confirmed) return;

    setError('');

    if (!/(Z|[+-]\d\d:\d\d)$/.test(reportedAt) ||
        !Number.isFinite(Date.parse(reportedAt))) {
      setError('Enter the actual occurrence with an explicit UTC offset.');
      return;
    }

    active.current=true;
    setBusy(true);

    try {
      await browserRequest(
        `${workspacePath(caseId)}/staffing/monitoring`,{
          method:'POST',csrf:session.csrfToken,
          body:{
            contactOutcome:outcome,
            participantId:conversation ? speaker.trim() : null,
            reportedAt:new Date(reportedAt).toISOString(),
            contactFacts:facts.trim(),
            services:conversation ? responses.map(item=>({
              ...item,
              reportedFacts:optional(item.reportedFacts ?? '')
            })) : [],
            dailyRoutines:conversation ? optional(answers.dailyRoutines) : null,
            familyStrategies:conversation ? optional(answers.familyStrategies) : null,
            requestedSupport:conversation ? optional(answers.requestedSupport) : null,
            pendingServices:conversation ? optional(answers.pendingServices) : null,
            preschoolPlanning:conversation ? optional(answers.preschoolPlanning) : null,
            coordinationConcerns:conversation ? optional(answers.coordinationConcerns) : null,
            newConcern:conversation ? optional(concern) : null,
            resolutions:conversation
              ? Object.entries(resolutions)
                  .filter(([,value])=>value.trim())
                  .map(([concernId,value])=>({
                    concernId,reportedResolution:value.trim()
                  }))
              : [],
            nextContactOn:nextDate,
            nextContactBasis:nextBasis.trim()
          },
          write:{
            key:crypto.randomUUID(),
            version:String(monitoring.version)
          }
        });
    } catch (failure) {
      if (failure instanceof ApiError && failure.status===401)
        onSessionExpired();
      else
        setError('Submission not confirmed. Check recovery before retrying.');
    } finally {
      active.current=false;
      setBusy(false);
    }
  }

  return <form className="contact-form"
    data-monitoring-editor={outcome} onSubmit={submit}>

    <h4>{conversation
      ? 'Actual family conversation'
      : 'Unsuccessful monitoring attempt'}</h4>

    {conversation && <label>Case-linked family speaker ID
      <input required maxLength={200} value={speaker}
        onChange={e=>setSpeaker(e.target.value)}/>
    </label>}

    <label>Report occurrence (ISO timestamp with offset)
      <input required value={reportedAt}
        onChange={e=>setReportedAt(e.target.value)}/>
    </label>

    <label>Actual contact facts
      <input required maxLength={2000} value={facts}
        onChange={e=>setFacts(e.target.value)}/>
    </label>

    {conversation && <>
      {responses.map((item,index)=><fieldset
        key={item.binding.serviceId}
        data-monitoring-service={item.binding.serviceId}>

        <legend>{humanize(services[index].discipline)}
          {' — '}{item.binding.serviceId}</legend>

        <p className="muted">
          Recorded schedule: {services[index].frequency};
          {' '}{services[index].durationMinutes} minutes.
          {' '}Authority: {humanize(services[index].planning.status)}
        </p>

        <label>Reported delivery
          <select value={item.delivery}
            onChange={e=>update(index,{delivery:e.target.value})}>
            <option value="not_discussed">Not discussed</option>
            <option value="receiving">Receiving services</option>
            <option value="waiting">Waiting for service</option>
            <option value="interrupted">Interrupted</option>
            <option value="uncertain">Uncertain</option>
          </select>
        </label>

        <label>Reported missed visits
          <select value={item.missedVisits}
            onChange={e=>update(index,{missedVisits:e.target.value})}>
            <option value="not_discussed">Not discussed</option>
            <option value="reported_none">Family reports none</option>
            <option value="reported_missed">Family reports missed visits</option>
          </select>
        </label>

        <label>Current family satisfaction
          <select value={item.satisfaction}
            onChange={e=>update(index,{satisfaction:e.target.value})}>
            <option value="not_discussed">Not discussed</option>
            <option value="satisfied">Family reports satisfaction</option>
            <option value="concern_reported">Concern reported</option>
            <option value="mixed">Mixed response</option>
          </select>
        </label>

        <label>Reported service facts
          <input maxLength={2000}
            required={item.delivery!=='not_discussed' ||
              item.missedVisits!=='not_discussed' ||
              item.satisfaction!=='not_discussed'}
            value={item.reportedFacts ?? ''}
            onChange={e=>update(index,{reportedFacts:e.target.value})}/>
        </label>
      </fieldset>)}

      {questions.map(([key,label])=><label key={key}>
        {label}
        <input maxLength={2000} value={answers[key]}
          onChange={e=>setAnswers(value=>({
            ...value,[key]:e.target.value
          }))}/>
      </label>)}

      <h5>Unresolved concerns</h5>

      {monitoring.openConcerns.map(item=><label key={item.id}>
        {item.question}
        <input maxLength={1000}
          placeholder="Leave blank unless family reports a resolution"
          value={resolutions[item.id] ?? ''}
          onChange={e=>setResolutions(value=>({
            ...value,[item.id]:e.target.value
          }))}/>
      </label>)}

      <label>New outstanding question or concern
        <input maxLength={1000} value={concern}
          onChange={e=>setConcern(e.target.value)}/>
      </label>
    </>}

    {!conversation && <p className="muted">
      An unsuccessful attempt cannot supply service answers,
      family satisfaction or concern resolutions. Existing
      follow-up commitments remain in effect.
    </p>}

    <label>Next contact date
      <input type="date" required value={nextDate}
        onChange={e=>setNextDate(e.target.value)}/>
    </label>

    <label>Next contact basis (family need, plan or policy)
      <input required maxLength={500} value={nextBasis}
        onChange={e=>setNextBasis(e.target.value)}/>
    </label>

    <label>
      <input type="checkbox" checked={confirmed}
        onChange={e=>setConfirmed(e.target.checked)}/>
      I confirm this records actual contact facts. Unknown answers
      have not been inferred or copied from previous months.
    </label>

    {error && <p role="alert">{error}</p>}

    <button type="submit" className="primary-button"
      disabled={!confirmed || busy}>
      Save monitoring report
    </button>

    <button type="button" className="secondary-button"
      disabled={busy} onClick={onCancel}>
      Cancel monitoring report
    </button>
  </form>;
}
