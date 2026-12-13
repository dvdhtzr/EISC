import { useState } from 'react';
import { Link } from 'react-router-dom';
import type { BillingDetail, BillingOperation } from './billing';
import { useBillingMutation } from './billingMutation';

const labels: Record<BillingOperation, string> = {
  refresh: 'Refresh calculation', validate: 'Validate eligibility',
  hold: 'Place on hold', release: 'Review for release',
  correct: 'Record signed correction'
};

function operations(state: string): BillingOperation[] {
  switch (state) {
    case 'Calculated': return ['validate', 'refresh', 'hold'];
    case 'Held': return ['validate', 'release', 'refresh', 'hold'];
    case 'Validated': return ['release', 'refresh', 'hold'];
    case 'Released': return ['refresh', 'hold'];
    case 'Submitted':
    case 'RemittanceRecorded':
    case 'Reconciled':
    case 'ReconciliationReview': return ['correct'];
    default: return [];
  }
}

export default function BillingActions({ data, csrf, ready, onRefresh,
  onSessionExpired }: {
  data: BillingDetail; csrf: string; ready: boolean;
  onRefresh: () => void; onSessionExpired: () => void;
}) {
  const available = operations(data.line.state);
  const [operation, setOperation] = useState<BillingOperation>('validate');
  const [evidenceId, setEvidenceId] = useState('');
  const [reason, setReason] = useState('');
  const mutation = useBillingMutation(csrf,onRefresh,onSessionExpired);
  const selected = available.includes(operation) ? operation : available[0];
  const evidence = data.registeredEvidence.filter(e =>
    e.kind === (selected === 'correct' ? 'correction' : 'eligibility'));
  const validEvidence = evidence.some(e => e.id === evidenceId);
  const needsEvidence = selected === 'correct' || selected === 'release';
  const disabled = !ready || mutation.busy || !!mutation.pending;

  return <section className="evaluation-panel">
    <h2>Authorized next action</h2>
    {!selected && <p>No further browser actions are available in this state.</p>}
    {selected && <fieldset disabled={disabled}>
      <legend>Review operation</legend>
      <label>Action <select value={selected} onChange={e => {
        setOperation(e.target.value as BillingOperation); setEvidenceId('');
      }}>
        {available.map(op => <option key={op} value={op}>{labels[op]}</option>)}
      </select></label>
      {['validate','release','correct'].includes(selected) && <p>
        <label>Registered evidence <select value={validEvidence ? evidenceId : ''}
          onChange={e => setEvidenceId(e.target.value)}>
          <option value="">No evidence selected</option>
          {evidence.map(e => <option key={e.id} value={e.id}>
            {e.id} | Source {e.sourceBlobId}
          </option>)}
        </select></label>
      </p>}
      {needsEvidence && !validEvidence && <p>Applicable evidence must be selected.</p>}
      {selected === 'hold' && <p><label>Hold reason
        <input maxLength={120} value={reason}
          onChange={e => setReason(e.target.value)} />
      </label></p>}
      {selected === 'correct' && <p>This creates a separate correction line.
        The original financial record remains unchanged.</p>}
      <button className="primary-button"
        disabled={(needsEvidence && !validEvidence) || (selected === 'hold' && !reason.trim())}
        onClick={() => mutation.begin(data.line.lineId,selected,data.line.revision,{
          evidenceId: validEvidence && ['validate','release','correct'].includes(selected)
            ? evidenceId : undefined,
          reason: selected === 'hold' ? reason.trim() : undefined
        })}>{labels[selected]}</button>
    </fieldset>}
    {mutation.message && <p role="status">{mutation.message}</p>}
    {mutation.pending && <>
      <button className="secondary-button" disabled={mutation.busy}
        onClick={mutation.retry}>Retry identical request</button>
      {mutation.canEdit && <button className="secondary-button"
        onClick={mutation.editRejected}>Edit rejected request</button>}
    </>}
    {mutation.result && mutation.result.line.lineId !== data.line.lineId &&
      <Link to={`/billing/lines/${encodeURIComponent(mutation.result.line.lineId)}`}>
        Open recorded correction
      </Link>}
    <p>Registered evidence remains subject to server validation.
      No external claim or payment is initiated.</p>
  </section>;
}
