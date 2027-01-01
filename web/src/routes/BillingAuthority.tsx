import { useCallback, useEffect, useRef, useState } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { rejectionReason } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';
import { Submit } from '../TransitionForms';
import { authorityKinds, basisLabels, period, routeLabels } from '../billingAuthority';
import { disciplineLabels } from '../policyValues';
import type { AuthorityBasis, AuthorityKind, AuthorityRecord, BillingAuthorityPage, PayerRoute } from '../billingAuthority';

type Context = { session: Session; onSessionExpired: () => void };
type Content = {
  kind: AuthorityKind; name: string | null; providerNumber: string | null; discipline: string | null; route: PayerRoute | null;
  accountId: string | null; endsId: string | null; startsOn: string | null; endsOn: string | null;
  reference: string; basis: AuthorityBasis; note: string | null;
};

const root = '/api/workspace/billing-authority';
const newId = () => crypto.randomUUID().replaceAll('-', '');

export default function BillingAuthority() {
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => role === 'admin' || role === 'supervisor')
    ? <AuthorityWorkspace {...context} />
    : <ErrorState message="Administrator or supervisor access required." />;
}

function details(record: AuthorityRecord, people: Map<string, string>): string {
  switch (record.kind) {
    case 'entity': return `${record.name}, provider number ${record.providerNumber}`;
    case 'enrollment': return record.route ? routeLabels[record.route] : '';
    case 'rendering': return people.get(record.accountId ?? '') ?? record.accountId ?? '';
    case 'provider': return `${record.name}, ${disciplineLabels[record.discipline ?? ''] ?? record.discipline}, provider number ${record.providerNumber}`;
    default: return '';
  }
}

function BasisField({ value, set, busy, id }: { value: AuthorityBasis | ''; set: (v: AuthorityBasis) => void; busy: boolean; id: string }) {
  return <>
    <label htmlFor={id}>Basis</label>
    <select id={id} required value={value} disabled={busy} onChange={e => set(e.target.value as AuthorityBasis)}>
      <option value="">Choose</option>
      {Object.entries(basisLabels).map(([v, label]) => <option key={v} value={v}>{label}</option>)}
    </select>
  </>;
}

