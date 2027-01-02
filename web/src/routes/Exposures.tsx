import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { deadline, kindLabels, methodLabels, statusLabels } from '../exposures';
import type { Exposure, ExposureList, ExposureNotification, NotificationKind, NotificationMethod } from '../exposures';
import { rejectionReason } from '../rejections';
import { DateField, Submit } from '../TransitionForms';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };
const root = '/api/workspace/exposures';

// Saves one entry. The id is kept while the content is the same, so a retry after a lost answer saves it only once.
function useSave(onSessionExpired: () => void) {
  const retained = useRef<{ key: string; id: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const save = useCallback(async (session: Session, content: Record<string, unknown>): Promise<Exposure | null> => {
    if (busy) return null;
    const key = JSON.stringify(content);
    if (retained.current?.key !== key) retained.current = { key, id: crypto.randomUUID().replaceAll('-', '') };
    setBusy(true);
    setError('');
    try {
      const saved = await browserRequest<Exposure>(root, { method: 'POST', csrf: session.csrfToken, body: { id: retained.current.id, ...content } });
      retained.current = null;
      return saved;
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) { onSessionExpired(); return null; }
      if ([400, 403, 409].includes(status)) retained.current = null;
      setError(failure instanceof ApiError && rejectionReason(failure.code)
        || (status === 403 ? 'You need to be the supervisor of this case with its reviewer export.'
          : status === 400 ? 'Some entries were not accepted.' : 'The outcome is uncertain. Save again. It is saved only once.'));
      return null;
    } finally {
      setBusy(false);
    }
  }, [busy, onSessionExpired]);
  return { save, busy, error };
}

// The supervisor's list of exposures, with the report deadline of each, and the form that opens one.
export default function Exposures() {
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [data, setData] = useState<ExposureList | null>(null);
  const [loadError, setLoadError] = useState('');
  const [opened, setOpened] = useState<Exposure | null>(null);
  const [caseId, setCaseId] = useState('');
  const [exportId, setExportId] = useState('');
  const [accounts, setAccounts] = useState('');
  const [discoveredOn, setDiscoveredOn] = useState('');
  const [description, setDescription] = useState('');
  const { save, busy, error } = useSave(onSessionExpired);

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<ExposureList>(root));
      setLoadError('');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setLoadError('The exposures could not be loaded.');
    }
  }, [onSessionExpired]);
  useEffect(() => { void load(); }, [load]);

  if (!session.roles.includes('supervisor')) return <ErrorState message="Supervisor access required." />;
  if (!data) return loadError ? <ErrorState message={loadError} retry={() => void load()} /> : <LoadingState />;

  async function open(event: FormEvent) {
    event.preventDefault();
    const saved = await save(session, {
      kind: 'open', caseId: caseId.trim(), exportId: exportId.trim() || null, discoveredOn, description: description.trim(),
      accounts: accounts.split(',').map(account => account.trim()).filter(Boolean)
    });
    if (!saved) return;
    setOpened(saved);
    setCaseId(''); setExportId(''); setAccounts(''); setDiscoveredOn(''); setDescription('');
    await load();
  }

  return <>
    <PageHeading eyebrow="RECORDS" title="Exposures"
      description="When records may have reached someone who should not have them, open an exposure. The named accounts lose the case at once, and an exposed export cannot be opened until the exposure is closed. EISC lists who acted on the records and tracks the report deadline." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {opened && <div className="notice" role="status">The exposure of case {opened.caseId} was opened.
      {' '}{opened.stopped.length} case assignment{opened.stopped.length === 1 ? '' : 's'} ended. {deadline(opened)}
      {' '}<Link to={`/exposures/${opened.id}`}>Open the exposure</Link></div>}
    <Panel title="Exposures of your cases">
      {data.exposures.length === 0 && <EmptyState message="No exposure is recorded." />}
      {data.exposures.map(item => <section className="commitment-row" key={item.id} data-exposure={item.id} data-exposure-status={item.status}>
        <h3><Link to={`/exposures/${item.id}`}>Case {item.caseId}{item.exportId ? `, export ${item.exportId.slice(0, 8)}` : ''}</Link></h3>
        <p>{statusLabels[item.status]}. Discovered on {item.discoveredOn}. {deadline(item)}</p>
      </section>)}
    </Panel>
    <Panel title="Open an exposure">
      <form className="operational-form" onSubmit={event => void open(event)}>
        <label htmlFor="exposure-case">Case</label>
        <input id="exposure-case" required maxLength={100} autoComplete="off" value={caseId} disabled={busy}
          onChange={event => setCaseId(event.target.value)} />
        <label htmlFor="exposure-export">Export id, if one export was exposed</label>
        <input id="exposure-export" maxLength={100} autoComplete="off" value={exportId} disabled={busy}
          onChange={event => setExportId(event.target.value)} />
        <label htmlFor="exposure-accounts">Accounts whose access stops, separated by commas</label>
        <input id="exposure-accounts" maxLength={1000} autoComplete="off" value={accounts} disabled={busy} aria-describedby="exposure-accounts-hint"
          onChange={event => setAccounts(event.target.value)} />
        <p className="muted" id="exposure-accounts-hint">Their case assignments end now. Closing the exposure does not restore them;
          an administrator grants them again. Name at least one account unless an export was exposed.</p>
        <DateField id="exposure-discovered" label="Discovered on" value={discoveredOn} set={setDiscoveredOn} busy={busy}
          min={shift(data.today, -365)} max={data.today} />
        <label htmlFor="exposure-description">What happened</label>
        <textarea id="exposure-description" required minLength={3} maxLength={1000} value={description} disabled={busy}
          onChange={event => setDescription(event.target.value)} />
        <Submit label="Open the exposure" busy={busy} />
      </form>
    </Panel>
  </>;
}

