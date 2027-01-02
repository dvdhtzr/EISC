import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { money } from '../billing';
import { routeLabels } from '../billingAuthority';
import type { PayerRoute } from '../billingAuthority';
import { sourceOf } from '../deposits';
import type { Deposit, DepositsPage } from '../deposits';
import { rejectionReason } from '../rejections';
import { DateField, Submit } from '../TransitionForms';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Content =
  | { kind: 'deposit'; depositedOn: string; amount: number; route: PayerRoute; bankReference: string; note: string | null }
  | { kind: 'match'; depositId: string; evidenceIds: string[] };

const root = '/api/workspace/billing/deposits';
const newId = () => crypto.randomUUID().replaceAll('-', '');

export default function Deposits() {
  const context = useOutletContext<Context>();
  return context.session.roles.includes('biller')
    ? <DepositWorkspace {...context} />
    : <ErrorState message="Biller access required." />;
}

function DepositForm({ today, busy, onSubmit }: { today: string; busy: boolean; onSubmit: (c: Content) => void }) {
  const [on, setOn] = useState('');
  const [amount, setAmount] = useState('');
  const [route, setRoute] = useState<PayerRoute | ''>('');
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  return <form className="operational-form" aria-label="Record a deposit" onSubmit={event => {
    event.preventDefault();
    if (!route) return;
    onSubmit({ kind: 'deposit', depositedOn: on, amount: Number(amount), route, bankReference: reference.trim(),
      note: note.trim() || null });
  }}>
    <DateField id="deposit-date" label="Deposited on" value={on} set={setOn} busy={busy} min="2020-01-01" max={today} />
    <label htmlFor="deposit-amount">Amount</label>
    <input id="deposit-amount" required inputMode="decimal" pattern="\d{1,8}(\.\d{1,2})?" value={amount} disabled={busy}
      onChange={e => setAmount(e.target.value)} />
    <label htmlFor="deposit-route">Route</label>
    <select id="deposit-route" required value={route} disabled={busy} onChange={e => setRoute(e.target.value as PayerRoute)}>
      <option value="">Choose</option>
      {Object.entries(routeLabels).map(([v, label]) => <option key={v} value={v}>{label}</option>)}
    </select>
    <label htmlFor="deposit-reference">Bank reference</label>
    <input id="deposit-reference" required maxLength={200} value={reference} disabled={busy}
      onChange={e => setReference(e.target.value)} />
    <label htmlFor="deposit-note">Note (optional)</label>
    <input id="deposit-note" maxLength={1000} value={note} disabled={busy} onChange={e => setNote(e.target.value)} />
    <Submit label={busy ? 'Saving...' : 'Record the deposit'} busy={busy} />
  </form>;
}

function MatchForm({ deposit, page, busy, onSubmit }: {
  deposit: Deposit; page: DepositsPage; busy: boolean; onSubmit: (c: Content) => void;
}) {
  const offered = page.remittances.filter(r => r.route === deposit.route);
  const [chosen, setChosen] = useState<string[]>([]);
  if (offered.length === 0) return <p>No confirmed remittance on this route is waiting for a deposit.</p>;
  return <form className="operational-form" aria-label={`Match remittances to ${deposit.bankReference}`} onSubmit={event => {
    event.preventDefault();
    if (chosen.length > 0) onSubmit({ kind: 'match', depositId: deposit.id, evidenceIds: chosen });
  }}>
    <fieldset>
      <legend>Remittances in this deposit</legend>
      {offered.map(r => <label key={r.evidenceId} className="confirm-line">
        <input type="checkbox" checked={chosen.includes(r.evidenceId)} disabled={busy}
          onChange={e => setChosen(list => e.target.checked ? [...list, r.evidenceId] : list.filter(x => x !== r.evidenceId))} />
        {money(r.amount)}, {r.remittanceId}, {r.lineId ? `line ${r.lineId}` : sourceOf(r).label}
      </label>)}
    </fieldset>
    <Submit label={busy ? 'Saving...' : 'Match the remittances'} busy={busy} />
  </form>;
}

