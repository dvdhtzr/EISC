import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { dispositionLabel, evidenceLabel, money, stateLabel } from '../billing';
import type { RevenueLine } from '../billing';
import { rejectionMessage } from '../rejections';
import { checkKinds } from '../releaseChecks';
import type { CheckKind } from '../releaseChecks';
import { outcomeLabels } from '../payerOutcomes';
import type { OutcomeView } from '../payerOutcomes';
import { EmptyState, ErrorState, LoadingState, PageHeading, Panel } from '../WorkspaceComponents';

interface Activity {
  eventId: string; day: string; kind: string; channel: string; authorId: string;
  start: string | null; end: string | null; minutes: number | null; previousEventId: string | null;
  sourceBlobId: string | null; confirmedFor: string[]; duplicateOf: string | null;
  matches: string[]; serviceIds: string[]; recordedByYou: boolean;
  sharedWith: { caseId: string; eventId: string; confirmed: boolean }[];
  share: { minutes: number; of: number } | null;
}
type Decision = 'release_check' | 'eligibility' | 'submission' | 'payment' | 'reversal' | 'correction' | 'adjustment'
  | 'route_review';
interface ReviewLine {
  line: RevenueLine; reversedAmount: number; difference: number | null; dispositions: string[];
  calculationHolds: { eventId: string; reason: string }[];
  trace: { eventId: string; disposition: string; countedMinutes: number }[];
  corrections: { previous: string; corrected: string }[];
  checks: { kind: CheckKind; result: 'passed' | 'failed'; at: string }[];
  outcomes: OutcomeView | null;
  decisions: Decision[]; recordedByYou: boolean; waitingForBilling: { id: string; kind: string }[];
}
interface Review {
  caseId: string; timeZone: string; currency: string; activities: Activity[]; lines: ReviewLine[];
  decisions: { id: string; kind: string; eventId: string | null; lineId: string | null;
    reference: string | null; note: string | null; reviewerId: string; at: string }[];
}
type Context = { session: Session; onSessionExpired: () => void };
type Body = Record<string, unknown>;

const actions: Record<Decision, string> = {
  release_check: 'Record a check', eligibility: 'Approve eligibility', submission: 'Approve submission', payment: 'Confirm remittance',
  reversal: 'Confirm reversal', correction: 'Confirm signed correction', adjustment: 'Decide on the difference',
  route_review: 'Review the route'
};
const words = (value: string) => value.replaceAll('_', ' ');

export default function BillingReview() {
  const { caseId } = useParams();
  const context = useOutletContext<Context>();
  if (!caseId) return <ErrorState message="No case was selected." />;
  return context.session.roles.includes('supervisor')
    ? <Workspace key={`${context.session.actorId}:${caseId}`} caseId={caseId} {...context} />
    : <ErrorState message="Supervisor access required." />;
}

