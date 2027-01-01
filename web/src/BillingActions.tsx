import { useState } from 'react';
import { Link } from 'react-router-dom';
import { evidenceLabel, lineLink, money } from './billing';
import type { BillingDetail, BillingOperation } from './billing';
import { useBillingMutation } from './billingMutation';
import { Panel } from './WorkspaceComponents';

const labels: Record<BillingOperation, string> = {
  refresh: 'Refresh calculation', validate: 'Validate eligibility',
  hold: 'Place on hold', release: 'Review for release',
  correct: 'Record signed correction', submit: 'Record submission',
  transfer: 'Record delivery', post_payment: 'Post payment',
  reconcile: 'Reconcile', reverse: 'Record reversal', close: 'Close review'
};

// The supervisor's decision that each step needs.
const evidenceFor: Partial<Record<BillingOperation, string>> = {
  validate: 'eligibility', release: 'eligibility', submit: 'eligibility', correct: 'correction',
  post_payment: 'payment', reverse: 'reversal', close: 'adjustment'
};

const preferred: Record<string, BillingOperation> = {
  resolve_calculation: 'refresh', validate: 'validate', release: 'release', submit: 'submit',
  record_delivery: 'transfer', await_receipt: 'transfer', deliver_again: 'transfer',
  resolve_delivery: 'transfer', post_payment: 'post_payment', reconcile: 'reconcile',
  reverse: 'reverse', correct: 'correct', close: 'close'
};

function operations(data: BillingDetail): BillingOperation[] {
  const { state } = data.line;
  switch (state) {
    case 'Calculated': return ['validate', 'refresh', 'hold'];
    case 'Held': return ['validate', 'release', 'refresh', 'hold'];
    case 'Validated': return ['release', 'refresh', 'hold'];
    case 'Released': return ['submit', 'refresh', 'hold'];
    case 'CorrectionReview': return ['close'];
  }
  if (!data.line.submissionId) return [];
  const after: BillingOperation[] = ['post_payment', 'reverse', 'correct'];
  // A received delivery is repeated only after the correction of the payer's rejection or denial.
  if (data.transfers.at(-1)?.status !== 'Received' || data.outcomes.resend === 'corrected') after.unshift('transfer');
  if (state === 'RemittanceRecorded' || (state === 'ReconciliationReview' && data.difference === 0))
    after.unshift('reconcile');
  if (state === 'ReconciliationReview') after.unshift('close');
  return after.filter(op => op !== 'correct' || !data.correctionLineId);
}

