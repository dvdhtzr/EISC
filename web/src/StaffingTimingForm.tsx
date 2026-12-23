import { useRef,useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError,browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type {
  StaffingService,StaffingTimingEntry,StaffingTimingDeadline
} from './coordinator';
import { humanize } from './queue';

function Deadline({label,deadline}: {
  label:string; deadline:StaffingTimingDeadline | null
}) {
  return <div>
    <p>{label}: {deadline?.due ?? 'Requires review'}</p>
    {deadline && <p className="muted">
      Anchor {deadline.anchor}; policy {deadline.policyId}
      {' v'}{deadline.policyVersion}; source {deadline.sourceDocumentId}
      {' — '}{deadline.sourceSection}
    </p>}
  </div>;
}

function TimingEntry({entry}: {entry:StaffingTimingEntry}) {
  const a=entry.anchors;
  const c=entry.calculation;

  return <article data-timing-version={entry.version}>
    <h5>Reported timing version {entry.version}</h5>
    <p>Parent signature: {a.parentSignatureOn ?? 'Not established'}</p>
    <p>Written consent: {a.writtenConsentOn ?? 'Not established'}</p>
    <p>Projected initiation: {a.projectedInitiationOn ?? 'Not established'}</p>
    <p>Original authorized start: {c.originalAuthorizedStart ?? 'Not established'}</p>
    <p>Reported later projection: {a.laterProjectionOn ?? 'Not reported'}</p>
    {a.laterProjectionReference && <p>
      Later projection reference: {a.laterProjectionReference}
    </p>}
    <p>Device applicability: {humanize(a.deviceApplicability)}</p>
    <Deadline label="Provisional NYC expectation"
      deadline={c.nycExpectation}/>
    <Deadline label="Provisional state outside limit"
      deadline={c.stateOutsideLimit}/>
    <p>
      Earliest ordinary-policy date: {
        c.earliestOrdinaryPolicyDate ?? 'Not established'
      }
    </p>
    <p>Reported source: {entry.sourceReference}</p>
    <p className="muted">Recorded event: {entry.sourceEventId}</p>
    <ul>
      {c.reviewReasons.map(reason=><li key={reason}>
        {humanize(reason)}
      </li>)}
    </ul>
  </article>;
}

export default function StaffingTimingForm({
  caseId,service,session,onSessionExpired,blocked
}: {
  caseId:string; service:StaffingService; session:Session;
  onSessionExpired:()=>void; blocked:boolean;
}) {
  const timing=service.timingReports;
  const [editing,setEditing]=useState(false);

  return <section className="evaluation-record"
    data-staffing-timing={service.serviceId}>

    <h4>Service-start timing evidence</h4>

    <p role="alert">
      Reported anchors and provisional calculations require independent
      review. Recording another report cannot reset an original deadline.
    </p>

    {timing.sourceReviewRequired && <p role="alert">
      A retained timing source has been corrected. Review required.
    </p>}

    {timing.currentReview && <div
      data-timing-review={timing.currentReview.status}>

      <h5>Independent evidence review</h5>

      <p>Status: {humanize(timing.currentReview.status)}</p>

      {timing.currentReview.evidenceReviewedOrdinaryDate && <p>
        Evidence-reviewed ordinary-policy date: {
          timing.currentReview.evidenceReviewedOrdinaryDate
        }
      </p>}

      {timing.currentReview.exceptionDisposition && <div
        data-exception-disposition={
          timing.currentReview.exceptionDisposition
        }>
        <h6>Independent exception disposition</h6>
        <p>{humanize(timing.currentReview.exceptionDisposition)}</p>

        {timing.currentReview.exceptionReviewId && <p>
          Review: {timing.currentReview.exceptionReviewId}
        </p>}

        <p role="alert">
          An independently reviewed exception document does not
          establish an approved deadline extension. Retain both
          ordinary clocks and obtain applicable policy authority.
        </p>
      </div>}

      {timing.currentReview.outstandingKinds.length>0 && <ul>
        {timing.currentReview.outstandingKinds.map(kind=>
          <li key={kind}>Review required: {humanize(kind)}</li>)}
      </ul>}

      {timing.currentReview.allRequiredEvidenceReviewed &&
        <p className="muted">
          Source evidence has been reviewed. This does not approve
          a policy exception or extend the original deadline.
        </p>}

      {timing.evidence.length>0 && <details>
        <summary>Retained evidence review history</summary>
        {timing.evidence.map(item=><p key={item.reviewId}>
          {humanize(item.kind)} — {humanize(item.status)}
          {' — version '}{item.version}
          {' — report '}{item.targetEventId}
          {' — review '}{item.reviewId}
        </p>)}
      </details>}
    </div>}

    {timing.original ? <>
      <h5>Original retained timing report</h5>
      <TimingEntry entry={timing.original}/>

      {timing.originalReview && <div data-original-timing-review>
        <p>Original review: {humanize(timing.originalReview.status)}</p>

        {timing.originalReview.evidenceReviewedOrdinaryDate && <p>
          Original evidence-reviewed ordinary date: {
            timing.originalReview.evidenceReviewedOrdinaryDate
          }
        </p>}

        {timing.originalReview.exceptionDisposition && <p>
          Original exception disposition: {
            humanize(timing.originalReview.exceptionDisposition)
          }
        </p>}
      </div>}
    </> : <p>No reported timing anchors recorded.</p>}

    {timing.history.length>1 && <details>
      <summary>Subsequent timing reports</summary>
      <p>Later reports do not replace the original timing report.</p>
      {timing.history.filter(entry=>entry.version!==1)
        .map(entry=><TimingEntry key={entry.version} entry={entry}/>)}
    </details>}

    {!editing && !blocked && !timing.sourceReviewRequired &&
      <button type="button" className="secondary-button"
        onClick={()=>setEditing(true)}>
        Record timing evidence
      </button>}

    {editing && <TimingEditor
      {...{caseId,service,session,onSessionExpired}}
      onCancel={()=>setEditing(false)}/>}
  </section>;
}

function TimingEditor({
  caseId,service,session,onSessionExpired,onCancel
}: {
  caseId:string; service:StaffingService; session:Session;
  onSessionExpired:()=>void; onCancel:()=>void;
}) {
  const [signed,setSigned]=useState('');
  const [consent,setConsent]=useState('');
  const [projected,setProjected]=useState('');
  const [later,setLater]=useState('');
  const [laterSource,setLaterSource]=useState('');
  const [device,setDevice]=useState('unknown');
  const [source,setSource]=useState('');
  const [reportedAt,setReportedAt]=useState('');
  const [note,setNote]=useState('');
  const [confirmed,setConfirmed]=useState(false);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const active=useRef(false);

  async function submit(event:FormEvent) {
    event.preventDefault();

    if (active.current || !confirmed) return;
    setError('');

    if (!/(Z|[+-]\d\d:\d\d)$/.test(reportedAt) ||
        !Number.isFinite(Date.parse(reportedAt))) {
      setError('Enter a complete report timestamp with UTC offset.');
      return;
    }

    if (later && (!projected || later<=projected || !laterSource.trim())) {
      setError('A later projection requires its original date and separate source.');
      return;
    }

    active.current=true;
    setBusy(true);

    try {
      await browserRequest(
        `${workspacePath(caseId)}/services/${encodeURIComponent(service.serviceId)}/staffing/timing`,{
          method:'POST',csrf:session.csrfToken,
          body:{
            anchors:{
              parentSignatureOn:signed || null,
              writtenConsentOn:consent || null,
              projectedInitiationOn:projected || null,
              laterProjectionOn:later || null,
              laterProjectionReference:later ? laterSource.trim() : null,
              deviceApplicability:device
            },
            sourceReference:source.trim(),
            note:note.trim(),
            reportedAt:new Date(reportedAt).toISOString()
          },
          write:{
            key:crypto.randomUUID(),
            version:String(service.timingReports.version)
          }
        });
    } catch (failure) {
      if (failure instanceof ApiError && failure.status===401)
        onSessionExpired();
      else setError(
        'Submission not confirmed. Check recovery before retrying.');
    } finally {
      active.current=false;
      setBusy(false);
    }
  }

  return <form className="contact-form"
    data-timing-editor onSubmit={submit}>

    <p>Leave unknown dates blank. Do not infer them from an appointment.</p>

    <label>Reported parent signature date
      <input type="date" value={signed}
        onChange={e=>setSigned(e.target.value)}/>
    </label>

    <label>Reported written consent date
      <input type="date" value={consent}
        onChange={e=>setConsent(e.target.value)}/>
    </label>

    <label>Reported projected initiation date
      <input type="date" value={projected}
        onChange={e=>setProjected(e.target.value)}/>
    </label>

    <label>Reported approved later projection
      <input type="date" value={later}
        onChange={e=>setLater(e.target.value)}/>
    </label>

    {later && <label>Separate later-projection source reference
      <input required maxLength={500} value={laterSource}
        onChange={e=>setLaterSource(e.target.value)}/>
    </label>}

    <label>Device applicability
      <select value={device}
        onChange={e=>setDevice(e.target.value)}>
        <option value="unknown">Requires review</option>
        <option value="ordinary">Ordinary service reported</option>
        <option value="device">Device exception reported</option>
      </select>
    </label>

    <label>Reported source reference
      <input required maxLength={500} value={source}
        onChange={e=>setSource(e.target.value)}/>
    </label>

    <label>Report occurrence (ISO timestamp with offset)
      <input required value={reportedAt}
        onChange={e=>setReportedAt(e.target.value)}/>
    </label>

    <label>Actual reported timing facts
      <input required maxLength={2000} value={note}
        onChange={e=>setNote(e.target.value)}/>
    </label>

    <label>
      <input type="checkbox" checked={confirmed}
        onChange={e=>setConfirmed(e.target.checked)}/>
      I confirm these are reported facts, not independent
      verification or an approved deadline extension.
    </label>

    {error && <p role="alert">{error}</p>}

    <button type="submit" className="primary-button" disabled={!confirmed || busy}>
      Save timing report
    </button>

    <button type="button" className="secondary-button"
      disabled={busy} onClick={onCancel}>Cancel timing report</button>
  </form>;
}