function DepositWorkspace({ session, onSessionExpired }: Context) {
  const [page, setPage] = useState<DepositsPage | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [adding, setAdding] = useState(false);
  const [matching, setMatching] = useState<string | null>(null);
  // Kept until the server answers, so that a retry repeats the same record.
  const retained = useRef<{ content: string; id: string } | null>(null);

  const load = useCallback(async () => {
    try {
      setPage(await browserRequest<DepositsPage>(root));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('The deposits could not be loaded.');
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
      const saved = await browserRequest<Deposit>(root, {
        method: 'POST', csrf: session.csrfToken, body: { id: retained.current.id, ...content } });
      retained.current = null;
      setNotice(saved.status === 'matched' ? `Deposit ${saved.bankReference} is matched.`
        : `Deposit ${saved.bankReference} is recorded and still unmatched by ${money(Math.abs(saved.difference))}.`);
      setAdding(false);
      setMatching(null);
      await load();
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code) || (
        status === 403 ? 'Only the biller of these cases records deposits.'
          : status === 400 ? 'The deposit was not accepted. Check the date, the amount and the reference.'
          : `The outcome is uncertain. Choose ${content.kind === 'deposit' ? 'Record the deposit' : 'Match the remittances'} again. It is saved only once.`));
    } finally {
      setBusy(false);
    }
  }

  if (!page) return error ? <ErrorState message={error} /> : <LoadingState message="Loading the deposits..." />;

  return <section>
    <PageHeading title="Deposits" actions={!adding
      ? <button type="button" className="primary-button" onClick={() => { setAdding(true); setMatching(null); }}>Add a deposit</button>
      : undefined} />
    <p>Each bank deposit and the confirmed remittances it holds. A deposit is matched only when its remittances add up
      to its amount. Until then it stays open as unmatched. EISC moves no money and records no payroll.</p>
    {error && <p role="alert" className="error-message">{error}</p>}
    {notice && <p role="status">{notice}</p>}
    {adding && <Panel title="Record a deposit"><DepositForm today={page.today} busy={busy} onSubmit={c => void save(c)} />
      <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
        onClick={() => setAdding(false)}>Cancel</button></div></Panel>}
    <Panel title="Bank deposits">
      {page.deposits.length === 0 ? <EmptyState message="No deposit is recorded." />
        : <table className="data-table"><thead><tr>
          <th scope="col">Deposited</th><th scope="col">Reference</th><th scope="col">Route</th>
          <th scope="col">Amount</th><th scope="col">Remittances</th><th scope="col">Status</th><th scope="col">Action</th>
        </tr></thead><tbody>{page.deposits.map(d => <tr key={d.id}>
          <td>{d.depositedOn}</td><td>{d.bankReference}</td><td>{routeLabels[d.route]}</td><td>{money(d.amount)}</td>
          <td>{money(d.remitted)}{d.matches.map(m => <div key={m.evidenceId}>
            <Link to={sourceOf(m).to}>{sourceOf(m).label}</Link> {money(m.amount)}</div>)}</td>
          <td>{d.status === 'matched' ? 'Matched'
            : `Unmatched: ${money(Math.abs(d.difference))} ${d.difference < 0 ? 'below' : 'above'} its remittances`}</td>
          <td>{d.status === 'unmatched' && <button type="button" className="secondary-button" disabled={busy}
            aria-label={`Match remittances to ${d.bankReference}`}
            onClick={() => { setMatching(d.id); setAdding(false); }}>Match remittances</button>}</td>
        </tr>)}</tbody></table>}
    </Panel>
    {matching && page.deposits.some(d => d.id === matching) &&
      <Panel title="Match remittances">
        <MatchForm key={matching} deposit={page.deposits.find(d => d.id === matching)!} page={page} busy={busy}
          onSubmit={c => void save(c)} />
        <div className="action-row"><button type="button" className="secondary-button" disabled={busy}
          onClick={() => setMatching(null)}>Cancel</button></div></Panel>}
    <Panel title="Confirmed remittances without a deposit">
      {page.remittances.length === 0 ? <EmptyState message="Every confirmed remittance is in a deposit." />
        : <ul>{page.remittances.map(r => <li key={r.evidenceId}>
          {money(r.amount)}, {r.remittanceId}, <Link to={sourceOf(r).to}>{sourceOf(r).label}</Link>,{' '}
          {r.route ? routeLabels[r.route] : 'no route'}</li>)}</ul>}
    </Panel>
  </section>;
}