function RecordForm({ page, busy, onSubmit }: { page: BillingAuthorityPage; busy: boolean; onSubmit: (c: Content) => void }) {
  const [kind, setKind] = useState<Exclude<AuthorityKind, 'end'> | ''>('');
  const [name, setName] = useState('');
  const [provider, setProvider] = useState('');
  const [discipline, setDiscipline] = useState('');
  const [route, setRoute] = useState<PayerRoute | ''>('');
  const [account, setAccount] = useState('');
  const [starts, setStarts] = useState('');
  const [ends, setEnds] = useState('');
  const [reference, setReference] = useState('');
  const [basis, setBasis] = useState<AuthorityBasis | ''>('');
  const [note, setNote] = useState('');
  const named = kind === 'entity' || kind === 'provider';
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!kind || !basis) return;
    onSubmit({
      kind, name: named ? name.trim() : null, providerNumber: named ? provider.trim() : null,
      discipline: kind === 'provider' ? discipline : null,
      route: kind === 'enrollment' && route ? route : null, accountId: kind === 'rendering' ? account : null,
      endsId: null, startsOn: starts, endsOn: ends || null, reference: reference.trim(), basis, note: note.trim() || null
    });
  }}>
    <label htmlFor="authority-kind">What to record</label>
    <select id="authority-kind" required value={kind} disabled={busy}
      onChange={e => setKind(e.target.value as Exclude<AuthorityKind, 'end'>)}>
      <option value="">Choose</option>
      {Object.entries(authorityKinds).map(([v, label]) => <option key={v} value={v}>{label}</option>)}
    </select>
    {kind === 'provider' && <>
      <label htmlFor="authority-discipline">Service they give</label>
      <select id="authority-discipline" required value={discipline} disabled={busy} onChange={e => setDiscipline(e.target.value)}>
        <option value="">Choose</option>
        {Object.entries(disciplineLabels).map(([v, label]) => <option key={v} value={v}>{label}</option>)}
      </select>
    </>}
    {named && <>
      <label htmlFor="authority-name">{kind === 'entity' ? 'Name of the billing entity' : 'Name of the provider'}</label>
      <input id="authority-name" required minLength={2} maxLength={200} autoComplete="off" value={name} disabled={busy}
        onChange={e => setName(e.target.value)} />
      <label htmlFor="authority-provider">Provider number</label>
      <input id="authority-provider" required pattern="[A-Za-z0-9\-]{3,30}" autoComplete="off" value={provider}
        disabled={busy} onChange={e => setProvider(e.target.value)} />
    </>}
    {kind === 'enrollment' && <>
      <label htmlFor="authority-route">Payer route</label>
      <select id="authority-route" required value={route} disabled={busy} onChange={e => setRoute(e.target.value as PayerRoute)}>
        <option value="">Choose</option>
        {Object.entries(routeLabels).map(([v, label]) => <option key={v} value={v}>{label}</option>)}
      </select>
    </>}
    {kind === 'rendering' && <>
      <label htmlFor="authority-account">Coordinator</label>
      <select id="authority-account" required value={account} disabled={busy} onChange={e => setAccount(e.target.value)}>
        <option value="">Choose</option>
        {page.people.map(p => <option key={p.accountId} value={p.accountId}>{p.name}</option>)}
      </select>
    </>}
    <label htmlFor="authority-starts">From</label>
    <input id="authority-starts" type="date" required value={starts} disabled={busy} onChange={e => setStarts(e.target.value)} />
    <label htmlFor="authority-ends">Until (optional)</label>
    <input id="authority-ends" type="date" min={starts || undefined} value={ends} disabled={busy} onChange={e => setEnds(e.target.value)} />
    <label htmlFor="authority-reference">Reference, such as the agreement or enrollment number</label>
    <input id="authority-reference" required maxLength={200} autoComplete="off" value={reference} disabled={busy}
      onChange={e => setReference(e.target.value)} />
    <BasisField id="authority-basis" value={basis} set={setBasis} busy={busy} />
    <label htmlFor="authority-note">Note (optional)</label>
    <input id="authority-note" maxLength={1000} autoComplete="off" value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label="Record" busy={busy} />
  </form>;
}

function EndForm({ record, busy, onSubmit }: { record: AuthorityRecord; busy: boolean; onSubmit: (c: Content) => void }) {
  const [last, setLast] = useState('');
  const [reference, setReference] = useState('');
  const [basis, setBasis] = useState<AuthorityBasis | ''>('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!basis) return;
    onSubmit({ kind: 'end', name: null, providerNumber: null, discipline: null, route: null, accountId: null, endsId: record.id,
      startsOn: null, endsOn: last, reference: reference.trim(), basis, note: null });
  }}>
    <label htmlFor="end-last">Last day it covers</label>
    <input id="end-last" type="date" required min={record.startsOn ?? undefined} value={last} disabled={busy}
      onChange={e => setLast(e.target.value)} />
    <label htmlFor="end-reference">Reference, such as the termination letter</label>
    <input id="end-reference" required maxLength={200} autoComplete="off" value={reference} disabled={busy}
      onChange={e => setReference(e.target.value)} />
    <BasisField id="end-basis" value={basis} set={setBasis} busy={busy} />
    <Submit label="Record the end" busy={busy} />
  </form>;
}