function Workspace({ caseId, session, onSessionExpired }: Context & { caseId: string }) {
  const root = `/api/workspace/cases/${encodeURIComponent(caseId)}/billing-review`;
  const [data, setData] = useState<Review | null>(null);
  const [error, setError] = useState('');
  const [failure, setFailure] = useState('');
  const [revision, setRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState('');
  const sending = useRef(false);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');
    setOpen('');
    browserRequest<Review>(root, { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setData(value); })
      .catch(reason => {
        if (controller.signal.aborted) return;
        if (reason instanceof ApiError && reason.status === 401) onSessionExpired();
        else setError(reason instanceof ApiError && reason.status === 403
          ? 'You do not have a billing review assignment on this case.'
          : 'The billing review could not be loaded.');
      });
    return () => controller.abort();
  }, [root, revision, onSessionExpired]);

  const refresh = () => { setFailure(''); setRevision(value => value + 1); };

  // An unconfirmed decision is retained and retried by the recovery panel.
  async function save(version: number, body: Body) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setFailure('');
    try {
      await browserRequest(`${root}/decisions`, { method: 'POST', csrf: session.csrfToken,
        write: { key: crypto.randomUUID().replaceAll('-', ''), version: String(version) }, body });
      setRevision(value => value + 1);
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 401) onSessionExpired();
      else setFailure(reason instanceof ApiError && [400, 403, 409, 428].includes(reason.status)
        ? rejectionMessage(reason)
        : 'The outcome is uncertain. Check the recovery status before trying again.');
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  const time = (value: string) => new Intl.DateTimeFormat('en-US', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: data?.timeZone }).format(new Date(value));

  return <>
    <p className="case-breadcrumb"><Link to="/queue">Work queue</Link> / Billing review</p>
    <PageHeading title={`Billing review of ${caseId}`}
      actions={<button type="button" className="secondary-button" disabled={busy} onClick={refresh}>Refresh</button>} />
    {failure && <div className="error-message" role="alert">{failure}</div>}
    {error ? <Panel><ErrorState message={error} retry={refresh} /></Panel>
      : !data ? <Panel><LoadingState /></Panel>
      : <>
        <Panel title="Billing lines">
          {data.lines.length === 0 ? <EmptyState message="No day of this case is calculated yet." />
            : <div className="queue-table-wrap">
              <table className="queue-table data-table" aria-label="Billing lines to review">
                <thead><tr><th scope="col">Line</th><th scope="col">Service day</th><th scope="col">State</th>
                  <th scope="col">Counted</th><th scope="col">Calculated</th><th scope="col">Submitted</th>
                  <th scope="col">Paid</th><th scope="col">Difference</th><th scope="col">Your decision</th></tr></thead>
                {data.lines.map(item => <LineRows key={item.line.lineId} item={item} currency={data.currency}
                  busy={busy} open={open} onOpen={setOpen}
                  onSave={body => void save(item.line.revision, body)} />)}
              </table>
            </div>}
        </Panel>
        <Panel title="Billable activity">
          <p className="muted">Compare each recorded time with its source. An activity counts only after a
            supervisor who did not record it confirms the time.</p>
          {data.activities.length === 0 ? <EmptyState message="No billable activity is recorded." />
            : <div className="queue-table-wrap">
              <table className="queue-table data-table" aria-label="Billable activity">
                <thead><tr><th scope="col">Activity</th><th scope="col">Time</th><th scope="col">Minutes</th>
                  <th scope="col">Recorded by</th><th scope="col">Confirmation</th></tr></thead>
                <tbody>{data.activities.map(item => <ActivityRows key={item.eventId} item={item} caseId={caseId} time={time}
                  busy={busy} open={open} onOpen={setOpen} all={data.activities}
                  onSave={body => void save(0, body)} />)}</tbody>
              </table>
            </div>}
        </Panel>
        <Panel title="Recorded decisions">
          {data.decisions.length === 0 ? <EmptyState message="No decision is recorded." />
            : <div className="queue-table-wrap">
              <table className="queue-table data-table" aria-label="Recorded billing decisions">
                <thead><tr><th scope="col">When</th><th scope="col">Decision</th><th scope="col">For</th>
                  <th scope="col">Source reference</th><th scope="col">Note</th><th scope="col">By</th></tr></thead>
                <tbody>{data.decisions.map(d => <tr key={d.id}>
                  <td data-label="When" className="nowrap">{time(d.at)}</td>
                  <td data-label="Decision">{evidenceLabel(d.kind)}</td>
                  <td data-label="For">{d.lineId ?? d.eventId}</td>
                  <td data-label="Source reference">{d.reference ?? 'Stored document'}</td>
                  <td data-label="Note">{d.note ?? ''}</td><td data-label="By">{d.reviewerId}</td>
                </tr>)}</tbody>
              </table>
            </div>}
        </Panel>
      </>}
  </>;
}

