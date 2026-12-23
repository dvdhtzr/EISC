import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type { StaffingService, StaffingSlot } from './coordinator';
import { humanize } from './queue';

const weekdays = ['Sunday','Monday','Tuesday','Wednesday','Thursday','Friday','Saturday'];
type Operation = 'preferences' | 'open_search' | 'record_offer' |
  'record_family_choice' | 'open_replacement_search';

function tokens(value: string) {
  return value.split(',').map(x => x.trim()).filter(Boolean);
}

export default function StaffingReportForm({ caseId, service, session,
  timeZone, onSessionExpired, blocked }: {
  caseId: string; service: StaffingService; session: Session;
  timeZone: string; onSessionExpired: () => void; blocked: boolean;
}) {
  const [operation,setOperation] = useState<Operation | null>(null);
  const latest=service.staffingHistory.latest;
  const reports=service.reports;
  const [responseRevision,setResponseRevision]=useState<number | null>(null);
  const coverage=reports.coverage;
  const replacement=service.delivery.replacement;
  const authorityReady=!service.staffingHistory.requiresReview &&
    !service.delivery.requiresReview && service.planning.canPrepareStaffing;

  const canReport=authorityReady &&
    (!service.firstVisitConfirmed || replacement.searchOpen);

  const canOpenReplacement=authorityReady &&
    (service.firstVisitConfirmed
      ? replacement.required && !replacement.searchOpen
      : latest!==null && latest!==undefined &&
        ['offer_reported','choice_reported','offer_declined']
          .includes(latest.state));

  return <section className="evaluation-record" data-staffing-reports={service.serviceId}>
    <h4>Family preferences and staffing offers</h4>
    {reports.preference ? <>
      <p>Reported family preferences (version {reports.preference.version})</p>
      {reports.preferenceRequiresReview ? <p role="alert">Preference source requires review.</p> : <>
        <p>Modes: {reports.preference.preferences.allowedModes.join(', ') || 'No reported constraint'}</p>
        <p>Locations: {reports.preference.preferences.allowedLocations.join(', ') || 'No reported constraint'}</p>
        <p>Language: {reports.preference.preferences.requiredLanguage || 'No reported constraint'}</p>
        {reports.preference.preferences.availability.map((s,i) =>
          <p key={i}>{weekdays[s.day]} {s.start.slice(0,5)}–{s.end.slice(0,5)}</p>)}
        <p className="muted">Source: {reports.preference.preferences.sourceEventId}</p>
      </>}
    </> : <p>Family preferences not yet assessed.</p>}
    <div data-staffing-coverage={coverage.status}>
      <h5>Combined reported weekly capacity</h5>
      {coverage.potentialVisits===null ? <p>
        Review service authority and family preferences before comparing capacity.
      </p> : <>
        <p>
          Potential compatible visits: {coverage.potentialVisits};
          unmatched potential need: {coverage.remainingPotentialVisits}
        </p>
        <p>
          Family-selected compatible visits: {coverage.familySelectedVisits};
          remaining selected need: {coverage.remainingSelectedVisits}
        </p>
      </>}
      {coverage.commonAvailableFrom && <p>
        Common possible start: {coverage.commonAvailableFrom}
      </p>}
      {coverage.competingSlots && <p role="alert">
        Competing time slots were counted only once.
      </p>}
      {coverage.unidentifiedPractitionerOffers>0 && <p role="alert">
        One or more compatible offers have an unidentified practitioner.
      </p>}
      <p className="muted">
        Potential capacity and reported family selections are not confirmed
        provider commitments, approved assignments or verified delivery.
      </p>
    </div>
    {reports.offers.map(item => <article key={item.revision} data-offer-revision={item.revision}>
      <h5>Reported offer {item.revision}{item.current ? ' (current report)' : ' (history)'}</h5>
      <p>Provider: {item.offer.providerId}</p>
      <p>Practitioner: {item.offer.practitionerId || 'Not identified'}</p>
      <p>{item.offer.mode} / {item.offer.location}; available from {item.offer.availableFrom}</p>
      <p>Languages: {item.offer.languages.join(', ') || 'Not reported'}</p>
      <p>Expires: {new Date(item.offer.expiresAt).toLocaleString(undefined,{timeZone})}</p>
      {item.offer.visits.map((s,i) => <p key={i}>{weekdays[s.day]} {s.start.slice(0,5)}–{s.end.slice(0,5)}</p>)}
      <p>Match: {humanize(item.match.status)}</p>
      {item.current && item.match.matchingVisits!==null && <p>
        {item.match.matchingVisits} compatible reported weekly visits;{' '}
        {item.match.remainingVisits} remaining weekly visits
      </p>}
      <p>Family response: {humanize(item.response)}</p>
      <p className="muted">Source: {item.offer.sourceEventId}</p>
      {!blocked && !operation && canReport && item.canRespond &&
        <button type="button" className="secondary-button" onClick={() => {
          setResponseRevision(item.revision);
          setOperation('record_family_choice');
        }}>Record family response</button>}
    </article>)}
    <p className="muted">Compatible capacity is not confirmed provider acceptance, an assignment, a delivered visit or billing authority. Slots are in {timeZone}.</p>
    {!blocked && !operation && <div className="actions">
      <button type="button" className="secondary-button" onClick={() => setOperation('preferences')}>Record family preferences</button>
      {canReport && !service.firstVisitConfirmed && !latest && <button type="button" className="secondary-button" onClick={() => setOperation('open_search')}>Open staffing search</button>}
      {canReport && latest && ['searching','replacement_searching','offer_reported','choice_reported','offer_declined'].includes(latest.state) &&
        <button type="button" className="secondary-button" onClick={() => setOperation('record_offer')}>Record provider offer</button>}

      {canOpenReplacement &&
        <button type="button" className="secondary-button" onClick={() => setOperation('open_replacement_search')}>Open replacement search</button>}
    </div>}
    {!canReport && <p>
      New staffing requires current authority and either an unresolved
      first visit or an explicit replacement search after a disruption.
    </p>}
    {operation && <ReportEditor key={operation}
      {...{caseId,service,session,timeZone,onSessionExpired,operation,responseRevision}}
      onCancel={() => { setOperation(null); setResponseRevision(null); }} />}
  </section>;
}

