import { useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { authorityStatus, purposeLabel, relationships } from './evidence';
import type { AuthorityEntries, AuthorityTarget, CaseEvidence, EvidenceDocument } from './evidence';
import { humanize } from './queue';
import { EmptyState, Panel } from './WorkspaceComponents';

export interface AuthorityScope { personId: string; serviceId: string; purpose: string }

const time = (value: string) => new Date(value).toLocaleString();
const scopeKey = (scope: AuthorityScope) => [scope.personId, scope.serviceId, scope.purpose].join('|');

type Props = {
  data: CaseEvidence; documentsPath: string; busy: boolean;
  open: { scope: AuthorityScope; target: AuthorityTarget } | null;
  onReview: (scope: AuthorityScope) => void; onCancel: () => void; onOpen: (document: EvidenceDocument) => void;
  onDecide: (scope: AuthorityScope, name: string, document: EvidenceDocument, entries: AuthorityEntries) => void;
  onName: (document: EvidenceDocument, name: string, personId: string) => void;
};

// Who may decide for the child. EISC refuses the consent of anybody else.
export function DecisionMakers({ data, documentsPath, busy, open, onReview, onCancel, onOpen, onDecide, onName }: Props) {
  const { required, people, services, decisions } = data.decisionMakers;
  const undecided = people.filter(person => !decisions.some(decision => decision.personId === person.id));
  const listed = decisions.some(decision => open && scopeKey(decision) === scopeKey(open.scope));

  const form = open && <AuthorityForm key={open.target.targetHash + open.target.reviewVersion} target={open.target} busy={busy} onCancel={onCancel}
    documents={data.documents.filter(document => !document.filedByMe)} onOpen={onOpen}
    named={people.find(person => person.id === open.scope.personId)?.documents ?? []}
    onSubmit={(document, entries) => onDecide(open.scope, open.target.target.personName, document, entries)} />;

  return <Panel title="Decision-makers">
    <p>A person can sign a consent for this child only while a decision here says so, for that service and that purpose.
      Being a parent or caregiver is not enough.{!required &&
        ' This case was prepared without intake, so the rule starts with the first decision you record.'}</p>
    {decisions.length === 0 && undecided.length === 0 &&
      <EmptyState message="No document names a possible decision-maker yet. Name the person first." />}

    {decisions.map(decision => {
      const key = scopeKey(decision), status = authorityStatus[decision.status];
      const title = `${decision.personName}: ${humanize(decision.discipline).toLowerCase()}, ${purposeLabel(decision.purpose)}`;
      return <article className="commitment-row" key={key} data-authority={key}>
        <h3>{title}</h3>
        <p><strong>{status.label}</strong> · {relationships[decision.relationship]} · from {decision.validFrom}
          {decision.validUntil ? ` to ${decision.validUntil}` : ', no end date'}</p>
        <p className="muted">{status.meaning}</p>
        {open && scopeKey(open.scope) === key ? form
          : <div className="action-row"><button className="secondary-button" disabled={busy} aria-label={`Review again: ${title}`}
              onClick={() => onReview(decision)}>Review again</button></div>}
        <details>
          <summary>History</summary>
          <ul>{decision.reviews.map(entry => <li key={entry.version}>{authorityStatus[entry.decision].label} by {entry.by}, {time(entry.at)}
            , from {entry.document ?? 'an original reviewed offline'}: {entry.finding}</li>)}</ul>
        </details>
      </article>;
    })}
    {undecided.map(person => <article className="commitment-row" key={person.id} data-authority={person.id}>
      <h3>{person.name}</h3>
      <p><strong>No decision yet</strong></p>
      <p className="muted">{required && 'Cannot sign a consent. '}Nobody has verified this person's authority.</p>
    </article>)}

    {open && !listed ? form : people.length > 0 && services.length > 0 && !open &&
      <ScopeForm data={data} busy={busy} onReview={onReview} />}
    {people.length > 0 && services.length === 0 && <p className="muted">This case has no service yet. A decision is always for one service.</p>}
    {!open && <NameForm documents={data.documents.filter(document => !document.filedByMe && document.status === 'verified')}
      documentsPath={documentsPath} busy={busy} onOpen={onOpen} onName={onName} />}
  </Panel>;
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return <details className="commitment-row"><summary>{title}</summary>{children}</details>;
}

function ScopeForm({ data, busy, onReview }: Pick<Props, 'data' | 'busy' | 'onReview'>) {
  const { people, services, purposes } = data.decisionMakers;
  const [personId, setPersonId] = useState('');
  const [serviceId, setServiceId] = useState('');
  const [purpose, setPurpose] = useState('');
  const [other, setOther] = useState('');

  function submit(event: FormEvent) {
    event.preventDefault();
    onReview({ personId, serviceId, purpose: purpose === 'other' ? other.trim() : purpose });
  }

  return <Section title="Review a person's authority">
    <form className="operational-form" onSubmit={submit}>
      <label htmlFor="authority-person">Person</label>
      <select id="authority-person" required value={personId} disabled={busy} onChange={event => setPersonId(event.target.value)}>
        <option value="">Select a person</option>
        {people.map(person => <option key={person.id} value={person.id}>{person.name} ({person.id})</option>)}
      </select>
      <label htmlFor="authority-service">Service</label>
      <select id="authority-service" required value={serviceId} disabled={busy} onChange={event => setServiceId(event.target.value)}>
        <option value="">Select a service</option>
        {services.map(service => <option key={service.id} value={service.id}>{humanize(service.discipline)} ({service.id})</option>)}
      </select>
      <label htmlFor="authority-purpose">Purpose</label>
      <select id="authority-purpose" required value={purpose} disabled={busy} onChange={event => setPurpose(event.target.value)}>
        <option value="">Select a purpose</option>
        {purposes.map(value => <option key={value} value={value}>{purposeLabel(value)}</option>)}
        <option value="other">Another purpose</option>
      </select>
      {purpose === 'other' && <>
        <label htmlFor="authority-other">Purpose, exactly as the consent will state it</label>
        <input id="authority-other" required maxLength={200} autoComplete="off" value={other} disabled={busy}
          onChange={event => setOther(event.target.value)} />
      </>}
      <div className="action-row"><button type="submit" className="secondary-button" disabled={busy}>Start review</button></div>
    </form>
  </Section>;
}

function NameForm({ documents, documentsPath, busy, onOpen, onName }: {
  documents: EvidenceDocument[]; documentsPath: string; busy: boolean; onOpen: Props['onOpen']; onName: Props['onName'];
}) {
  const [documentId, setDocumentId] = useState('');
  const [name, setName] = useState('');
  const [personId, setPersonId] = useState('');
  const chosen = documents.find(document => document.id === documentId);

  function submit(event: FormEvent) {
    event.preventDefault();
    if (chosen?.openedByMe) onName(chosen, name.trim(), personId.trim());
  }

  return <Section title="Name a person from a document">
    <p className="muted">Use this when a verified document names a possible decision-maker, for example a court letter or a referral.
      It only links the person to this case. It gives no authority.</p>
    {documents.length === 0 ? <p className="muted">No verified document of another person is filed. <Link to={documentsPath}>Go to Documents</Link></p>
      : <form className="operational-form" onSubmit={submit}>
        <label htmlFor="named-document">Document that names the person</label>
        <select id="named-document" required value={documentId} disabled={busy} onChange={event => setDocumentId(event.target.value)}>
          <option value="">Select a document</option>
          {documents.map(document => <option key={document.id} value={document.id}>{document.label}</option>)}
        </select>
        {chosen && <OpenOriginal document={chosen} busy={busy} onOpen={onOpen} />}
        <label htmlFor="named-person">Full name, as the document shows it</label>
        <input id="named-person" required maxLength={200} autoComplete="off" value={name} disabled={busy || !chosen?.openedByMe}
          onChange={event => setName(event.target.value)} />
        <label htmlFor="named-id">Person ID, only if several people have this name</label>
        <input id="named-id" maxLength={64} autoComplete="off" value={personId} disabled={busy || !chosen?.openedByMe}
          onChange={event => setPersonId(event.target.value)} />
        <div className="action-row"><button type="submit" className="secondary-button" disabled={busy || !chosen?.openedByMe}>Name this person</button></div>
      </form>}
  </Section>;
}

function OpenOriginal({ document, busy, onOpen }: { document: EvidenceDocument; busy: boolean; onOpen: Props['onOpen'] }) {
  return <>
    <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
      onClick={() => onOpen(document)}>Open original</button></div>
    {!document.openedByMe && <p className="muted">Open the original first.</p>}
  </>;
}

function AuthorityForm({ target, documents, named, busy, onOpen, onSubmit, onCancel }: {
  target: AuthorityTarget; documents: EvidenceDocument[]; named: string[]; busy: boolean; onOpen: Props['onOpen'];
  onSubmit: (document: EvidenceDocument, entries: AuthorityEntries) => void; onCancel: () => void;
}) {
  const [documentId, setDocumentId] = useState('');
  const [relationship, setRelationship] = useState('');
  const [decision, setDecision] = useState<'' | AuthorityEntries['decision']>('');
  const [validFrom, setValidFrom] = useState('');
  const [validUntil, setValidUntil] = useState('');
  const [finding, setFinding] = useState('');
  const { target: facts } = target;
  const chosen = documents.find(document => document.id === documentId);
  const proves = chosen?.status === 'verified' && named.includes(chosen.id);
  const ready = chosen?.openedByMe && (decision !== 'authorized' || (proves && relationship !== 'unknown'));

  function submit(event: FormEvent) {
    event.preventDefault();
    if (!chosen || !ready || !decision) return;
    onSubmit(chosen, { relationship, decision, validFrom, validUntil: validUntil || null, finding: finding.trim() });
  }

  return <form className="operational-form" aria-label={`Authority of ${facts.personName}`} onSubmit={submit}>
    <dl>
      <dt>Person</dt><dd>{facts.personName} ({facts.personId}), registered as {humanize(facts.personKind).toLowerCase()}</dd>
      <dt>Child</dt><dd>{facts.childName}{facts.childBirthDate && `, born ${facts.childBirthDate}`}</dd>
      <dt>Service and purpose</dt><dd>{humanize(facts.discipline)}, {purposeLabel(facts.purpose)}</dd>
    </dl>
    <label htmlFor="authority-document">Document</label>
    <select id="authority-document" required value={documentId} disabled={busy} onChange={event => setDocumentId(event.target.value)}>
      <option value="">Select the document you decide from</option>
      {documents.map(document => <option key={document.id} value={document.id}>{document.label}{
        named.includes(document.id) ? `, names ${facts.personName}` : ''}</option>)}
    </select>
    {chosen && <OpenOriginal document={chosen} busy={busy} onOpen={onOpen} />}
    {chosen && !proves && <p className="muted">It cannot give authority until it is verified and names {facts.personName}.
      Cancel, then use "Name a person from a document".</p>}

    <label htmlFor="authority-relationship">Relationship to the child, as the document shows it</label>
    <select id="authority-relationship" required value={relationship} disabled={busy} onChange={event => setRelationship(event.target.value)}>
      <option value="">Select the relationship</option>
      {Object.entries(relationships).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor="authority-decision">May this person decide?</label>
    <select id="authority-decision" required value={decision} disabled={busy || !chosen?.openedByMe}
      onChange={event => setDecision(event.target.value as typeof decision)}>
      <option value="">Select your decision</option>
      <option value="authorized" disabled={!proves || relationship === 'unknown'}>Yes, the document gives this person authority</option>
      <option value="hold">Not until an open question is settled</option>
      <option value="revoked">No, the authority ended or was withdrawn</option>
    </select>
    <label htmlFor="authority-from">From this day</label>
    <input id="authority-from" type="date" required value={validFrom} disabled={busy} onChange={event => setValidFrom(event.target.value)} />
    <label htmlFor="authority-until">Last day, empty if the document gives none</label>
    <input id="authority-until" type="date" min={validFrom} value={validUntil} disabled={busy} onChange={event => setValidUntil(event.target.value)} />
    <label htmlFor="authority-finding">What you checked</label>
    <input id="authority-finding" required minLength={12} maxLength={500} autoComplete="off" value={finding}
      disabled={busy || !chosen?.openedByMe} onChange={event => setFinding(event.target.value)} />
    <div className="action-row">
      <button type="submit" className="primary-button" disabled={busy || !ready}>Record decision</button>
      <button type="button" className="secondary-button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
  </form>;
}
