import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest, roleLabel } from '../auth';
import type { Session } from '../auth';
import { ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Status = 'active' | 'awaiting_setup' | 'setup_expired' | 'no_credentials' | 'disabled';
type Action = 'reset' | 'role' | 'disable' | 'enable' | 'sessions' | 'identity';

interface Account {
  accountId: string;
  username: string;
  roles: string[];
  createdAt: string;
  disabledAt: string | null;
  status: Status;
  setupExpiresAt: string | null;
  activeSessions: number;
  openCases: number;
  // Accounts prepared outside the browser can be verified without a record of the check.
  identity: { verified: boolean; checkedBy: string | null; checkedAt: string | null; basis: string | null };
}

interface Entry {
  sequence: number;
  at: string;
  actorId: string;
  action: string;
  targetKind: string;
  targetId: string;
  recordedBy: string;
}

type Context = { session: Session; onSessionExpired: () => void };

const root = '/api/admin/accounts';
const roles = ['coordinator', 'evaluator', 'supervisor', 'biller', 'privacy_lead', 'admin'];
const identifier = '[A-Za-z0-9][A-Za-z0-9._\\-]{0,79}';
const statusLabels: Record<Status, string> = {
  active: 'Active',
  awaiting_setup: 'Awaiting setup',
  setup_expired: 'Setup expired',
  no_credentials: 'No credentials',
  disabled: 'Disabled'
};
const time = (value: string) => new Date(value).toLocaleString();
const words = (value: string) => value.replaceAll('_', ' ');

export default function Accounts() {
  const context = useOutletContext<Context>();

  return context.session.roles.includes('admin')
    ? <AccountsWorkspace {...context} />
    : <ErrorState message="Administrator access required." />;
}

function AccountsWorkspace({ session, onSessionExpired }: Context) {
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [history, setHistory] = useState<Entry[]>([]);
  const [more, setMore] = useState(false);
  const [open, setOpen] = useState<{ id: string; action: Action } | null>(null);
  const [created, setCreated] = useState({ accountId: '', username: '', role: 'coordinator' });
  const [createKey, setCreateKey] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const readHistory = useCallback(async (before?: number) => {
    const { entries } = await browserRequest<{ entries: Entry[] }>(
      `/api/admin/history${before ? `?before=${before}` : ''}`);
    setHistory(current => before ? [...current, ...entries] : entries);
    setMore(entries.length === 50);
  }, []);

  const load = useCallback(async () => {
    try {
      const [list] = await Promise.all([
        browserRequest<{ accounts: Account[] }>(root), readHistory()]);
      setAccounts(list.accounts);
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('Accounts could not be loaded.');
    }
  }, [readHistory, onSessionExpired]);

  useEffect(() => { void load(); }, [load]);

  async function run(path: string, body: unknown, done: string, conflict: string) {
    if (busy) return false;
    setBusy(true);
    setError('');
    setNotice('');

    try {
      const result = await browserRequest<{ accounts: Account[] }>(path, {
        method: 'POST', csrf: session.csrfToken, body
      });
      setAccounts(result.accounts);
      setNotice(done);
      setOpen(null);
      // The change is saved even if refreshing the history fails.
      await readHistory().catch(() => undefined);
      return true;
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return false; }
      setError(status === 409 ? conflict
        : status === 403 ? 'Not allowed. Another administrator must change this account.'
        : status === 400 ? 'The request was rejected. Check the values; a temporary password needs at least 15 characters.'
        : 'The outcome is uncertain. Reload the page to check before trying again.');
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const temporaryPassword = readTemporary(event.currentTarget, setError);
    if (!temporaryPassword) return;

    if (await run(root, { ...created, temporaryPassword },
      `${created.username} was created. Give them the temporary password privately. They choose "Set up a new or reset account" on the sign-in page within 24 hours.`,
      'That account ID or username is already in use.')) {
      setCreated({ accountId: '', username: '', role: 'coordinator' });
      setCreateKey(value => value + 1);
    }
  }

  if (!accounts) return error
    ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  return <>
    <PageHeading eyebrow="ADMINISTRATION" title="Accounts"
      description={`People who can sign in to agency ${session.agencyId}.`} />

    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}

    <Panel>
      <div className="queue-table-wrap">
        <table className="queue-table data-table">
          <thead><tr><th>Username</th><th>Account ID</th><th>Role</th><th>Status</th>
            <th>Signed in</th><th>Open cases</th><th>Actions</th></tr></thead>
          <tbody>{accounts.map(account => <AccountRows key={account.accountId}
            account={account} own={account.accountId === session.actorId} busy={busy}
            action={open?.id === account.accountId ? open.action : null}
            onOpen={action => { setError(''); setNotice('');
              setOpen(action && { id: account.accountId, action }); }}
            onInvalid={setError} run={run} />)}</tbody>
        </table>
      </div>
    </Panel>

    <Panel title="Create an account">
      <form className="operational-form" key={createKey} onSubmit={create}>
        <div className="form-columns">
          <div><label htmlFor="account-username">Username</label>
            <input id="account-username" required pattern={identifier} autoComplete="off"
              value={created.username} disabled={busy}
              onChange={event => setCreated({ ...created, username: event.target.value })} /></div>
          <div><label htmlFor="account-id">Account ID (permanent, shown in records)</label>
            <input id="account-id" required pattern={identifier} autoComplete="off"
              value={created.accountId} disabled={busy}
              onChange={event => setCreated({ ...created, accountId: event.target.value })} /></div>
          <div><label htmlFor="account-role">Role</label>
            <RoleSelect id="account-role" value={created.role} disabled={busy}
              onChange={role => setCreated({ ...created, role })} /></div>
          <TemporaryFields prefix="account" busy={busy} />
        </div>
        <div className="action-row">
          <button type="submit" className="primary-button" disabled={busy}>Create account</button>
        </div>
      </form>
    </Panel>

    <Panel title="Administrative history">
      <div className="queue-table-wrap">
        <table className="queue-table data-table">
          <thead><tr><th>Time</th><th>Action</th><th>On</th><th>By</th></tr></thead>
          <tbody>{history.map(entry => <tr key={entry.sequence}>
            <td className="nowrap">{time(entry.at)}</td>
            <td>{words(entry.action)}</td>
            <td>{entry.targetKind !== 'user_account' && `${words(entry.targetKind)} `}{entry.targetId}</td>
            {/* Offline commands record the database operator, not an account. */}
            <td>{entry.recordedBy === entry.actorId ? entry.actorId
              : `${entry.recordedBy} (offline command)`}</td>
          </tr>)}</tbody>
        </table>
      </div>
      {history.length === 0 && <p className="muted">No administrative changes are recorded.</p>}
      {more && <button className="link-button" disabled={busy}
        onClick={() => void readHistory(history[history.length - 1].sequence)
          .catch(() => setError('Older history could not be loaded.'))}>Show older</button>}
    </Panel>
  </>;
}

