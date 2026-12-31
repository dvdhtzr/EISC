import { useState } from 'react';
import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { kindLabels } from './documents';
import { reportedValue, stageTime } from './evidence';
import type { EvidenceDocument, EvidenceEntries, EvidenceItem, EvidenceTarget, SigningSystem } from './evidence';
import { sections } from './Papone';
import { humanize } from './queue';

const time = (value: string) => new Date(value).toLocaleString();

// What EISC holds about the evidence. The original must agree with it.
export function EvidenceFactsList({ item, target }: { item: EvidenceItem; target: EvidenceTarget }) {
  const { target: facts, targetHash } = target;
  const note = facts.note ?? facts.record?.papone_json;
  const reported = reportedValue(item, facts);
  const happened = facts.occurredAt ?? facts.record?.bt_effective_at;
  return <>
    <dl>
      {facts.referralDate && <><dt>Referred on</dt><dd>{facts.referralDate}</dd></>}
      {facts.planEffectiveFrom && <><dt>Plan applies from</dt><dd>{facts.planEffectiveFrom}</dd></>}
      {facts.registered && <><dt>Verified now</dt><dd>{time(facts.registered.occurredAt)}
        {facts.registered.endedAt && ` to ${time(facts.registered.endedAt)}`}, by {facts.registered.reviewerId}</dd></>}
      {reported && <><dt>Reported</dt><dd>{humanize(reported).toLowerCase() === reported ? humanize(reported) : reported}</dd></>}
      {facts.report?.Anchors?.LaterProjectionReference && <><dt>Reason in the report</dt><dd>{facts.report.Anchors.LaterProjectionReference}</dd></>}
      {facts.report?.SourceReference && <><dt>Source in the report</dt><dd>{facts.report.SourceReference}</dd></>}
      {facts.report?.ProviderId && <><dt>Provider</dt><dd>{facts.report.ProviderId}</dd></>}
      {facts.report?.Report && <><dt>Reported for</dt><dd>{time(facts.report.Report.ReportedAt)}</dd></>}
      {facts.reporterId && <><dt>Reported by</dt><dd>{facts.reporterId}</dd></>}
      {happened && <><dt>Happened</dt><dd>{time(happened)}</dd></>}
      {facts.participantName && <><dt>With</dt><dd>{facts.participantName}</dd></>}
      {facts.authorId && <><dt>Written by</dt><dd>{note?.authorName ? `${note.authorName} (${facts.authorId})` : facts.authorId}</dd></>}
      {facts.record && <><dt>Written on</dt><dd>{time(facts.record.created_at)}</dd></>}
      {sections.map(([field, label]) => note?.content?.[field] && <div key={field}><dt>{label}</dt><dd>{note.content[field]}</dd></div>)}
      {facts.facts?.map(fact => <div key={fact.id}><dt>Recorded fact</dt><dd>{fact.text}</dd></div>)}
      {item.area === 'signing' && <><dt>Fingerprint of this note</dt><dd className="export-hash">{targetHash}</dd></>}
    </dl>
    {facts.registered?.consumed && <p className="muted">The coordinator already used this evidence, so it cannot be replaced.</p>}
    {facts.eligibleForVerification === false &&
      <p className="muted">The corrected note changes when this happened or who took part, so it can only be rejected.</p>}
  </>;
}

