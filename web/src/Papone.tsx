import { useState } from 'react';
import { readCase } from './coordinator';
import type { CaseEvent, PaponeContent, PaponeSigningReview } from './coordinator';

export const emptyPapone: PaponeContent = {
  purpose: null, action: null, participantResponse: null,
  outcome: null, nextSteps: null, evidence: null,
  participantId: null, contactRecipientId: null, evidenceEventId: null
};

export const sections = [
  ['purpose', 'Purpose'], ['action', 'Action'],
  ['participantResponse', 'Participant and actual response'],
  ['outcome', 'Outcome'], ['nextSteps', 'Next steps'], ['evidence', 'Evidence']
] as const;

export function PaponeFields({ value, onChange, events, noConversation,
  correction }: {
  value: PaponeContent; onChange: (next: PaponeContent) => void;
  events: CaseEvent[]; noConversation: boolean; correction: boolean;
}) {
  const people = new Map<string, string>();
  for (const event of events) {
    if (event.participantId) people.set(event.participantId,
      event.papone?.participantName ?? people.get(event.participantId) ?? event.participantId);
  }
  for (const id of [value.participantId, value.contactRecipientId])
    if (id && !people.has(id)) people.set(id, id);

  return <>
    <p className="muted">Use actual reported information only. Leave missing sections
      blank; the saved note will show them as missing. Saving does not sign the note.</p>
    <label htmlFor="papone-recipient">Contact recipient (if known)</label>
    <select id="papone-recipient" value={value.contactRecipientId ?? ''}
      onChange={e => onChange({ ...value, contactRecipientId: e.target.value || null })}>
      <option value="">Not recorded</option>
      {[...people].map(([id,name]) => <option key={id} value={id}>{name}</option>)}
    </select>
    <label htmlFor="papone-participant">Actual participant (if known)</label>
    <select id="papone-participant" disabled={noConversation || correction}
      value={noConversation ? '' : value.participantId ?? ''}
      onChange={e => onChange({ ...value, participantId: e.target.value || null })}>
      <option value="">Not recorded / no participant</option>
      {[...people].map(([id,name]) => <option key={id} value={id}>{name}</option>)}
    </select>
    <p className="muted">Only previously case-linked, verified people are accepted.
      Do not substitute a person who did not participate.</p>
    <div className="form-columns">{sections.map(([field,label]) => <div key={field}>
      <label htmlFor={`papone-${field}`}>{label}</label>
      <textarea id={`papone-${field}`} rows={3} maxLength={4000}
        disabled={field === 'participantResponse' && noConversation}
        value={field === 'participantResponse' && noConversation ? '' : value[field] ?? ''}
        onChange={e => onChange({ ...value, [field]: e.target.value })} />
    </div>)}</div>
    <label htmlFor="papone-evidence-event">Supporting case event (optional)</label>
    <select id="papone-evidence-event" value={value.evidenceEventId ?? ''}
      onChange={e => onChange({ ...value, evidenceEventId: e.target.value || null })}>
      <option value="">No additional event selected</option>
      {events.map(event => <option key={event.id} value={event.id}>
        {event.id} | {event.kind} | {event.businessEffectiveAt}</option>)}
    </select>
    <p className="muted">A supporting event is a reference, not independent document review.</p>
  </>;
}

function noteReviews(event: CaseEvent, reviews: PaponeSigningReview[]) {
  return reviews.filter(review => review.eventId === event.id)
    .sort((a,b) => b.version - a.version);
}

