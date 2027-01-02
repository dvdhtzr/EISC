import { useState } from 'react';
import type { ReactNode } from 'react';
import { money } from './billing';
import { outcomeLabels, ownerLabels } from './claims';
import type { ClaimProgress, PayerOutcome } from './claims';
import { DateField, Submit } from './TransitionForms';

// One record after the submission of a claim, or relief from its filing limit before it. The kind decides its fields.
export type PaymentContent =
  | { kind: 'relief'; documentation: string; noticeSentOn: string; acknowledgedOn: string; acknowledgment: string; note: null }
  | { kind: 'outcome'; outcome: PayerOutcome; decidedOn: string; reference: string; reasons: { code: string; text: string }[];
    responsible: string | null; missing: string | null; note: null }
  | { kind: 'correction'; corrects: string; correction: string; decidedOn: string; reference: string; note: null }
  | { kind: 'remittance'; paidOn: string; amount: number; allowed: number | null; reference: string; note: null }
  | { kind: 'confirmation'; remittanceId: string; sourceReference: string; note: null };

type RecordPayment = (content: PaymentContent, notice: string) => void;
const failures: PayerOutcome[] = ['rejected', 'denied', 'partly_paid'];
const responsibleLabels = { ...ownerLabels, biller: 'the biller' };

// The filing limit, the payer's decisions and the money of one claim, and the next record its biller or supervisor makes.
export function ClaimPaymentsPanel({ claimId, progress, actingAs, isOpen, today, busy, open, toggle, record }: {
  claimId: string; progress: ClaimProgress; actingAs: 'biller' | 'supervisor'; isOpen: boolean; today: string; busy: boolean;
  open: string | null; toggle: (key: string) => void; record: RecordPayment;
}) {
  const { filing, payments } = progress;
  const billing = isOpen && actingAs === 'biller';
  const form = (key: string, label: string, body: ReactNode) => <>
    <button type="button" className="secondary-button" aria-expanded={open === key} disabled={busy} onClick={() => toggle(key)}>{label}</button>
    {open === key && body}
  </>;
  const decided = payments.latest === 'accepted' || payments.latest === 'paid' || payments.latest === 'partly_paid';
  return <div className="claim-payments">
    {!progress.submission && filing.limit && <p>Filing limit {filing.limit}
      {filing.relief ? `, with relief acknowledged on ${filing.relief.acknowledgedOn} (${filing.relief.acknowledgment})` : ''}.
      {filing.holds.includes('filing_limit_passed') && ' It has passed: record relief before the claim goes on.'}
      {filing.holds.includes('relief_limit_passed') && ' It has passed even with its relief: the claim cannot be submitted.'}</p>}
    {billing && progress.next === 'record_relief' && form(`relief:${claimId}`, 'Record filing relief',
      <ReliefForm claimId={claimId} today={today} busy={busy} onSubmit={c => record(c, 'The filing relief was recorded.')} />)}
    {payments.outcomes.length > 0 && <ul aria-label="Payer decisions">{payments.outcomes.map(o => <li key={o.id}>
      {outcomeLabels[o.outcome]} on {o.decidedOn}, reference {o.reference}
      {o.reasons.map(r => ` · ${r.code}: ${r.text}`).join('')}
      {o.missing && ` · ${responsibleLabels[o.responsible ?? 'coordinator']} must supply: ${o.missing}`}
      {o.correction && ` · ${o.correction}`}. Recorded by {o.recordedBy}.</li>)}</ul>}
    {payments.remittances.length > 0 && <ul aria-label="Remittances">{payments.remittances.map(r => <li key={r.id}>
      {money(r.amount)} paid on {r.paidOn}, remittance {r.reference}, posted by {r.postedBy}.
      {r.confirmation ? ` Confirmed by ${r.confirmation.by} against ${r.confirmation.sourceReference}.` : ' Not confirmed yet.'}
      {r.deposit ? ` In deposit ${r.deposit.bankReference} of ${r.deposit.depositedOn}.` : ''}
      {isOpen && actingAs === 'supervisor' && !r.confirmation && <> {form(`confirm:${r.id}`, `Confirm the remittance ${r.reference}`,
        <ConfirmForm remittanceId={r.id} busy={busy} onSubmit={c => record(c, 'The remittance was confirmed.')} />)}</>}
    </li>)}</ul>}
    {progress.submission && payments.expected != null && <p>Paid {money(payments.paid)} of {money(payments.expected)}
      {payments.outstanding ? `; ${money(payments.outstanding)} outstanding` : ''}.</p>}
    {billing && progress.submission && (payments.needsCorrection
      ? form(`correct:${claimId}`, 'Record the correction',
        <CorrectionForm claimId={claimId} corrects={payments.latestId ?? ''} earliest={progress.submission.submittedOn} today={today}
          busy={busy} onSubmit={c => record(c, 'The correction was recorded.')} />)
      : <>
        {form(`outcome:${claimId}`, "Record the payer's decision",
          <OutcomeForm claimId={claimId} earliest={progress.submission.submittedOn} today={today} busy={busy}
            onSubmit={c => record(c, "The payer's decision was recorded.")} />)}
        {decided && form(`remit:${claimId}`, 'Record a remittance',
          <RemittanceForm claimId={claimId} earliest={progress.submission.submittedOn} today={today} busy={busy}
            onSubmit={c => record(c, 'The remittance was recorded.')} />)}
      </>)}
  </div>;
}