export function EvidenceForm({ item, target, documents, signingSystems, documentsPath, busy, onOpen, onSubmit, onCancel }: {
  item: EvidenceItem; target: EvidenceTarget; documents: EvidenceDocument[]; signingSystems: SigningSystem[];
  documentsPath: string; busy: boolean; onOpen: (document: EvidenceDocument) => void;
  onSubmit: (document: EvidenceDocument, entries: EvidenceEntries) => void; onCancel: () => void;
}) {
  const [documentId, setDocumentId] = useState('');
  const [decision, setDecision] = useState<'' | EvidenceEntries['decision']>('');
  const [occurredAt, setOccurredAt] = useState('');
  const [endedAt, setEndedAt] = useState('');
  const [signedByAuthor, setSignedByAuthor] = useState(false);
  const [system, setSystem] = useState('');
  const [receipt, setReceipt] = useState('');
  const [noteHash, setNoteHash] = useState('');
  const [finding, setFinding] = useState('');

  const usable = documents.filter(document => !document.filedByMe);
  const chosen = usable.find(document => document.id === documentId);
  const isVisit = item.kind === 'verified_first_visit';
  const verified = decision === 'verified';
  const ready = chosen?.openedByMe && (!verified || chosen.status === 'verified');

  function submit(event: FormEvent) {
    event.preventDefault();
    if (!chosen || !ready || !decision) return;
    const iso = (value: string) => new Date(value).toISOString();
    const policy = signingSystems[Number(system)];
    onSubmit(chosen, {
      decision, finding: finding.trim(),
      ...(verified && item.area === 'stage' && { occurredAt: iso(occurredAt), ...(isVisit && { endedAt: iso(endedAt) }) }),
      ...(verified && item.area === 'signing' && {
        noteHash: noteHash.trim().toLowerCase(), signerId: target.target.authorId, signedAt: iso(occurredAt),
        receipt: receipt.trim(), policyId: policy.policyId, policyVersion: policy.policyVersion
      })
    });
  }

  return <form className="operational-form" onSubmit={submit}>
    <label htmlFor="evidence-document">Document</label>
    <select id="evidence-document" required value={documentId} disabled={busy} onChange={event => setDocumentId(event.target.value)}>
      <option value="">Select the document that proves it</option>
      {usable.map(document => <option key={document.id} value={document.id}>{document.label}, {
        document.status === 'verified' ? kindLabels[document.kind].toLowerCase()
          : document.status === 'rejected' ? 'not usable' : 'not verified yet'}</option>)}
    </select>
    {usable.length === 0 && <p className="muted">No document of another person is filed. <Link to={documentsPath}>Go to Documents</Link></p>}
    {chosen && <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
      onClick={() => onOpen(chosen)}>Open original</button></div>}
    {chosen && !chosen.openedByMe && <p className="muted">Open the original before you decide.</p>}
    {chosen && chosen.status !== 'verified' &&
      <p className="muted">It can only be rejected here until a supervisor has decided what it is. <Link to={documentsPath}>Go to Documents</Link></p>}

    <label htmlFor="evidence-decision">Does it prove this?</label>
    <select id="evidence-decision" required value={decision} disabled={busy || !chosen?.openedByMe}
      onChange={event => setDecision(event.target.value as typeof decision)}>
      <option value="">Select your decision</option>
      <option value="verified" disabled={chosen?.status !== 'verified' || target.target.eligibleForVerification === false}>Yes, it proves this</option>
      <option value="rejected">No, it does not prove this</option>
    </select>

    {verified && item.area === 'stage' && <>
      <label htmlFor="evidence-occurred">{stageTime(item)}</label>
      <input id="evidence-occurred" type="datetime-local" required value={occurredAt} disabled={busy}
        onChange={event => setOccurredAt(event.target.value)} />
      {isVisit && <>
        <label htmlFor="evidence-ended">Visit ended</label>
        <input id="evidence-ended" type="datetime-local" required value={endedAt} disabled={busy}
          onChange={event => setEndedAt(event.target.value)} />
      </>}
    </>}
    {verified && item.area === 'signing' && <>
      <label htmlFor="evidence-system">Signing system</label>
      <select id="evidence-system" required value={system} disabled={busy} onChange={event => setSystem(event.target.value)}>
        <option value="">Select an approved system</option>
        {signingSystems.map((entry, index) => <option key={entry.policyId} value={index}>{entry.system}</option>)}
      </select>
      {signingSystems.length === 0 && <p className="muted">No signing system is approved. It is a policy value.</p>}
      <label htmlFor="evidence-signed">Signed on, as the receipt says</label>
      <input id="evidence-signed" type="datetime-local" step={1} required value={occurredAt} disabled={busy}
        onChange={event => setOccurredAt(event.target.value)} />
      <label htmlFor="evidence-receipt">Receipt number</label>
      <input id="evidence-receipt" required maxLength={200} autoComplete="off" value={receipt} disabled={busy}
        onChange={event => setReceipt(event.target.value)} />
      <label htmlFor="evidence-hash">Note fingerprint, copied from the receipt</label>
      <input id="evidence-hash" required pattern="\s*[0-9a-fA-F]{64}\s*" title="64 characters, 0 to 9 and a to f" autoComplete="off"
        value={noteHash} disabled={busy} onChange={event => setNoteHash(event.target.value)} />
      <label><input type="checkbox" required checked={signedByAuthor} disabled={busy}
        onChange={event => setSignedByAuthor(event.target.checked)} /> The receipt names {target.target.authorId} as the signer</label>
    </>}
    <label htmlFor="evidence-finding">What you checked</label>
    <input id="evidence-finding" required minLength={12} maxLength={500} autoComplete="off" value={finding}
      disabled={busy || !chosen?.openedByMe} onChange={event => setFinding(event.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy || !ready}>Record decision</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}
