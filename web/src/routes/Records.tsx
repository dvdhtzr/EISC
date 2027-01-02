import { useCallback, useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { useCaseSaves } from '../caseSaves';
import { recordClasses, retentionStart } from '../records';
import type { CaseRecords, Hold } from '../records';
import { Submit } from '../TransitionForms';
import { ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

type Context = { session: Session; onSessionExpired: () => void };

// How long the records of a case are kept, and its legal holds.
export default function Records() {
  const { caseId = '' } = useParams();
  const context = useOutletContext<Context>();
  return context.session.roles.some(role => ['coordinator', 'supervisor'].includes(role))
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Coordinator or supervisor access required." />;
}

function ReasonForm({ id, label, submit, busy, onSubmit }: {
  id: string; label: string; submit: string; busy: boolean; onSubmit: (reason: string) => void;
}) {
  const [reason, setReason] = useState('');
  return <form className="operational-form" onSubmit={(event: FormEvent) => {
    event.preventDefault();
    onSubmit(reason.trim());
  }}>
    <label htmlFor={id}>{label}</label>
    <input id={id} required minLength={3} maxLength={500} autoComplete="off" value={reason} disabled={busy}
      onChange={event => setReason(event.target.value)} />
    <Submit label={submit} busy={busy} />
  </form>;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/records`;
  const [data, setData] = useState<CaseRecords | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { busy, error, notice, setError, save } = useCaseSaves<CaseRecords>(root, session, onSessionExpired, saved => {
    setData(saved);
    setOpen(null);
  });

  const load = useCallback(async () => {
    try {
      setData(await browserRequest<CaseRecords>(root));
      setError('');
    } catch (failure) {
      const status = failure instanceof ApiError ? failure.status : 0;
      if (status === 401) onSessionExpired();
      else if (status === 403) setDenied(true);
      else setError('The records of this case could not be loaded.');
    }
  }, [root, onSessionExpired, setError]);

  useEffect(() => { void load(); }, [load]);

  if (denied) return <PageHeading eyebrow={caseId} title="Records of this case" description="You need access to this case." />;
  if (!data) return error ? <ErrorState message={error} retry={() => void load()} /> : <LoadingState />;

  const pages = `/cases/${encodeURIComponent(caseId)}`;
  const current = data.holdHistory.find(hold => !hold.release);
  const toggle = (key: string) => setOpen(open === key ? null : key);
  const holdText = (hold: Hold) => `Placed ${hold.at.slice(0, 10)} by ${hold.placedBy}: ${hold.reason}.`
    + (hold.release ? ` Lifted ${hold.release.at.slice(0, 10)} by ${hold.release.releasedBy}: ${hold.release.reason}.` : '');

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / <Link to={`${pages}/inspections`}>Inspection requests of
      this case</Link> / Records</p>
    <PageHeading eyebrow={data.caseId} title={`Records of ${data.childName}`}
      description="How long the records of this case are kept, and any legal hold. Nothing is removed while a hold is in place." />
    {error && <div className="error-message" role="alert">{error}</div>}
    {notice && <div className="notice" role="status">{notice}</div>}

    <Panel title="Retention">
      <table className="data-table" aria-label="Retention of this case">
        <thead><tr><th scope="col">Records</th><th scope="col">Kept for</th><th scope="col">Counted</th><th scope="col">Keep until</th></tr></thead>
        <tbody>{data.retention.map(item => <tr key={item.recordClass} data-retention={item.recordClass}>
          <td data-label="Records">{recordClasses[item.recordClass]}</td>
          <td data-label="Kept for">{item.years} years</td>
          <td data-label="Counted">{retentionStart(item)}</td>
          <td data-label="Keep until">{item.keepUntil ?? 'Not set'}{item.keepUntil && data.isOpen && ' at least'}</td>
        </tr>)}</tbody>
      </table>
      <p className="muted">{data.policy.id
        ? `From the approved value ${data.policy.id}, version ${data.policy.version}. Kept by ${data.policy.custodian}.`
        : 'No retention value is approved, so the New York minimum of six years applies.'}
        {data.isOpen && ' The case is open, so each new service moves these dates later.'}</p>
      <p><Link to="/policy-values">Policy values</Link> holds the retention value.</p>
    </Panel>

    <Panel title="Legal hold">
      <p data-held={data.held}>{current ? <><strong>On hold.</strong> {current.reason}.</> : 'No legal hold is in place.'}</p>
      {data.holdHistory.length > 0 && <ul>{data.holdHistory.map(hold => <li key={hold.id} data-hold={hold.id}>{holdText(hold)}</li>)}</ul>}
      {data.holds && <div className="action-row">
        <button type="button" className="secondary-button" aria-expanded={open === 'hold'} disabled={busy} onClick={() => toggle('hold')}>
          {current ? 'Lift the legal hold' : 'Place a legal hold'}</button>
      </div>}
      {data.holds && open === 'hold' && (current
        ? <ReasonForm id="hold-lift-reason" label="Why the hold ends" submit="Lift the hold" busy={busy}
          onSubmit={reason => save('/holds', { holdId: current.id, reason }, id => ({ kind: 'lift', id, holdId: current.id, reason }),
            'The hold was lifted.')} />
        : <ReasonForm id="hold-reason" label="Why the records are held" submit="Place the hold" busy={busy}
          onSubmit={reason => save('/holds', { reason }, id => ({ kind: 'place', id, reason }), 'The hold was placed.')} />)}
      {!data.holds && <p className="muted">A supervisor with the case&apos;s reviewer export places and lifts holds.</p>}
    </Panel>
  </>;
}