function Text({ id, label, value, set, busy, required = true, max = 200 }: {
  id: string; label: string; value: string; set: (value: string) => void; busy: boolean; required?: boolean; max?: number;
}) {
  return <>
    <label htmlFor={id}>{label}</label>
    <input id={id} required={required} maxLength={max} autoComplete="off" value={value} disabled={busy} onChange={e => set(e.target.value)} />
  </>;
}

function ReliefForm({ claimId, today, busy, onSubmit }: {
  claimId: string; today: string; busy: boolean; onSubmit: (c: PaymentContent) => void;
}) {
  const [documentation, setDocumentation] = useState('');
  const [sent, setSent] = useState('');
  const [acknowledged, setAcknowledged] = useState('');
  const [acknowledgment, setAcknowledgment] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind: 'relief', documentation: documentation.trim(), noticeSentOn: sent, acknowledgedOn: acknowledged,
      acknowledgment: acknowledgment.trim(), note: null });
  }}>
    <Text id={`relief-why-${claimId}`} label="Why the claim is late, as documented" value={documentation} set={setDocumentation} busy={busy} max={500} />
    <DateField id={`relief-sent-${claimId}`} label="Notice sent to the payer on" value={sent} set={setSent} busy={busy} min="2020-01-01" max={today} />
    <DateField id={`relief-ack-${claimId}`} label="Acknowledged by the payer on" value={acknowledged} set={setAcknowledged} busy={busy}
      min={sent || '2020-01-01'} max={today} />
    <Text id={`relief-ref-${claimId}`} label="Reference of the acknowledgment" value={acknowledgment} set={setAcknowledgment} busy={busy} />
    <Submit label="Record the relief" busy={busy} />
  </form>;
}