function LineRows({ item, currency, busy, open, onOpen, onSave }: {
  item: ReviewLine; currency: string; busy: boolean; open: string;
  onOpen: (key: string) => void; onSave: (body: Body) => void;
}) {
  const { line } = item;
  const selected = item.decisions.find(kind => open === `${line.lineId}/${kind}`);
  return <tbody data-line-id={line.lineId}>
    <tr>
      <td data-label="Line">{line.lineId}{line.previousLineId && <small>Corrects {line.previousLineId}</small>}</td>
      <td data-label="Service day" className="nowrap">{line.serviceDate}</td>
      <td data-label="State">{stateLabel(line.state)}
        {[...item.calculationHolds.map(h => words(h.reason)), ...line.holdReasons.map(words)]
          .filter((v, i, all) => all.indexOf(v) === i).map(v => <small key={v}>{v}</small>)}
        {item.checks.map(c => <small key={c.kind}>{checkKinds[c.kind]}: {c.result}</small>)}
        {item.outcomes?.outcomes.map(o => <small key={o.id}>Payer: {outcomeLabels[o.outcome].toLowerCase()}
          {o.reasons.map(r => ` ${r.code}`).join('')}</small>)}</td>
      <td data-label="Counted">{line.countedMinutes} min<small>{line.units ?? '-'} units</small></td>
      <td data-label="Calculated">{money(line.amount, currency)}</td>
      <td data-label="Submitted">{money(line.submittedAmount, currency)}</td>
      <td data-label="Paid">{line.submissionId ? money(line.paidAmount, currency) : '-'}
        {item.reversedAmount > 0 && <small>{money(item.reversedAmount, currency)} reversed</small>}</td>
      <td data-label="Difference">{money(item.difference, currency)}</td>
      <td data-label="Your decision">
        {item.recordedByYou && <span className="muted">You worked on this line. Another supervisor must review it.</span>}
        {item.decisions.map(kind => <button type="button" key={kind} className="link-button" disabled={busy}
          aria-expanded={selected === kind}
          onClick={() => onOpen(selected === kind ? '' : `${line.lineId}/${kind}`)}>{actions[kind]}</button>)}
        {item.waitingForBilling.map(e => <small key={e.id}>{evidenceLabel(e.kind)}, waiting for the biller</small>)}
      </td>
    </tr>
    {selected && <tr><td colSpan={9} className="expanded-cell">
      <DecisionForm key={selected} kind={selected} item={item} currency={currency} busy={busy} onSave={onSave} />
    </td></tr>}
  </tbody>;
}

function DecisionForm({ kind, item, currency, busy, onSave }: {
  kind: Decision; item: ReviewLine; currency: string; busy: boolean; onSave: (body: Body) => void;
}) {
  const [reference, setReference] = useState('');
  const [note, setNote] = useState('');
  const [externalId, setExternalId] = useState('');
  const [amount, setAmount] = useState('');
  const [allowed, setAllowed] = useState('');
  const [at, setAt] = useState('');
  const [disposition, setDisposition] = useState('');
  const [eventId, setEventId] = useState(item.corrections[0]?.corrected ?? '');
  const [checks, setChecks] = useState<string[]>([]);
  const [check, setCheck] = useState<CheckKind | ''>('');
  const [result, setResult] = useState<'passed' | 'failed' | ''>('');
  const [problem, setProblem] = useState('');
  const { line } = item;
  const noteRequired = kind === 'reversal' || kind === 'adjustment' || kind === 'route_review' ||
    (kind === 'release_check' && result === 'failed');

  const statements: Partial<Record<Decision, [string, string][]>> = {
    eligibility: [
      ['duplicateClear', 'The same work is not billed anywhere else.'],
      ['timingClear', 'The recorded times do not conflict with other work.']],
    submission: [['approve', `I approve submitting ${line.units} units for ${money(line.amount, currency)}.`]],
    correction: [['signatureVerified', 'The signature on the correction is verified, and the author was allowed to sign it.']],
    route_review: [['escrow', 'The Medicaid denial moves this day to municipal escrow.']]
  };

  function submit(event: FormEvent) {
    event.preventDefault();
    const occurred = at ? new Date(at) : null;
    if (occurred && occurred.getTime() > Date.now()) { setProblem('The time is in the future.'); return; }
    setProblem('');
    onSave({
      kind, serviceId: line.serviceId, lineId: line.lineId, reference: reference.trim(),
      note: note.trim() || null,
      ...(kind === 'eligibility' ? { duplicateClear: true, timingClear: true } : {}),
      ...(kind === 'release_check' ? { check, result } : {}),
      ...(kind === 'correction' ? { eventId, signatureVerified: true } : {}),
      ...(['submission', 'payment', 'reversal'].includes(kind) ? { externalId: externalId.trim() } : {}),
      ...(['payment', 'reversal'].includes(kind) ? { amount: Number(amount) } : {}),
      ...(kind === 'payment' && allowed ? { allowed: Number(allowed) } : {}),
      ...(['payment', 'reversal', 'correction'].includes(kind) && occurred ? { occurredAt: occurred.toISOString() } : {}),
      ...(kind === 'adjustment' ? { disposition } : {})
    });
  }

  return <form className="contact-form" aria-label={`${actions[kind]} for ${line.lineId}`} onSubmit={submit}>
    {problem && <div className="error-message" role="alert">{problem}</div>}
    {kind === 'release_check' && <>
      <label>Check
        <select required value={check} onChange={e => setCheck(e.target.value as CheckKind)}>
          <option value="">Select a check</option>
          {Object.entries(checkKinds).map(([value, text]) => <option key={value} value={value}>{text}</option>)}
        </select></label>
      <fieldset><legend>Result</legend>
        {(['passed', 'failed'] as const).map(value => <label key={value}>
          <input type="radio" name={`result-${line.lineId}`} required value={value} checked={result === value}
            onChange={() => setResult(value)} />{' '}{value === 'passed' ? 'Passed' : 'Failed'}</label>)}
      </fieldset></>}
    {kind === 'correction' && <label>Corrected activity
      <select required value={eventId} onChange={e => setEventId(e.target.value)}>
        {item.corrections.map(c => <option key={c.corrected} value={c.corrected}>
          {c.corrected}, replaces {c.previous}</option>)}
      </select></label>}
    {['submission', 'payment', 'reversal'].includes(kind) && <label>
      {kind === 'submission' ? 'Claim reference' : kind === 'payment' ? 'Remittance reference' : 'Reversal reference'}
      <input required maxLength={200} value={externalId} onChange={e => setExternalId(e.target.value)} /></label>}
    {['payment', 'reversal'].includes(kind) && <label>
      {kind === 'payment' ? 'Amount paid' : 'Amount taken back'}
      <input required type="number" inputMode="decimal" min={kind === 'payment' ? '0' : '0.01'} step="0.01" value={amount}
        onChange={e => setAmount(e.target.value)} /></label>}
    {kind === 'payment' && <label>
      Amount allowed (optional, as the advice shows it)
      <input type="number" inputMode="decimal" min={amount || '0'} step="0.01" value={allowed}
        onChange={e => setAllowed(e.target.value)} /></label>}
    {['payment', 'reversal', 'correction'].includes(kind) && <label>
      {kind === 'payment' ? 'Paid on (leave empty for now)' : kind === 'reversal'
        ? 'Taken back on (leave empty for now)' : 'Signed on'}
      <input type="datetime-local" required={kind === 'correction'} value={at} onChange={e => setAt(e.target.value)} /></label>}
    {kind === 'adjustment' && <label>Decision
      <select required value={disposition} onChange={e => setDisposition(e.target.value)}>
        <option value="">Select a decision</option>
        {item.dispositions.map(d => <option key={d} value={d}>{dispositionLabel(d)}</option>)}
      </select></label>}
    <label>Source reference
      <input required maxLength={200} value={reference} placeholder="Document or file you checked"
        onChange={e => setReference(e.target.value)} /></label>
    <label>{noteRequired ? 'Reason' : 'Note (optional)'}
      <input required={noteRequired} maxLength={4000} value={note} onChange={e => setNote(e.target.value)} /></label>
    {(statements[kind] ?? []).map(([id, text]) => <label key={id}>
      <input type="checkbox" required checked={checks.includes(id)}
        onChange={e => setChecks(list => e.target.checked ? [...list, id] : list.filter(v => v !== id))} />{' '}{text}
    </label>)}
    <button type="submit" className="primary-button" disabled={busy}>
      {busy ? 'Saving...' : actions[kind]}</button>
  </form>;
}