export function paponeText(event: CaseEvent, caseId: string, timeZone: string,
  reviews: PaponeSigningReview[] = []): string {
  const note = event.papone;
  if (!note) return 'No structured PAPONE note recorded.';
  const content = note.content;
  const show = (value: string | null | undefined) => value || '[Not recorded]';
  const noConversation = ['contact_attempt','voicemail','filing'].includes(event.kind);
  const missing = sections.filter(([field]) =>
    !(field === 'participantResponse' && noConversation) && !content[field]).map(([,label]) => label);
  if (!note.serviceRecipientName || !note.authorName) missing.push('Evidence');
  const hold = missing.length || (!noConversation && (!event.participantId || !note.participantName)) ||
    !event.start || !event.end || !note.contactRecipientName;
  const history = noteReviews(event,reviews);
  const latest = history[0];
  const verified = latest?.status === 'verified_external_evidence';
  return [
    verified ? 'PAPONE — REVIEWED EXTERNAL SIGNING EVIDENCE' : 'PAPONE — UNSIGNED MANUAL DOCUMENTATION',
    `Documentation status: ${hold ? 'Missing information — review required' : verified ? 'External signing evidence reviewed; verify before release' : 'Ready for human review; not signed'}`,
    `Case ID: ${caseId}`, `Event ID: ${event.id}`,
    `Previous version: ${show(event.previousEventId)}`,
    `Service recipient: ${show(note.serviceRecipientName)} (${note.serviceRecipientId})`,
    `Contact recipient: ${show(note.contactRecipientName)} (${show(content.contactRecipientId)})`,
    `Actual participant: ${show(note.participantName)} (${show(event.participantId)})`,
    `Activity: ${event.kind} / ${event.channel}`,
    `Activity date/time: ${event.businessEffectiveAt} (agency time zone: ${timeZone})`,
    `Start: ${show(event.start)}`, `End: ${show(event.end)}`,
    `Author: ${show(note.authorName)} (${event.authorId})`,
    `Title: ${note.authorTitle}`, `Created: ${event.stamp.createdAt}`,
    `Known at: ${event.systemKnownAt}`,
    `Signature status: ${latest?.status ?? note.signatureStatus}`,
    `Signing time: ${verified ? show(latest.signedAt) : latest ? '[Not currently verified]' : '[Not signed]'}`,
    ...(history.length ? [
      'External signing review history (newest first):',
      ...history.flatMap(review => [
        `Review: ${review.reviewId} / version ${review.version}`,
        `Recorded decision: ${review.decision}; current evidence status: ${review.status}`,
        `Reviewed at: ${review.reviewedAt}; reviewer: ${review.reviewerId}`,
        `Recorded signing time: ${show(review.signedAt)}; signer: ${show(review.signerId)}`,
        `Signing system: ${show(review.signingSystem)}; policy: ${show(review.policyId)} / ${review.policyVersion ?? '[Not recorded]'}`
      ])
    ] : []), '',
    ...sections.flatMap(([field,label]) => [label,
      field === 'participantResponse' && noConversation
        ? '[No actual response recorded for this activity]' : show(content[field]), '']),
    `Supporting event: ${show(content.evidenceEventId)}`,
    `Source blob: ${show(event.sourceBlobId)}`,
    `Atomic follow-up fact: ${show(note.commitmentFactId)}`,
    `Atomic follow-up due: ${show(note.commitmentDueAt)}`,
    '', 'Confirmed facts:', ...event.confirmedFacts.map(f =>
      `${f.id} (${f.attributedTo}): ${f.text}`), '',
    verified
      ? 'External receipt review is not an EISC-created or cryptographically validated signature, clinical evidence or billing approval.'
      : 'Recorded facts only; not independent clinical evidence, a signature or billing approval.'
  ].join('\n');
}

export function PaponeReview({ event, caseId, timeZone, reviews, historical = false }: {
  event: CaseEvent; caseId: string; timeZone: string; reviews: PaponeSigningReview[]; historical?: boolean;
}) {
  const [message, setMessage] = useState('');
  const [copying, setCopying] = useState(false);
  if (!event.papone) return null;
  const displayedReviews = noteReviews(event,reviews);
  const verified = displayedReviews[0]?.status === 'verified_external_evidence';

  async function copy() {
    setCopying(true); setMessage('');
    try {
      // Recheck current case authorization and exact effective version.
      const current = await readCase(caseId);
      const latest = current.history.events.find(item => item.id === event.id);
      if (!latest?.papone) throw new Error('Version no longer current');
      const reference = latest.papone.content.evidenceEventId;
      const warning = reference && !current.history.events.some(item => item.id === reference)
        ? '\nSupporting event no longer current; review required.' : '';
      const currentReviews = noteReviews(latest,current.paponeSigningReviews);
      if (JSON.stringify(currentReviews) !== JSON.stringify(displayedReviews))
        throw new Error('Signing review changed');
      await navigator.clipboard.writeText(paponeText(latest, caseId, current.timeZone,currentReviews) + warning);
      setMessage(verified ? 'Reviewed note copied. No external submission or EISC signature.'
        : 'Unsigned note copied. No external submission or signature.');
    } catch {
      setMessage('Copy not confirmed. Refresh and verify access and note version.');
    } finally { setCopying(false); }
  }

  return <details data-papone-note={event.id}>
    <summary>{historical ? "Superseded PAPONE version (read only)" : verified
      ? "Review PAPONE note (external signing evidence reviewed)" : "Review PAPONE note (unsigned)"}</summary>
    <pre style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
      {paponeText(event,caseId,timeZone,displayedReviews)}
    </pre>
    {!historical && <button type="button" className="secondary-button" disabled={copying}
      onClick={() => void copy()}>{verified ? "Copy reviewed note" : "Copy unsigned note"}</button>}
    {message && <p role="status">{message}</p>}
  </details>;
}
