import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useOutletContext } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { disposalBlocks } from '../records';
import type { DisposalCase, Disposals as Data } from '../records';
import { rejectionReason } from '../rejections';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

// The administrator approves the disposal of closed cases whose retention has passed. Case ids and dates only.
export default function Disposals() {
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [data, setData] = useState<Data | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [basis, setBasis] = useState('');
  const retained = useRef<{ key: string; id: string } | null>(null);

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<Data>('/api/admin/disposals'));
      setError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setError('The closed cases could not be loaded.');
    }
  }, [onSessionExpired]);
  useEffect(() => { void load(); }, [load]);

  if (!session.roles.includes('admin')) return <ErrorState message="Administrator access required." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  async function approve(event: FormEvent, item: DisposalCase) {
    event.preventDefault();
    if (busy) return;
    const request = basis === 'retention_reached' ? null : basis;
    const content = { caseId: item.caseId, basis: request ? 'destruction_request' : 'retention_reached', destructionRequestId: request,
      reason: reason.trim() };
    const key = JSON.stringify(content);
    if (retained.current?.key !== key) retained.current = { key, id: crypto.randomUUID().replaceAll('-', '') };
    setBusy(true);
    setError('');
    setNotice('');
    try {
      setData(await browserRequest<Data>('/api/admin/disposals', {
        method: 'POST', csrf: session.csrfToken, body: { id: retained.current.id, ...content }
      }));
      retained.current = null;
      setOpen(null);
      setNotice(`The disposal of case ${item.caseId} was approved. A second person carries it out.`);
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code)
        || (status === 400 ? 'Some entries were not accepted.' : 'The outcome is uncertain. Approve again. It is saved only once.'));
    } finally {
      setBusy(false);
    }
  }

  return <>
    <PageHeading eyebrow="RECORDS" title="Disposal of closed cases"
      description="A closed case can be disposed of once every retention date has passed and no legal hold is in place. You approve it here; a second person carries it out. Nothing is removed automatically." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    {(data.outstanding ?? []).length > 0 && <div className="error-message" role="alert" data-outstanding>
      This database does not hold {data.outstanding!.length === 1 ? 'a disposal' : 'disposals'} that the register lists, as after a
      restore of an older backup: case {data.outstanding!.map(item => item.caseId).join(', ')}. Approve and carry out
      {data.outstanding!.length === 1 ? ' it' : ' them'} again before the records are used.</div>}
    <Panel title="Closed cases">
      {data.cases.length === 0 && <EmptyState message="No case is closed." />}
      {data.cases.map(item => <section className="commitment-row" key={item.caseId} data-disposal-case={item.caseId}
        data-disposal={item.blockedBy ?? 'allowed'}>
        <h3>Case {item.caseId}</h3>
        <p>Case record kept until {item.caseKeepUntil}{item.billingKeepUntil && `, billing records until ${item.billingKeepUntil}`}.
          {' '}{item.blockedBy ? disposalBlocks[item.blockedBy] : 'Its disposal may be approved.'}</p>
        {item.record && <p>Disposed of on {item.record.at.slice(0, 10)} by {item.record.carriedOutBy}.</p>}
        {item.destructionRequests.length > 0 && <p>Destruction requested by the parent on
          {' '}{item.destructionRequests.map(request => request.receivedOn).join(', ')}.</p>}
        {!item.blockedBy && <div className="action-row">
          <button type="button" className="secondary-button" aria-expanded={open === item.caseId} disabled={busy}
            onClick={() => { setOpen(open === item.caseId ? null : item.caseId); setReason(''); setBasis(''); }}>
            Approve the disposal of case {item.caseId}</button></div>}
        {!item.blockedBy && open === item.caseId && <form className="operational-form" onSubmit={event => void approve(event, item)}>
          <label htmlFor={`basis-${item.caseId}`}>Why it may be disposed of</label>
          <select id={`basis-${item.caseId}`} required value={basis} disabled={busy} onChange={event => setBasis(event.target.value)}>
            <option value="">Choose</option>
            <option value="retention_reached">The retention period has passed</option>
            {item.destructionRequests.map(request => <option key={request.id} value={request.id}>
              The parent asked on {request.receivedOn}</option>)}
          </select>
          <label htmlFor={`reason-${item.caseId}`}>What you checked</label>
          <input id={`reason-${item.caseId}`} required minLength={3} maxLength={500} autoComplete="off" value={reason} disabled={busy}
            onChange={event => setReason(event.target.value)} />
          <div className="action-row"><button type="submit" className="primary-button" disabled={busy}>Approve the disposal</button></div>
        </form>}
      </section>)}
    </Panel>
  </>;
}
