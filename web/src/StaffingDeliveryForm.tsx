import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type { StaffingService } from './coordinator';
import { humanize, formatDeadline } from './queue';

type Operation =
  'provider_commitment' | 'plan_start' |
  'missed_start' | 'reported_start' |
  'provider_departure' | 'interruption' | 'reported_resume';

export default function StaffingDeliveryForm({
  caseId,service,session,timeZone,onSessionExpired,blocked
}: {
  caseId:string; service:StaffingService; session:Session;
  timeZone:string; onSessionExpired:()=>void; blocked:boolean;
}) {
  const delivery=service.delivery;
  const [target,setTarget]=useState<{
    operation:Operation; revision:number; providerId:string
  } | null>(null);

  const latest=delivery.history.filter(entry =>
    delivery.history.find(row =>
      row.offerRevision===entry.offerRevision)?.version===entry.version);

  const continuity=latest.find(entry=>entry.offerRevision===0);
  const replacement=delivery.replacement;

  const currentOffers=service.reports.offers.filter(item =>
    item.current && item.response==='selected' &&
    (item.match.matchingVisits ?? 0)>0);

  const canPlan=service.planning.canPrepareStaffing &&
    !service.staffingHistory.requiresReview &&
    !service.reports.preferenceRequiresReview &&
    !delivery.requiresReview;

  return <section className="evaluation-record"
    data-staffing-delivery={service.serviceId}>

    <h4>Provider commitments and service starts</h4>

    <p className="muted">
      Reported commitments and appointments are not independent
      verification of delivery. The original first-visit
      follow-up remains separate.
    </p>

    {delivery.requiresReview && <p role="alert">
      A delivery source has been corrected.
      Review the retained history before recording a successor.
    </p>}

    {replacement.required && <div role="alert"
      data-replacement-status={replacement.searchOpen ? 'search_open' : 'required'}>
      <p><strong>Replacement follow-up required</strong></p>
      <p>Reason: {humanize(replacement.reason ?? '')}</p>
      <p>{replacement.searchOpen
        ? 'A replacement search has been recorded.'
        : 'Review the disruption and open a replacement search if needed.'}</p>
      <p className="muted">
        Original delivery history and service-start commitments remain intact.
      </p>
    </div>}

    {replacement.disruptions.length>0 && <section>
      <h5>Disruption reconciliation</h5>

      {replacement.disruptions.map(item=><article
        key={item.sourceEventId}
        data-disruption-source={item.sourceEventId}
        data-disruption-resolved={String(item.resolved)}>

        <p><strong>{humanize(item.state)}</strong></p>
        <p>Provider: {item.providerId || 'Not established'}</p>
        <p>Original disruption source: {item.sourceEventId}</p>
        <p>{humanize(item.status)}</p>

        {item.verifiedReplacementSourceIds.map(source=>
          <p key={source}>Reviewed delivery source: {source}</p>)}

        {!item.resolved && <p className="muted">
          This disruption remains open. A capacity offer,
          planned appointment or unreviewed report is not resolution.
        </p>}
      </article>)}
    </section>}

    {!target && !blocked && !delivery.requiresReview &&
      service.firstVisitConfirmed && <div className="actions">

      {(!continuity ||
        continuity.report.state==='reported_resume_unverified') && <>
        <button type="button" className="secondary-button"
          onClick={()=>setTarget({
            operation:'interruption',revision:0,providerId:''
          })}>Report service interruption</button>

        <button type="button" className="secondary-button"
          onClick={()=>setTarget({
            operation:'provider_departure',revision:0,providerId:''
          })}>Report departure (provider not established)</button>
      </>}

      {continuity &&
        ['interruption_reported','provider_departure_reported']
          .includes(continuity.report.state) &&
        <button type="button" className="secondary-button"
          onClick={()=>setTarget({
            operation:'reported_resume',revision:0,providerId:''
          })}>Record reported resumption</button>}
    </div>}

    {latest.map(entry => <article key={entry.version}
      data-delivery-offer={entry.offerRevision}>

      <p><strong>{humanize(entry.report.state)}</strong></p>
      <p>Provider: {entry.providerId ||
        'Not established for this service-level report'}</p>
      <p>{entry.offerRevision===0
        ? 'Service-level report; no historical offer asserted'
        : `Offer revision: ${entry.offerRevision}`}</p>

      <p>
        Practitioner: {entry.practitionerId ??
          'Not identified in the reported offer'}
      </p>

      {entry.report.plannedStart && <p>
        Planned appointment:
        {' '}{formatDeadline(entry.report.plannedStart,timeZone)}
      </p>}

      <p className="muted">Source: {entry.sourceEventId}</p>

      {entry.report.state==='missed_start_reported' && <p role="alert">
        Missed start requires follow-up. The original service-start
        commitment has not been reset.
      </p>}

      {entry.report.state==='start_reported_unverified' && <p role="alert">
        Reported start requires independent verification.
      </p>}

      {entry.report.state==='provider_departure_reported' &&
        <p role="alert">
          Reported departure. Do not rely on the departed provider's
          previous offer for current capacity.
        </p>}

      {['reported_resume_unverified','start_reported_unverified']
        .includes(entry.report.state) && (() => {
          const finding=delivery.evidence
            .filter(item=>item.targetEventId===entry.sourceEventId &&
              item.kind==='delivery')
            .sort((a,b)=>b.version-a.version)[0];

          return <p role={finding?.status==='verified' ? undefined : 'alert'}
            data-delivery-review={finding?.status ?? 'pending'}>
            {finding?.status==='verified'
              ? 'Reported delivery independently reviewed. Review '+finding.reviewId
              : 'Independent delivery evidence review required.'}
          </p>;
        })()}

      {!target && !blocked && !delivery.requiresReview && <>
        {entry.offerRevision>0 &&
          entry.report.state!=='provider_departure_reported' &&
          <button type="button" className="secondary-button"
            onClick={()=>setTarget({
              operation:'provider_departure',
              revision:entry.offerRevision,providerId:entry.providerId
            })}>Report provider departure</button>}
        {canPlan &&
          currentOffers.some(o=>o.revision===entry.offerRevision) &&
          ['provider_commitment_reported','missed_start_reported']
            .includes(entry.report.state) &&
          <button type="button" className="secondary-button"
            onClick={()=>setTarget({
              operation:'plan_start',
              revision:entry.offerRevision,providerId:entry.providerId
            })}>Record planned start</button>}

        {entry.report.state==='start_planned' && <>
          <button type="button" className="secondary-button"
            onClick={()=>setTarget({
              operation:'missed_start',
              revision:entry.offerRevision,providerId:entry.providerId
            })}>Record missed start</button>

          <button type="button" className="secondary-button"
            onClick={()=>setTarget({
              operation:'reported_start',
              revision:entry.offerRevision,providerId:entry.providerId
            })}>Record reported start</button>
        </>}
      </>}
    </article>)}

    {!target && !blocked && canPlan && currentOffers
      .filter(item=>!latest.some(entry =>
        entry.providerId===item.offer.providerId &&
        entry.report.state!=='provider_departure_reported'))
      .map(item=><div key={item.revision}>
        <button type="button" className="secondary-button"
          onClick={()=>setTarget({
            operation:'provider_commitment',
            revision:item.revision,providerId:item.offer.providerId
          })}>
          Record provider commitment
        </button>
        <small> {item.offer.providerId} — offer {item.revision}</small>
      </div>)}

    {target && <DeliveryEditor
      {...{caseId,service,session,onSessionExpired,target}}
      onCancel={()=>setTarget(null)}/>}

    {delivery.history.length>0 && <details>
      <summary>Retained delivery report history</summary>
      {delivery.history.map(entry=><p key={entry.version}>
        Version {entry.version}: {humanize(entry.report.state)}
        {' — '}{entry.providerId}, offer {entry.offerRevision}
        {' — '}{formatDeadline(entry.knownAt,timeZone)}
        {' — source '}{entry.sourceEventId}
      </p>)}
    </details>}
  </section>;
}