function ActivityRows({ item, all, caseId, time, busy, open, onOpen, onSave }: {
  item: Activity; all: Activity[]; caseId: string; time: (value: string) => string; busy: boolean; open: string;
  onOpen: (key: string) => void; onSave: (body: Body) => void;
}) {
  const [service, setService] = useState(item.serviceIds[0] ?? '');
  const [duplicate, setDuplicate] = useState(false);
  const [reference, setReference] = useState('');
  const confirmed = item.confirmedFor.length > 0;
  // One call about several siblings is split between the children, never confirmed whole for one of them.
  const siblings = item.sharedWith.filter(s => !s.confirmed);
  const shared = !confirmed && siblings.length > 0;
  const children = [{ caseId, eventId: item.eventId }, ...siblings];
  const [minutes, setMinutes] = useState<string[]>(() => children.map((_, i) =>
    String(Math.floor((item.minutes ?? 0) / children.length) + (i === 0 ? (item.minutes ?? 0) % children.length : 0))));
  const total = minutes.reduce((sum, m) => sum + (Number(m) || 0), 0);
  // The first of two identical records is the one that counts.
  const original = item.matches.map(id => all.find(a => a.eventId === id)).find(a =>
    a && a.confirmedFor.length > 0 && a.duplicateOf === null && a.eventId !== item.eventId &&
    !all.some(other => other.duplicateOf === item.eventId));
  const canDuplicate = confirmed && item.duplicateOf === null && original !== undefined;
  const expanded = open === `activity/${item.eventId}`;
  const action = duplicate ? 'Mark as duplicate' : shared ? 'Split between the children' : 'Confirm time';

  function submit(event: FormEvent) {
    event.preventDefault();
    if (shared && total !== item.minutes) return;
    onSave({ kind: duplicate ? 'duplicate' : shared ? 'split' : 'activity', eventId: item.eventId,
      reference: reference.trim(), serviceId: confirmed ? item.confirmedFor[0] : service,
      ...(duplicate ? { canonicalEventId: original!.eventId } : {}),
      ...(shared ? { shares: children.map((c, i) => ({ caseId: c.caseId, eventId: c.eventId, minutes: Number(minutes[i]) })) } : {}) });
  }

  return <>
    <tr data-event-id={item.eventId}>
      <td data-label="Activity">{words(item.kind)}<small>{item.eventId}, {words(item.channel)}</small>
        {item.previousEventId && <small>Corrects {item.previousEventId}</small>}
        {item.sharedWith.length > 0 && <small>Also recorded for {item.sharedWith.map(s => s.caseId).join(', ')}</small>}</td>
      <td data-label="Time">{item.start ? time(item.start) : 'No start'}
        <small>to {item.end ? time(item.end) : 'no end'}</small></td>
      <td data-label="Minutes">{item.minutes ?? '-'}</td>
      <td data-label="Recorded by">{item.authorId}<small>{item.sourceBlobId ?? 'No source document'}</small></td>
      <td data-label="Confirmation">
        {item.duplicateOf ? `Duplicate of ${item.duplicateOf}`
          : confirmed ? (item.share ? `Confirmed: ${item.share.minutes} of ${item.share.of} minutes for this child` : 'Confirmed')
          : item.recordedByYou ? <span className="muted">You recorded this. Another supervisor must confirm it.</span>
          : item.minutes === null ? <span className="muted">The time is not complete.</span>
          : item.serviceIds.length === 0 ? <span className="muted">No authorized service covers this day.</span>
          : <button type="button" className="link-button" disabled={busy} aria-expanded={expanded}
              onClick={() => { setDuplicate(false); onOpen(expanded ? '' : `activity/${item.eventId}`); }}>{action}</button>}
        {canDuplicate && !item.recordedByYou && <>{' '}<button type="button" className="link-button" disabled={busy} aria-expanded={expanded}
          onClick={() => { setDuplicate(true); onOpen(expanded ? '' : `activity/${item.eventId}`); }}>
          Mark as duplicate of {original!.eventId}</button></>}
      </td>
    </tr>
    {expanded && <tr><td colSpan={5} className="expanded-cell">
      <form className="contact-form" aria-label={`${duplicate ? 'Duplicate' : shared ? 'Split' : 'Confirm'} ${item.eventId}`}
        onSubmit={submit}>
        {!duplicate && item.serviceIds.length > 1 && <label>Service
          <select value={service} onChange={e => setService(e.target.value)}>
            {item.serviceIds.map(id => <option key={id}>{id}</option>)}</select></label>}
        {shared && <fieldset>
          <legend>Minutes for each child, {item.minutes} in all</legend>
          {children.map((c, i) => <label key={c.caseId}>{i === 0 ? `This case, ${c.caseId}` : `Sibling's case, ${c.caseId}`}
            <input required type="number" inputMode="numeric" min="1" max={item.minutes ?? 1} step="1" value={minutes[i]}
              onChange={e => setMinutes(list => list.map((m, j) => j === i ? e.target.value : m))} /></label>)}
          {total !== item.minutes && <p role="status">The minutes add up to {total}, not {item.minutes}.</p>}
        </fieldset>}
        <label>Source reference
          <input required maxLength={200} value={reference} placeholder="Call log or note you checked"
            onChange={e => setReference(e.target.value)} /></label>
        <label><input type="checkbox" required />{' '}{duplicate
          ? `This is the same activity as ${original!.eventId}. It must count once.`
          : shared ? `The recorded ${item.minutes} minutes match the source and were about these children, split as entered.`
          : `The recorded ${item.minutes} minutes match the source, and all of them were for this child.`}</label>
        <button type="submit" className="primary-button" disabled={busy || (shared && total !== item.minutes)}>
          {busy ? 'Saving...' : action}</button>
      </form>
    </td></tr>}
  </>;
}