function AccountRows({ account, own, busy, action, onOpen, onInvalid, run }: {
  account: Account;
  own: boolean;
  busy: boolean;
  action: Action | null;
  onOpen: (action: Action | null) => void;
  onInvalid: (message: string) => void;
  run: (path: string, body: unknown, done: string, conflict: string) => Promise<boolean>;
}) {
  const [role, setRole] = useState(account.roles[0] ?? 'coordinator');
  const path = `${root}/${encodeURIComponent(account.accountId)}`;
  const name = account.username;
  const evaluator = account.roles.includes('evaluator');
  const { identity } = account;
  const disabled = account.status === 'disabled' || account.status === 'no_credentials'
    || account.status === 'setup_expired';

  const actions: [Action, string, boolean][] = [
    ['reset', account.status === 'active' || account.status === 'disabled'
      ? 'Reset credentials' : 'New temporary password', true],
    ['role', 'Change role', true],
    ['sessions', 'End sessions', account.activeSessions > 0],
    ['disable', 'Disable', !disabled],
    ['enable', 'Enable', account.status === 'disabled'],
    ['identity', identity.verified ? 'Withdraw verification' : 'Verify identity', evaluator]
  ];

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();

    if (action === 'reset') {
      const temporaryPassword = readTemporary(event.currentTarget, onInvalid);
      if (temporaryPassword) void run(`${path}/reset`, { temporaryPassword },
        `${name} was reset. Give them the temporary password privately. They choose "Set up a new or reset account" on the sign-in page within 24 hours.`,
        'The account could not be reset.');
    } else if (action === 'role') {
      void run(`${path}/role`, { role }, `${name} is now ${roleLabel(role)}.`,
        `${name} still has current case assignments. Hand those over or end them first.`);
    } else if (action === 'sessions') {
      void run(`${path}/end-sessions`, {}, `${name} was signed out.`,
        'The sessions could not be ended.');
    } else if (action === 'identity') {
      const basis = String(new FormData(event.currentTarget).get('basis')).trim();
      if (basis.length < 10) { onInvalid('Describe the check in at least 10 characters.'); return; }
      void run(`${path}/identity`, { verified: !identity.verified, basis },
        identity.verified ? `The verification of ${name} was withdrawn.` : `The identity of ${name} is verified.`,
        `The identity of ${name} was changed meanwhile. Reload the page.`);
    } else {
      void run(`${path}/status`, { disabled: action === 'disable' },
        `${name} was ${action}d.`, 'This account needs a new temporary password first.');
    }
  }

  return <>
    <tr data-account={account.accountId}>
      <td><strong>{name}</strong></td>
      <td>{account.accountId}</td>
      <td>{account.roles.map(roleLabel).join(', ')}
        {evaluator && <small>{!identity.verified ? 'Identity not verified'
          : identity.checkedAt ? `Identity verified by ${identity.checkedBy}, ${time(identity.checkedAt)}`
          : 'Identity verified'}</small>}</td>
      <td>{statusLabels[account.status]}
        {account.status === 'awaiting_setup' && account.setupExpiresAt &&
          <small>until {time(account.setupExpiresAt)}</small>}</td>
      <td>{account.activeSessions || 'No'}</td>
      <td>{account.openCases}</td>
      <td>{own ? <span className="muted">Your account</span>
        : actions.filter(([, , shown]) => shown).map(([key, label]) =>
          <button key={key} type="button" className="link-button" disabled={busy}
            aria-expanded={action === key}
            onClick={() => onOpen(action === key ? null : key)}>{label}</button>)}</td>
    </tr>
    {action && <tr><td colSpan={7} className="expanded-cell">
      <form className="operational-form" key={action} onSubmit={submit}>
        {action === 'reset' && <>
          <p>This signs {name} out and stops their current password and authenticator from
            working. They become active again when they finish setup.</p>
          <div className="form-columns"><TemporaryFields prefix="reset" busy={busy} /></div>
        </>}
        {action === 'role' && <>
          <label htmlFor="change-role">New role for {name}</label>
          <RoleSelect id="change-role" value={role} disabled={busy} onChange={setRole} />
          <p className="muted">This signs them out. It does not grant access to any case.</p>
        </>}
        {action === 'sessions' && <p>{name} is signed out everywhere and can sign in again.</p>}
        {action === 'disable' && <p>{name} is signed out and cannot sign in until enabled.
          {account.openCases > 0 &&
            ` They still coordinate ${account.openCases} open case${account.openCases === 1 ? '' : 's'}, which need a new coordinator.`}</p>}
        {action === 'enable' && <p>{name} can sign in again with their existing password and authenticator.</p>}
        {action === 'identity' && <>
          <p>{identity.verified
            ? `${name} can no longer join a reviewed evaluation team, and a team review that includes them stops counting until they are verified again.`
            : `Confirm this only after you checked who ${name} is. They can then join a reviewed evaluation team. This does not verify a licence or credentials.`}
            {identity.verified && identity.basis && ` Recorded check: ${identity.basis}`}</p>
          <label htmlFor="identity-basis">{identity.verified ? 'Why it is withdrawn' : 'What you checked, and when'}</label>
          <input id="identity-basis" name="basis" required minLength={10} maxLength={500}
            autoComplete="off" disabled={busy} />
          <p className="muted">Kept permanently with your account ID. Do not enter document numbers.</p>
        </>}
        <div className="action-row">
          <button type="submit" className="primary-button" disabled={busy}>
            Confirm: {actions.find(([key]) => key === action)![1].toLowerCase()}</button>
          <button type="button" className="secondary-button" disabled={busy}
            onClick={() => onOpen(null)}>Cancel</button>
        </div>
      </form>
    </td></tr>}
  </>;
}