function DeliveryEditor({
  caseId,service,session,target,onSessionExpired,onCancel
}: {
  caseId:string; service:StaffingService; session:Session;
  target:{operation:Operation;revision:number;providerId:string};
  onSessionExpired:()=>void; onCancel:()=>void;
}) {
  const [speaker,setSpeaker]=useState(target.providerId);
  const [reportedAt,setReportedAt]=useState('');
  const [plannedStart,setPlannedStart]=useState('');
  const [disruption,setDisruption]=useState('');

  const replacementCandidates=
    target.operation==='reported_start'
      ? service.delivery.replacement.disruptions.filter(item=>
          !item.resolved &&
          item.offerRevision>0 &&
          item.offerRevision!==target.revision &&
          service.delivery.history.some(commitment=>
            commitment.offerRevision===target.revision &&
            commitment.report.state==='provider_commitment_reported' &&
            commitment.version>item.version))
      : [];
  const [note,setNote]=useState('');
  const [confirmed,setConfirmed]=useState(false);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const active=useRef(false);

  const providerOnly=['provider_commitment','plan_start']
    .includes(target.operation);

  function timestamp(value:string) {
    if (!/(Z|[+-]\d\d:\d\d)$/.test(value) ||
        !Number.isFinite(Date.parse(value)))
      throw new Error('Enter a timestamp with an explicit UTC offset.');
    return new Date(value).toISOString();
  }

  async function submit(event:FormEvent) {
    event.preventDefault();

    if (active.current || !confirmed) return;

    setError('');

    let body:unknown;

    try {
      body={
        operation:target.operation,offerRevision:target.revision,
        participantId:speaker.trim(),note:note.trim(),
        reportedAt:timestamp(reportedAt),
        plannedStart:target.operation==='plan_start'
          ? timestamp(plannedStart) : null,
        ...(disruption ? {
          replacesDisruptionEventId:disruption
        } : {})
      };
    } catch (failure) {
      setError(failure instanceof Error
        ? failure.message : 'Invalid report.');
      return;
    }

    active.current=true;
    setBusy(true);

    try {
      await browserRequest(
        `${workspacePath(caseId)}/services/${encodeURIComponent(service.serviceId)}/staffing/delivery`,{
          method:'POST',csrf:session.csrfToken,body,
          write:{key:crypto.randomUUID(),
            version:String(service.delivery.version)}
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
    data-delivery-editor={target.operation} onSubmit={submit}>

    <h5>{humanize(target.operation)}</h5>

    <p>{target.revision===0
      ? 'Service-level continuity report. No provider identity is inferred.'
      : `Exact offer ${target.revision} — ${target.providerId}`}</p>

    <label>Reporting participant ID
      <input required readOnly={providerOnly} maxLength={200}
        value={speaker} onChange={e=>setSpeaker(e.target.value)}/>
    </label>

    <label>Report occurrence (ISO timestamp with offset)
      <input required value={reportedAt}
        onChange={e=>setReportedAt(e.target.value)}/>
    </label>

    {target.operation==='plan_start' &&
      <label>Planned appointment (ISO timestamp with offset)
        <input required value={plannedStart}
          onChange={e=>setPlannedStart(e.target.value)}/>
      </label>}

    {replacementCandidates.length>0 && <label>
      Exact provider disruption this start addresses
      <select value={disruption}
        onChange={e=>setDisruption(e.target.value)}>
        <option value="">No replacement relationship asserted</option>

        {replacementCandidates.map(item=>
          <option key={item.sourceEventId}
            value={item.sourceEventId}>
            {item.providerId} — {humanize(item.state)}
            {' — offer '}{item.offerRevision}
          </option>)}
      </select>

      <small>
        This linkage is a reported fact. Independent review and
        compatible capacity are required before reconciliation.
      </small>
    </label>}

    <label>Actual reported facts
      <textarea required maxLength={2000} value={note}
        onChange={e=>setNote(e.target.value)}/>
    </label>

    <label>
      <input type="checkbox" checked={confirmed}
        onChange={e=>setConfirmed(e.target.checked)}/>
      I confirm that this records actual reported facts, not
      independent verification or authorization to bill.
    </label>

    {error && <p role="alert">{error}</p>}

    <button type="submit" className="primary-button" disabled={busy || !confirmed}>
      Save delivery report
    </button>

    <button type="button" className="secondary-button"
      disabled={busy} onClick={onCancel}>Cancel delivery report</button>
  </form>;
}