function shift(day: string, days: number) {
  const date = new Date(`${day}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}

// One exposure: who acted on the records, whose access stopped, and the report and notices with their receipts.
export function ExposurePage() {
  const { exposureId = '' } = useParams();
  const { session, onSessionExpired } = useOutletContext<Context>();
  const [item, setItem] = useState<Exposure | null>(null);
  const [today, setToday] = useState('');
  const [loadError, setLoadError] = useState('');
  const [notice, setNotice] = useState('');
  const { save, busy, error } = useSave(onSessionExpired);

  const load = useCallback(async () => {
    try {
      const [one, list] = await Promise.all([browserRequest<Exposure>(`${root}/${exposureId}`), browserRequest<ExposureList>(root)]);
      setItem(one);
      setToday(list.today);
      setLoadError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else setLoadError(status === 403 ? 'You need to be the supervisor of this case with its reviewer export.' : 'The exposure could not be loaded.');
    }
  }, [exposureId, onSessionExpired]);
  useEffect(() => { void load(); }, [load]);

  if (!item) return loadError ? <ErrorState message={loadError} retry={() => void load()} /> : <LoadingState />;
  const closed = item.status === 'closed';

  async function record(content: Record<string, unknown>, done: string) {
    const saved = await save(session, content);
    if (!saved) return false;
    setItem(saved);
    setNotice(done);
    return true;
  }

  return <>
    <PageHeading eyebrow="EXPOSURE" title={`Exposure of case ${item.caseId}`} description={item.description} />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}
    <Panel title="Deadline">
      <p data-exposure-status={item.status}>{statusLabels[item.status]}. Discovered on {item.discoveredOn}. {deadline(item)}</p>
      <p className="muted">{item.reportingDays} days to report{item.policyId ? `, from policy value ${item.policyId} version ${item.policyVersion}` : ', the default'}.
        {item.exportId && ` Export ${item.exportId} cannot be opened or downloaded while the exposure is open.`}</p>
    </Panel>
    <Panel title="Access stopped">
      {item.stopped.length === 0 ? <EmptyState message="No case assignment was ended." />
        : <ul>{item.stopped.map(stop => <li key={stop.assignmentId}>{stop.accountId}: assignment {stop.assignmentId} ended {stop.endedAt.slice(0, 16).replace('T', ' ')}</li>)}</ul>}
    </Panel>
    <Panel title="Who acted on the records">
      {(item.viewers ?? []).length === 0 ? <EmptyState message="The audit history shows no one." />
        : <div className="queue-table-wrap"><table className="queue-table data-table" aria-label="Accounts in the audit history">
          <thead><tr><th scope="col">Account</th><th scope="col">Roles</th><th scope="col">Events</th><th scope="col">First</th><th scope="col">Last</th></tr></thead>
          <tbody>{item.viewers!.map(viewer => <tr key={viewer.accountId} data-viewer={viewer.accountId}>
            <th scope="row">{viewer.username ?? viewer.accountId}</th><td>{(viewer.roles ?? []).join(', ')}</td><td>{viewer.events}</td>
            <td>{viewer.first.slice(0, 16).replace('T', ' ')}</td><td>{viewer.last.slice(0, 16).replace('T', ' ')}</td></tr>)}</tbody></table></div>}
    </Panel>
    <Panel title="Report and notices">
      {item.notifications.length === 0 && <EmptyState message="Nothing is recorded yet." />}
      {item.notifications.map(sent => <Sent key={sent.id} sent={sent} today={today} busy={busy} closed={closed}
        onReceipt={(receivedOn, evidence) => record({ kind: 'receipt', notificationId: sent.id, receivedOn, evidence },
          `The receipt from ${sent.recipient} was recorded.`)} />)}
      {!closed && <NotificationForm earliest={item.discoveredOn} today={today} busy={busy}
        onSubmit={content => record({ kind: 'notification', exposureId: item.id, ...content },
          content.type === 'report' ? 'The report was recorded.' : 'The notice was recorded.')} />}
    </Panel>
    <Panel title="Closing">
      {item.closure ? <p>Closed on {item.closure.closedOn} by {item.closure.closedBy}: {item.closure.reason}</p>
        : <CloseForm earliest={item.discoveredOn} today={today} busy={busy}
          onSubmit={(closedOn, reason) => record({ kind: 'close', exposureId: item.id, closedOn, reason }, 'The exposure was closed.')} />}
    </Panel>
  </>;
}

function Sent({ sent, today, busy, closed, onReceipt }: {
  sent: ExposureNotification; today: string; busy: boolean; closed: boolean;
  onReceipt: (receivedOn: string, evidence: string) => Promise<boolean>;
}) {
  const [receivedOn, setReceivedOn] = useState('');
  const [evidence, setEvidence] = useState('');
  async function submit(event: FormEvent) {
    event.preventDefault();
    if (await onReceipt(receivedOn, evidence.trim())) { setReceivedOn(''); setEvidence(''); }
  }
  return <section className="commitment-row" data-notification={sent.id}>
    <h3>{kindLabels[sent.kind]}: {sent.recipient}</h3>
    <p>{methodLabels[sent.method]} on {sent.sentOn}. {sent.summary}</p>
    {sent.receipt ? <p>Receipt on {sent.receipt.receivedOn}: {sent.receipt.evidence}</p>
      : !closed && <form className="operational-form" onSubmit={event => void submit(event)}>
        <DateField id={`receipt-on-${sent.id}`} label={`Receipt from ${sent.recipient} on`} value={receivedOn} set={setReceivedOn}
          busy={busy} min={sent.sentOn} max={today} />
        <label htmlFor={`receipt-evidence-${sent.id}`}>Evidence of receipt</label>
        <input id={`receipt-evidence-${sent.id}`} required minLength={3} maxLength={500} autoComplete="off" value={evidence} disabled={busy}
          onChange={event => setEvidence(event.target.value)} />
        <Submit label="Record the receipt" busy={busy} />
      </form>}
  </section>;
}

function NotificationForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean;
  onSubmit: (content: { type: NotificationKind; recipient: string; method: NotificationMethod; sentOn: string; summary: string }) => Promise<boolean>;
}) {
  const [type, setType] = useState<NotificationKind | ''>('');
  const [recipient, setRecipient] = useState('');
  const [method, setMethod] = useState<NotificationMethod | ''>('');
  const [sentOn, setSentOn] = useState('');
  const [summary, setSummary] = useState('');
  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!type || !method) return;
    if (await onSubmit({ type, recipient: recipient.trim(), method, sentOn, summary: summary.trim() })) {
      setType(''); setRecipient(''); setMethod(''); setSentOn(''); setSummary('');
    }
  }
  return <form className="operational-form" onSubmit={event => void submit(event)} aria-label="Record a report or notice">
    <label htmlFor="notification-type">What was sent</label>
    <select id="notification-type" required value={type} disabled={busy} onChange={event => setType(event.target.value as NotificationKind)}>
      <option value="">Choose</option>
      {Object.entries(kindLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <label htmlFor="notification-recipient">Sent to</label>
    <input id="notification-recipient" required minLength={2} maxLength={200} autoComplete="off" value={recipient} disabled={busy}
      onChange={event => setRecipient(event.target.value)} />
    <label htmlFor="notification-method">How</label>
    <select id="notification-method" required value={method} disabled={busy} onChange={event => setMethod(event.target.value as NotificationMethod)}>
      <option value="">Choose</option>
      {Object.entries(methodLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
    <DateField id="notification-sent" label="Sent on" value={sentOn} set={setSentOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="notification-summary">What it said</label>
    <textarea id="notification-summary" required minLength={3} maxLength={1000} value={summary} disabled={busy}
      onChange={event => setSummary(event.target.value)} />
    <Submit label="Record it" busy={busy} />
  </form>;
}

function CloseForm({ earliest, today, busy, onSubmit }: {
  earliest: string; today: string; busy: boolean; onSubmit: (closedOn: string, reason: string) => Promise<boolean>;
}) {
  const [closedOn, setClosedOn] = useState('');
  const [reason, setReason] = useState('');
  async function submit(event: FormEvent) {
    event.preventDefault();
    await onSubmit(closedOn, reason.trim());
  }
  return <form className="operational-form" onSubmit={event => void submit(event)}>
    <p className="muted">Closing needs the report to the authority. Accounts whose access stopped get it back only from an administrator.</p>
    <DateField id="exposure-closed" label="Closed on" value={closedOn} set={setClosedOn} busy={busy} min={earliest} max={today} />
    <label htmlFor="exposure-close-reason">Why it can be closed</label>
    <textarea id="exposure-close-reason" required minLength={3} maxLength={1000} value={reason} disabled={busy}
      onChange={event => setReason(event.target.value)} />
    <Submit label="Close the exposure" busy={busy} />
  </form>;
}