function ReportEditor({caseId,service,session,timeZone,onSessionExpired,operation,responseRevision,onCancel}: {
  caseId:string; service:StaffingService; session:Session; timeZone:string;
  onSessionExpired:()=>void; operation:Operation;
  responseRevision:number | null; onCancel:()=>void;
}) {
  const [participantId,setParticipant]=useState('');
  const [note,setNote]=useState('');
  const [reportedAt,setReportedAt]=useState('');
  const [modes,setModes]=useState('');
  const [locations,setLocations]=useState('');
  const [language,setLanguage]=useState('');
  const [slots,setSlots]=useState<StaffingSlot[]>([]);
  const [practitioner,setPractitioner]=useState('');
  const [availableFrom,setAvailableFrom]=useState('');
  const [expiresAt,setExpiresAt]=useState('');
  const [choice,setChoice]=useState('');
  const [confirmed,setConfirmed]=useState(false);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const active=useRef(false);
  const preference=operation==='preferences';
  const offer=operation==='record_offer';
  const response=operation==='record_family_choice';
  const needsSpeaker=preference || offer || response;
  const current=service.reports.offers.find(x=>x.revision===responseRevision && x.canRespond);

  function updateSlot(i:number, patch:Partial<StaffingSlot>) {
    setSlots(values=>values.map((s,index)=>index===i ? {...s,...patch}:s));
  }
  function timestamp(value:string) {
    if (!/(Z|[+-]\d\d:\d\d)$/.test(value) || !Number.isFinite(Date.parse(value)))
      throw new Error('Enter a complete timestamp with Z or explicit UTC offset.');
    return new Date(value).toISOString();
  }
  async function submit(event:FormEvent) {
    event.preventDefault();
    if (active.current || !confirmed) return;
    if (response && !current) {
      setError('The selected offer is no longer available for a response.');
      return;
    }
    setError('');
    let body:unknown;
    try {
      const at=timestamp(reportedAt);
      const serializedSlots=slots.map(s=>({...s,start:s.start.slice(0,5)+':00',end:s.end.slice(0,5)+':00'}));
      if (preference) {
        body={ participantId:participantId.trim(),note:note.trim(),reportedAt:at,
          allowedModes:tokens(modes),allowedLocations:tokens(locations),availability:serializedSlots,
          requiredLanguage:language.trim(),constraintsConfirmed:true };
      } else {
        body={operation,participantId:needsSpeaker?participantId.trim():null,note:note.trim(),reportedAt:at,
          offer:offer ? {authorizationId:service.planning.authorizationId,
            authorizationVersion:service.planning.authorizationVersion,
            practitionerId:practitioner.trim()||null,mode:modes.trim(),location:locations.trim(),
            languages:tokens(language),visits:serializedSlots,availableFrom,expiresAt:timestamp(expiresAt)}:null,
          offerRevision:response?current?.revision:null,choice:response?choice:null};
      }
    } catch (e) { setError(e instanceof Error?e.message:'Invalid reported facts.'); return; }
    active.current=true;
    setBusy(true);
    try {
      await browserRequest(`${workspacePath(caseId)}/services/${encodeURIComponent(service.serviceId)}/staffing/${preference?'preferences':'report'}`, {
        method:'POST',csrf:session.csrfToken,body,
        write:{key:crypto.randomUUID(),version:String(preference?service.reports.preferenceVersion:service.staffingHistory.latest?.revision??0)}
      });
      // RecoveryBoundary retains settlement and refreshes this workspace.
    } catch (failure) {
      if (failure instanceof ApiError && failure.status===401) onSessionExpired();
      else setError('Submission not confirmed. Check the recovery status before retrying.');
    } finally { active.current=false; setBusy(false); }
  }
  return <form className="contact-form" data-staffing-editor={operation} onSubmit={submit}>
    <h5>{humanize(operation)}</h5>
    {operation==='open_replacement_search' && <p role="alert">
      This starts a new search cycle. Previous offers and family responses
      remain in history but are excluded from the new cycle.
    </p>}
    {needsSpeaker && <label>{offer?'Reporting provider ID':'Case-linked family speaker ID'}
      <input required maxLength={200} value={participantId} onChange={e=>setParticipant(e.target.value)}/></label>}
    <label>Report occurrence (ISO timestamp with offset)
      <input required placeholder="2026-12-14T15:00:00-05:00" value={reportedAt} onChange={e=>setReportedAt(e.target.value)}/></label>
    <label>Actual reported facts
      <textarea required maxLength={2000} value={note} onChange={e=>setNote(e.target.value)}/></label>
    {(preference || offer) && <>
      <label>{preference?'Allowed modes (comma separated)':'Offered mode'}
        <input required={offer} value={modes} onChange={e=>setModes(e.target.value)}/></label>
      <label>{preference?'Allowed locations (comma separated)':'Offered location'}
        <input required={offer} value={locations} onChange={e=>setLocations(e.target.value)}/></label>
      <label>{preference?'Required language code':'Reported language codes (comma separated)'}
        <input value={language} onChange={e=>setLanguage(e.target.value)}/></label>
      {offer && <>
        <label>Practitioner ID (blank if unknown)<input value={practitioner} onChange={e=>setPractitioner(e.target.value)}/></label>
        <label>Available from<input required type="date" value={availableFrom} onChange={e=>setAvailableFrom(e.target.value)}/></label>
        <label>Offer expiry (ISO timestamp with offset)<input required value={expiresAt} onChange={e=>setExpiresAt(e.target.value)}/></label>
      </>}
      <fieldset><legend>{preference?'Family availability':'Proposed weekly visit slots'} ({timeZone})</legend>
        {slots.map((slot,i)=><div key={i} data-staffing-slot={i}>
          <label>Day {i+1}<select value={slot.day} onChange={e=>updateSlot(i,{day:Number(e.target.value)})}>
            {weekdays.map((day,n)=><option key={day} value={n}>{day}</option>)}
          </select></label>
          <label>Start {i+1}<input required type="time" value={slot.start} onChange={e=>updateSlot(i,{start:e.target.value})}/></label>
          <label>End {i+1}<input required type="time" value={slot.end} onChange={e=>updateSlot(i,{end:e.target.value})}/></label>
          <button type="button" className="text-button" onClick={()=>setSlots(values=>values.filter((_,n)=>n!==i))}>Remove slot {i+1}</button>
        </div>)}
        <button type="button" className="secondary-button" disabled={slots.length>=42} onClick={()=>setSlots(values=>[...values,{day:1,start:'',end:''}])}>Add weekly slot</button>
      </fieldset>
    </>}
    {response && <label>Actual response to offer {current?.revision}
      <select required value={choice} onChange={e=>setChoice(e.target.value)}><option value="">Select response</option><option value="accept">Family reports acceptance</option><option value="decline">Family reports decline</option></select></label>}
    <label><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)}/>
      {preference?'I confirm each constraint was assessed; blank categories mean no reported constraint.':'I confirm this records actual reported facts, not a provider assignment or verified visit.'}</label>
    {error && <p role="alert">{error}</p>}
    <button type="submit" className="primary-button" disabled={busy || !confirmed || (offer&&slots.length===0)}>Save staffing report</button>
    <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel staffing report</button>
  </form>;
}