function OutcomeForm({ claimId, earliest, today, busy, onSubmit }: {
  claimId: string; earliest: string; today: string; busy: boolean; onSubmit: (c: PaymentContent) => void;
}) {
  const [outcome, setOutcome] = useState<PayerOutcome | ''>('');
  const [on, setOn] = useState(today);
  const [reference, setReference] = useState('');
  const [code, setCode] = useState('');
  const [text, setText] = useState('');
  const [responsible, setResponsible] = useState('');
  const [missing, setMissing] = useState('');
  const failure = outcome !== '' && failures.includes(outcome);
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    if (!outcome) return;
    onSubmit({ kind: 'outcome', outcome, decidedOn: on, reference: reference.trim(),
      reasons: code.trim() ? [{ code: code.trim(), text: text.trim() }] : [],
      responsible: failure ? responsible : null, missing: failure ? missing.trim() : null, note: null });
  }}>
    <label htmlFor={`outcome-${claimId}`}>The payer's decision</label>
    <select id={`outcome-${claimId}`} required value={outcome} disabled={busy} onChange={e => setOutcome(e.target.value as PayerOutcome)}>
      <option value="">Choose</option>
      {(['accepted', 'paid', 'partly_paid', 'rejected', 'denied'] as const).map(o => <option key={o} value={o}>{outcomeLabels[o]}</option>)}
    </select>
    <DateField id={`outcome-on-${claimId}`} label="Decided on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <Text id={`outcome-ref-${claimId}`} label="Payer's reference" value={reference} set={setReference} busy={busy} />
    <Text id={`outcome-code-${claimId}`} label={failure ? 'Reason code, as received' : 'Reason code, if the payer gave one'} value={code}
      set={setCode} busy={busy} required={failure} max={40} />
    <Text id={`outcome-text-${claimId}`} label="Reason wording, as received" value={text} set={setText} busy={busy}
      required={failure || code.trim() !== ''} max={1000} />
    {failure && <>
      <label htmlFor={`outcome-who-${claimId}`}>Who must supply what is missing</label>
      <select id={`outcome-who-${claimId}`} required value={responsible} disabled={busy} onChange={e => setResponsible(e.target.value)}>
        <option value="">Choose</option>
        <option value="coordinator">The coordinator</option>
        <option value="supervisor">A supervisor</option>
        <option value="biller">The biller</option>
      </select>
      <Text id={`outcome-missing-${claimId}`} label="What is missing" value={missing} set={setMissing} busy={busy} max={500} />
    </>}
    <Submit label="Record the decision" busy={busy} />
  </form>;
}

function CorrectionForm({ claimId, corrects, earliest, today, busy, onSubmit }: {
  claimId: string; corrects: string; earliest: string; today: string; busy: boolean; onSubmit: (c: PaymentContent) => void;
}) {
  const [correction, setCorrection] = useState('');
  const [on, setOn] = useState(today);
  const [reference, setReference] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind: 'correction', corrects, correction: correction.trim(), decidedOn: on, reference: reference.trim(), note: null });
  }}>
    <Text id={`correction-${claimId}`} label="What was corrected" value={correction} set={setCorrection} busy={busy} max={500} />
    <DateField id={`correction-on-${claimId}`} label="Corrected on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <Text id={`correction-ref-${claimId}`} label="Reference of the corrected claim" value={reference} set={setReference} busy={busy} />
    <Submit label="Record the correction" busy={busy} />
  </form>;
}

function RemittanceForm({ claimId, earliest, today, busy, onSubmit }: {
  claimId: string; earliest: string; today: string; busy: boolean; onSubmit: (c: PaymentContent) => void;
}) {
  const [on, setOn] = useState(today);
  const [amount, setAmount] = useState('');
  const [allowed, setAllowed] = useState('');
  const [reference, setReference] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind: 'remittance', paidOn: on, amount: Number(amount), allowed: allowed ? Number(allowed) : null,
      reference: reference.trim(), note: null });
  }}>
    <DateField id={`remit-on-${claimId}`} label="Paid on" value={on} set={setOn} busy={busy} min={earliest} max={today} />
    <label htmlFor={`remit-amount-${claimId}`}>Amount paid</label>
    <input id={`remit-amount-${claimId}`} type="number" required min="0" step="0.01" value={amount} disabled={busy}
      onChange={e => setAmount(e.target.value)} />
    <label htmlFor={`remit-allowed-${claimId}`}>Amount allowed (optional)</label>
    <input id={`remit-allowed-${claimId}`} type="number" min={amount || '0'} step="0.01" value={allowed} disabled={busy}
      onChange={e => setAllowed(e.target.value)} />
    <Text id={`remit-ref-${claimId}`} label="Remittance reference" value={reference} set={setReference} busy={busy} />
    <Submit label="Record the remittance" busy={busy} />
  </form>;
}

function ConfirmForm({ remittanceId, busy, onSubmit }: { remittanceId: string; busy: boolean; onSubmit: (c: PaymentContent) => void }) {
  const [source, setSource] = useState('');
  return <form className="operational-form" onSubmit={event => {
    event.preventDefault();
    onSubmit({ kind: 'confirmation', remittanceId, sourceReference: source.trim(), note: null });
  }}>
    <Text id={`confirm-${remittanceId}`} label="Remittance advice you checked" value={source} set={setSource} busy={busy} />
    <Submit label="Confirm the remittance" busy={busy} />
  </form>;
}
