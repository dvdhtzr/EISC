import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useOutletContext } from 'react-router-dom';
import { ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
type Account = { actorId: string; username: string; roles: string[]; disabledAt: string | null; createdAt: string; activeSessions: number };
type Audit = { actorId: string; action: string; targetKind: string; targetId: string; at: string };

export default function Administration() {
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [audit, setAudit] = useState<Audit[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [pending, setPending] = useState('');
  const [form, setForm] = useState({ actorId:'', username:'', role:'coordinator', password:'' });
  const [created, setCreated] = useState('');
  const [reenroll, setReenroll] = useState({ actorId:'', username:'', password:'' });
  const [reenrolled, setReenrolled] = useState('');
  async function createAccount(event: FormEvent) {
    event.preventDefault(); setPending('create'); setCreated('');
    const seed = new Uint8Array(20); crypto.getRandomValues(seed);
    try {
      const result = await browserRequest<{ actorId:string }>('/api/admin/accounts', { method:'POST', csrf:session.csrfToken, body:{ ...form, totpSecretBase64:btoa(String.fromCharCode(...seed)) } });
      setCreated(`Created ${result.actorId}. Deliver MFA enrollment through the approved offline channel.`);
      setForm({ actorId:'', username:'', role:'coordinator', password:'' });
    } catch { setError('The account could not be created.'); }
    finally { seed.fill(0); setPending(''); }
  }
  async function reenrollAccount(event: FormEvent) {
    event.preventDefault(); setPending('reenroll'); setReenrolled('');
    const seed = new Uint8Array(20); crypto.getRandomValues(seed);
    try {
      await browserRequest(`/api/admin/accounts/${encodeURIComponent(reenroll.actorId)}/reenroll`, { method:'POST', csrf:session.csrfToken, body:{ actorId:reenroll.actorId, username:reenroll.username, role:'', password:reenroll.password, totpSecretBase64:btoa(String.fromCharCode(...seed)) } });
      setReenrolled(`Re-enrolled ${reenroll.actorId}. Deliver MFA enrollment through the approved offline channel.`);
      setReenroll({ actorId:'', username:'', password:'' });
    } catch { setError('The account could not be re-enrolled.'); }
    finally { seed.fill(0); setPending(''); }
  }
  async function mutate(path: string, body?: unknown) {
    setPending(path);
    try {
      await browserRequest(path, { method: 'POST', csrf: session.csrfToken, body });
      const refreshed = await browserRequest<{ accounts: Account[] }>('/api/admin/accounts');
      setAccounts(refreshed.accounts);
    } catch { setError('The administrator action could not be completed.'); }
    finally { setPending(''); }
  }

  useEffect(() => {
    if (!session.roles.includes('admin')) { setLoading(false); return; }
    Promise.all([
      browserRequest<{ accounts: Account[] }>('/api/admin/accounts'),
      browserRequest<{ entries: Audit[] }>('/api/admin/audit')
    ]).then(([a, h]) => { setAccounts(a.accounts); setAudit(h.entries); })
      .catch(e => {
        if (e instanceof ApiError && e.status === 401) onSessionExpired();
        else setError('The administration workspace could not be loaded.');
      }).finally(() => setLoading(false));
  }, [session.roles, onSessionExpired]);

  if (!session.roles.includes('admin')) return <ErrorState message="Administrator access required." />;
  if (loading) return <LoadingState />;
  if (error) return <ErrorState message={error} />;

  return <>
    <PageHeading eyebrow="ADMINISTRATION" title="Identity and audit" description="Account status and administrative history for this agency." />
    <Panel><h2>Create account</h2><p className="muted">The password and MFA seed are never displayed after submission.</p>
      <form onSubmit={createAccount} className="stacked-form">
        <label>Actor ID<input required pattern="[A-Za-z0-9][A-Za-z0-9._-]{0,79}" value={form.actorId} onChange={e=>setForm({...form,actorId:e.target.value})}/></label>
        <label>Username<input required pattern="[A-Za-z0-9][A-Za-z0-9._-]{0,79}" value={form.username} onChange={e=>setForm({...form,username:e.target.value})}/></label>
        <label>Role<select value={form.role} onChange={e=>setForm({...form,role:e.target.value})}>{['coordinator','evaluator','supervisor','biller','privacy_lead','admin'].map(r=><option key={r}>{r}</option>)}</select></label>
        <label>Temporary password<input required minLength={15} maxLength={1024} type="password" value={form.password} onChange={e=>setForm({...form,password:e.target.value})}/></label>
        <button className="primary-button" disabled={pending==='create'}>{pending==='create'?'Creating...':'Create account'}</button>
      </form>{created && <p role="status">{created}</p>}
    </Panel>
    <Panel><h2>Reset password and MFA</h2><p className="muted">The password and MFA seed are never displayed after submission.</p>
      <form onSubmit={reenrollAccount} className="stacked-form">
        <label>Actor ID<input required value={reenroll.actorId} onChange={e=>setReenroll({...reenroll,actorId:e.target.value})}/></label>
        <label>Username<input required value={reenroll.username} onChange={e=>setReenroll({...reenroll,username:e.target.value})}/></label>
        <label>New temporary password<input required minLength={15} maxLength={1024} type="password" value={reenroll.password} onChange={e=>setReenroll({...reenroll,password:e.target.value})}/></label>
        <button className="primary-button" disabled={pending==='reenroll'}>{pending==='reenroll'?'Re-enrolling...':'Reset password and MFA'}</button>
      </form>{reenrolled && <p role="status">{reenrolled}</p>}
    </Panel>
    <Panel><h2>Accounts</h2><p className="muted">Credential material and MFA secrets are never displayed here.</p>
      <div className="queue-table-wrap"><table className="queue-table"><thead><tr><th>Account</th><th>Roles</th><th>Status</th><th>Sessions</th></tr></thead><tbody>
        {accounts.map(a => <tr key={a.actorId}><td><strong>{a.actorId}</strong><br /><small>{a.username}</small></td><td>{a.roles.join(', ')}</td><td>{a.disabledAt ? 'Disabled' : 'Enabled'}</td><td>{a.activeSessions}<br /><button className="secondary-button" disabled={!!pending} onClick={() => void mutate(`/api/admin/accounts/${encodeURIComponent(a.actorId)}/lifecycle`, { disabled: !a.disabledAt })}>{a.disabledAt ? 'Enable' : 'Disable'}</button>{a.activeSessions > 0 && <button className="secondary-button" disabled={!!pending} onClick={() => void mutate(`/api/admin/accounts/${encodeURIComponent(a.actorId)}/revoke-sessions`)}>Revoke</button>}</td></tr>)}
      </tbody></table></div>
    </Panel>
    <Panel><h2>Recent audit history</h2><div className="queue-table-wrap"><table className="queue-table"><thead><tr><th>When</th><th>Actor</th><th>Action</th><th>Target</th></tr></thead><tbody>
      {audit.map((e, i) => <tr key={`${e.at}-${i}`}><td>{new Date(e.at).toLocaleString()}</td><td>{e.actorId}</td><td>{e.action}</td><td>{e.targetKind}: {e.targetId}</td></tr>)}
      </tbody></table></div></Panel>
  </>;
}