function AuthorityWorkspace({ session, onSessionExpired }: Context) {
  const [page, setPage] = useState<BillingAuthorityPage | null>(null);
  const [adding, setAdding] = useState(false);
  const [ending, setEnding] = useState<AuthorityRecord | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  // Kept until the server answers, so that a retry repeats the same record.
  const retained = useRef<{ content: string; id: string } | null>(null);
  const canRecord = session.roles.includes('admin');

  const load = useCallback(async () => {
    try {
      setPage(await browserRequest<BillingAuthorityPage>(root));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('Who can bill could not be loaded.');
    }
  }, [onSessionExpired]);

  useEffect(() => { void load(); }, [load]);

  async function save(content: Content) {
    if (busy) return;
    const text = JSON.stringify(content);
    if (retained.current?.content !== text) retained.current = { content: text, id: newId() };
    setBusy(true);
    setError('');
    setNotice('');
    try {
      setPage(await browserRequest<BillingAuthorityPage>(root, {
        method: 'POST', csrf: session.csrfToken, body: { id: retained.current.id, ...content } }));
      setNotice(content.kind === 'end' ? 'The end was recorded.' : 'Recorded.');
      setAdding(false);
      setEnding(null);
      retained.current = null;
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Only an administrator records who can bill.'
          : status === 400 ? 'The record was not accepted. Check the dates and the fields for this kind.'
          : 'The outcome is uncertain. Choose Record again. It is saved only once.'));
    } finally {
      setBusy(false);
    }
  }

  if (!page) return error ? <ErrorState message={error} /> : <LoadingState message="Loading who can bill..." />;
  const people = new Map(page.people.map(p => [p.accountId, p.name]));
  const shown = page.records.filter(r => r.kind !== 'end');

  return <section>
    <PageHeading title="Who can bill" actions={canRecord && !adding
      ? <button type="button" className="primary-button" onClick={() => { setAdding(true); setEnding(null); }}>Add a record</button>
      : undefined} />
    <p>The agency's billing entity, its provider agreement, its enrollment for each payer route, and each
      coordinator's enrollment, and the therapy providers whose visits are recorded from their session notes. A billing line is held when one of them does not cover its day. A login alone
      gives no right to bill. Records are never changed: to stop one, record its end.</p>
    {error && <p role="alert" className="error-message">{error}</p>}
    {notice && <p role="status">{notice}</p>}
    {adding && <Panel title="Record who can bill"><RecordForm page={page} busy={busy} onSubmit={content => void save(content)} />
      <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
        onClick={() => setAdding(false)}>Cancel</button></div></Panel>}
    {ending && <Panel title={`End: ${authorityKinds[ending.kind as Exclude<AuthorityKind, 'end'>]}`}>
      <EndForm record={ending} busy={busy} onSubmit={content => void save(content)} />
      <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
        onClick={() => setEnding(null)}>Cancel</button></div></Panel>}
    <Panel title="Records">
      {shown.length === 0 ? <EmptyState message="Nothing is recorded yet, so every billing line is held." />
        : <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Who can bill">
          <thead><tr><th scope="col">Record</th><th scope="col">Details</th><th scope="col">Period</th>
            <th scope="col">Reference</th><th scope="col">Basis</th>{canRecord && <th scope="col">Action</th>}</tr></thead>
          <tbody>{shown.map(r => <tr key={r.id}>
            <td data-label="Record">{authorityKinds[r.kind as Exclude<AuthorityKind, 'end'>]}</td>
            <td data-label="Details">{details(r, people)}{r.note && <small>{r.note}</small>}</td>
            <td data-label="Period">{period(r)}{r.endedOn && <small>Ended early</small>}</td>
            <td data-label="Reference">{r.reference}</td>
            <td data-label="Basis">{basisLabels[r.basis]}</td>
            {canRecord && <td data-label="Action">{!r.endedOn && <button type="button" className="secondary-button"
              disabled={busy} aria-label={`Record the end of ${r.reference}`}
              onClick={() => { setEnding(r); setAdding(false); }}>Record the end</button>}</td>}
          </tr>)}</tbody>
        </table></div>}
    </Panel>
  </section>;
}
