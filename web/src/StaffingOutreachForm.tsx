import { useRef,useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError,browserRequest } from './auth';
import type { Session } from './auth';
import { workspacePath } from './coordinator';
import type { StaffingService } from './coordinator';
import { humanize } from './queue';

export default function StaffingOutreachForm({
  caseId,service,session,onSessionExpired,blocked
}: {
  caseId:string; service:StaffingService; session:Session;
  onSessionExpired:()=>void; blocked:boolean;
}) {
  const outreach=service.outreach;
  const [editing,setEditing]=useState(false);

  const eligible=
    service.planning.canPrepareStaffing &&
    service.staffingHistory.latest!==null &&
    !service.staffingHistory.requiresReview &&
    !service.delivery.requiresReview &&
    !outreach.sourceReviewRequired &&
    (!service.firstVisitConfirmed ||
      service.delivery.replacement.searchOpen);

  return <section className="evaluation-record"
    data-staffing-outreach={service.serviceId}>

    <h4>Least-disclosure provider outreach</h4>

    <p>
      Check general capacity before sharing any family information.
      A directory entry or capacity lead is not an actual staffing offer.
    </p>

    <p className="muted">
      Identifying disclosure is not available through this workflow.
      No message is sent by EISC.
    </p>

    {outreach.sourceReviewRequired && <p role="alert">
      A retained outreach source requires review.
    </p>}

    {!blocked && eligible && !editing &&
      <button type="button" className="secondary-button"
        onClick={()=>setEditing(true)}>
        Prepare or record capacity outreach
      </button>}

    {!eligible && <p className="muted">
      A current authorized staffing or replacement search is required.
    </p>}

    {editing && <OutreachEditor
      {...{caseId,service,session,onSessionExpired}}
      onCancel={()=>setEditing(false)}/>}

    {outreach.history.length>0 && <details>
      <summary>Retained outreach history</summary>

      {outreach.history.map(entry=><article
        key={entry.version} data-outreach-version={entry.version}>

        <h5>{humanize(entry.report.outcome)}</h5>
        <p>Recipient: {entry.report.recipientId}</p>
        <p>Channel: {humanize(entry.report.channel)}</p>
        <p>Reported occurrence: {entry.report.reportedAt}</p>
        <p>Reported recipient approval: {
          entry.report.recipientApprovalReference
        }</p>
        <p>Reported channel approval: {
          entry.report.channelApprovalReference
        }</p>
        <p>Purpose: Generic capacity inquiry only</p>
        <p>Internal facts: {entry.report.internalNote}</p>

        {entry.capacityLeadOnly && <p role="alert">
          General capacity lead only. Record a separate exact
          structured staffing offer before assessing compatibility.
        </p>}

        <p className="muted">
          Owner {entry.ownerId}; search revision {entry.searchRevision};
          source {entry.sourceEventId}
        </p>
      </article>)}
    </details>}
  </section>;
}

function OutreachEditor({
  caseId,service,session,onSessionExpired,onCancel
}: {
  caseId:string; service:StaffingService; session:Session;
  onSessionExpired:()=>void; onCancel:()=>void;
}) {
  const [recipient,setRecipient]=useState('');
  const [channel,setChannel]=useState('');
  const [recipientReference,setRecipientReference]=useState('');
  const [channelReference,setChannelReference]=useState('');
  const [approved,setApproved]=useState(false);
  const [nonIdentifying,setNonIdentifying]=useState(false);
  const [outcome,setOutcome]=useState('');
  const [reportedAt,setReportedAt]=useState('');
  const [note,setNote]=useState('');
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const active=useRef(false);

  const ready=approved && nonIdentifying &&
    !!recipient.trim() && !!channel &&
    !!recipientReference.trim() && !!channelReference.trim();

  async function submit(event:FormEvent) {
    event.preventDefault();

    if (active.current || !ready) return;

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
        `${workspacePath(caseId)}/services/${encodeURIComponent(service.serviceId)}/staffing/outreach`,{
          method:'POST',
          csrf:session.csrfToken,
          body:{
            recipientId:recipient.trim(),
            channel,
            recipientApprovalReference:recipientReference.trim(),
            channelApprovalReference:channelReference.trim(),
            disclosureBasis:'generic_capacity_only',
            recipientAndChannelConfirmed:approved,
            noIdentifyingInformationConfirmed:nonIdentifying,
            outcome,
            reportedAt:new Date(reportedAt).toISOString(),
            internalNote:note.trim()
          },
          write:{
            key:crypto.randomUUID(),
            version:String(service.outreach.version)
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
    data-outreach-editor onSubmit={submit}>

    <label>Verified staff recipient ID
      <input required maxLength={200}
        value={recipient}
        onChange={e=>setRecipient(e.target.value)}/>
    </label>

    <label>Reported recipient approval reference
      <input required maxLength={500}
        value={recipientReference}
        onChange={e=>setRecipientReference(e.target.value)}/>
    </label>

    <label>Approved outreach channel
      <select required value={channel}
        onChange={e=>setChannel(e.target.value)}>

        <option value="">Choose an approved channel</option>
        <option value="phone">Phone</option>
        <option value="approved_portal">Approved provider portal</option>
        <option value="secure_email">Approved secure email</option>
      </select>
    </label>

    <label>Reported channel approval reference
      <input required maxLength={500}
        value={channelReference}
        onChange={e=>setChannelReference(e.target.value)}/>
    </label>

    <label>
      <input type="checkbox" checked={approved}
        onChange={e=>setApproved(e.target.checked)}/>
      I have checked the recipient and channel against the
      applicable agency approval.
    </label>

    <label>
      <input type="checkbox" checked={nonIdentifying}
        onChange={e=>setNonIdentifying(e.target.checked)}/>
      No identifying family information, combined identifying
      constraints, case number or internal notes will be disclosed.
    </label>

    {ready && <div data-outreach-generic-inquiry>
      <h5>Generic capacity inquiry</h5>
      <p>{service.outreach.genericInquiry}</p>
      <p className="muted">
        Use only through the separately approved channel.
        Do not forward this workspace or its internal notes.
      </p>
    </div>}

    <label>Reported outreach outcome
      <select required value={outcome}
        onChange={e=>setOutcome(e.target.value)}>

        <option value="">Choose actual outcome</option>
        <option value="planned">Planned, not contacted</option>
        <option value="reported_no_response">Attempted, no response</option>
        <option value="reported_capacity_lead">General capacity lead</option>
        <option value="reported_no_capacity">No capacity reported</option>
        <option value="reported_redirected">Redirected to another contact</option>
        <option value="disclosure_review_required">Disclosure review required</option>
      </select>
    </label>

    <label>Report occurrence (ISO timestamp with offset)
      <input required value={reportedAt}
        onChange={e=>setReportedAt(e.target.value)}/>
    </label>

    <label>Internal outreach facts (not for disclosure)
      <input required maxLength={2000} value={note}
        onChange={e=>setNote(e.target.value)}/>
    </label>

    {error && <p role="alert">{error}</p>}

    <button type="submit" className="primary-button" disabled={!ready || busy}>
      Save outreach report
    </button>

    <button type="button" className="secondary-button"
      disabled={busy} onClick={onCancel}>
      Cancel outreach report
    </button>
  </form>;
}