export default function BillingActions({ data, csrf, ready, onRefresh,
  onSessionExpired }: {
  data: BillingDetail; csrf: string; ready: boolean;
  onRefresh: () => void; onSessionExpired: () => void;
}) {
  const available = operations(data);
  const [operation, setOperation] = useState<BillingOperation | ''>('');
  const [evidenceId, setEvidenceId] = useState('');
  const [approvalId, setApprovalId] = useState('');
  const [reason, setReason] = useState('');
  const [attempt, setAttempt] = useState('');
  const [destination, setDestination] = useState('');
  const [outcome, setOutcome] = useState('received');
  const mutation = useBillingMutation(csrf, onRefresh, onSessionExpired);

  const next = preferred[data.nextStep];
  const selected = operation && available.includes(operation) ? operation
    : available.includes(next) ? next : available[0];
  const describe = (e: BillingDetail['registeredEvidence'][number]) =>
    `${data.references[e.id]?.reference ?? e.id}${e.amount === null ? '' : `, ${money(e.amount, data.currency)}`}`;
  const options = (kind: string | undefined) => data.registeredEvidence.filter(e => e.kind === kind);
  const kind = selected && evidenceFor[selected];
  const evidence = options(kind);
  const approvals = selected === 'submit' ? options('submission') : [];
  const evidenceOk = evidence.some(e => e.id === evidenceId);
  const approvalOk = approvals.some(e => e.id === approvalId);
  const last = data.transfers.at(-1);
  const sending = selected === 'transfer' &&
    (!last || last.status === 'Rejected' || data.outcomes.resend === 'corrected');
  const disabled = !ready || mutation.busy || !!mutation.pending;
  const incomplete =
    (kind !== undefined && selected !== 'validate' && !evidenceOk) ||
    (selected === 'submit' && !approvalOk) || (selected === 'hold' && !reason.trim()) ||
    (selected === 'transfer' && (sending ? !attempt.trim() || !destination.trim() : !reason.trim()));

  function submit() {
    if (!selected) return;
    mutation.begin(data.line.lineId, selected, data.line.revision, {
      evidenceId: evidenceOk ? evidenceId : undefined,
      approvalId: approvalOk ? approvalId : undefined,
      reason: selected === 'hold' || (selected === 'transfer' && !sending) ? reason.trim() : undefined,
      ...(selected === 'transfer' ? {
        transferAction: sending ? 'send' : outcome,
        attemptId: sending ? attempt.trim() : last!.attemptId,
        destination: sending ? destination.trim() : undefined
      } : {})
    });
  }

  return <Panel title="Authorized next action">
    {!selected && <p>No further browser actions are available in this state.</p>}
    {selected && <fieldset disabled={disabled} className="contact-form">
      <label>Action <select value={selected} onChange={e => {
        setOperation(e.target.value as BillingOperation); setEvidenceId(''); setApprovalId(''); setReason('');
      }}>
        {available.map(op => <option key={op} value={op}>{labels[op]}</option>)}
      </select></label>
      {kind && <label>Registered evidence <select value={evidenceOk ? evidenceId : ''}
          onChange={e => setEvidenceId(e.target.value)}>
          <option value="">{evidence.length ? 'Select the evidence' : 'None recorded'}</option>
          {evidence.map(e => <option key={e.id} value={e.id}>{evidenceLabel(e.kind)}: {describe(e)}</option>)}
        </select></label>}
      {selected === 'submit' && <label>Submission approval <select value={approvalOk ? approvalId : ''}
          onChange={e => setApprovalId(e.target.value)}>
          <option value="">{approvals.length ? 'Select the approval' : 'None recorded'}</option>
          {approvals.map(e => <option key={e.id} value={e.id}>{describe(e)}</option>)}
        </select></label>}
      {kind && evidence.length === 0 && <p className="muted">
        A supervisor with billing review access must record this decision first.</p>}
      {kind && kind !== 'eligibility' && evidence.length > 0 && !evidenceOk &&
        <p>Applicable evidence must be selected.</p>}
      {selected === 'hold' && <label>Hold reason
        <input maxLength={120} value={reason} onChange={e => setReason(e.target.value)} /></label>}
      {sending && <>
        <label>Delivery reference
          <input maxLength={200} value={attempt} onChange={e => setAttempt(e.target.value)} /></label>
        <label>Sent to
          <input maxLength={200} value={destination} onChange={e => setDestination(e.target.value)} /></label>
      </>}
      {selected === 'transfer' && !sending && <>
        <label>Outcome of delivery {last!.attemptId}
          <select value={outcome} onChange={e => setOutcome(e.target.value)}>
            <option value="received">The payer received it</option>
            <option value="rejected">The payer did not receive it</option>
            {last!.status === 'Sent' && <option value="uncertain">Not certain whether it arrived</option>}
          </select></label>
        <label>{outcome === 'received' ? 'Receipt reference' : 'Reason'}
          <input maxLength={500} value={reason} onChange={e => setReason(e.target.value)} /></label>
      </>}
      {selected === 'correct' && <p>This creates a separate correction line.
        The original financial record remains unchanged.</p>}
      <button type="button" className="primary-button" disabled={incomplete} onClick={submit}>{labels[selected]}</button>
    </fieldset>}
    {mutation.message && <p role="status">{mutation.message}</p>}
    {mutation.pending && <div className="action-row">
      <button type="button" className="secondary-button" disabled={mutation.busy}
        onClick={mutation.retry}>Retry identical request</button>
      {mutation.canEdit && <button type="button" className="secondary-button"
        onClick={mutation.editRejected}>Edit rejected request</button>}
    </div>}
    {mutation.result && mutation.result.line.lineId !== data.line.lineId &&
      <Link to={lineLink(mutation.result.line.lineId)}>Open recorded correction</Link>}
    <p className="muted">EISC records what was done. It sends no claim and starts no payment.</p>
  </Panel>;
}