function RoleSelect({ id, value, disabled, onChange }: {
  id: string; value: string; disabled: boolean; onChange: (role: string) => void;
}) {
  return <select id={id} value={value} disabled={disabled}
    onChange={event => onChange(event.target.value)}>
    {roles.map(role => <option key={role} value={role}>{roleLabel(role)}</option>)}
  </select>;
}

// Uncontrolled, so that a temporary password never enters component state.
function TemporaryFields({ prefix, busy }: { prefix: string; busy: boolean }) {
  return <>
    <div><label htmlFor={`${prefix}-temporary`}>Temporary password (at least 15 characters)</label>
      <input id={`${prefix}-temporary`} name="temporary" type="password" required
        minLength={15} maxLength={1024} autoComplete="new-password" disabled={busy} /></div>
    <div><label htmlFor={`${prefix}-repeat`}>Repeat the temporary password</label>
      <input id={`${prefix}-repeat`} name="repeat" type="password" required
        maxLength={1024} autoComplete="new-password" disabled={busy} /></div>
  </>;
}

function readTemporary(form: HTMLFormElement, onInvalid: (message: string) => void) {
  const data = new FormData(form);
  if (data.get('temporary') === data.get('repeat')) return String(data.get('temporary'));
  onInvalid('The two temporary passwords do not match.');
  return '';
}
