import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest, recoveryAcknowledged } from './auth';
import { workspacePath } from './coordinator';
import type { CaseEvent, Fact, PaponeContent } from './coordinator';
import { emptyPapone, PaponeFields } from './Papone';

const activities = [
  ['service_coordination', 'live_phone', 'Coordination phone call'],
  ['service_coordination', 'in_person', 'In-person coordination'],
  ['staffing_call', 'live_phone', 'Staffing phone call'],
  ['voicemail', 'voicemail', 'Voicemail'],
  ['written_update', 'written_update', 'Written update'],
  ['filing', 'filing', 'Filing'],
  ['contact_attempt', 'phone_attempt', 'Unanswered call - no message left']
] as const;

interface ContactBody {
  kind: string;
  channel: string;
  start: string | null;
  end: string | null;
  businessEffectiveAt: string;
  facts: Fact[];
  followup: { factId: string; dueAt: string } | null;
  papone: PaponeContent;
  previousEventId: string | null;
}

interface Receipt {
  event: CaseEvent;
  derivedTaskId: string | null;
}

interface PreparedContact {
  key: string;
  body: ContactBody;
}

interface Props {
  caseId: string;
  csrf: string;
  events: CaseEvent[];
  correction?: CaseEvent;
  intakeAllowed?: boolean;
  onSaved: (receipt: Receipt) => void;
  onPendingChange: (pending: boolean) => void;
  onSessionExpired: () => void;
}

export default function ContactForm({
  caseId, csrf, events, correction, intakeAllowed, onSaved, onPendingChange, onSessionExpired
}: Props) {
  const [activity, setActivity] = useState(() => Math.max(0, activities.findIndex(
    item => item[0] === correction?.kind && item[1] === correction?.channel)));
  const [papone, setPapone] = useState<PaponeContent>(
    correction?.papone?.content ?? emptyPapone);
  const [effective, setEffective] = useState('');
  const [start, setStart] = useState('');
  const [end, setEnd] = useState('');
  const [facts, setFacts] = useState(correction?.confirmedFacts.map(f => ({
    text: f.text, attributedTo: f.attributedTo
  })) ?? [{ text: '', attributedTo: 'osc' }]);
  const [delegatedReport,setDelegatedReport] = useState('');
  const [delegatedFinding,setDelegatedFinding] = useState('');
  const [initialContact, setInitialContact] = useState(false);
  const [initialAppointment, setInitialAppointment] = useState(false);
  const [remoteReason, setRemoteReason] = useState('');
  const [commitment, setCommitment] = useState('');
  const [due, setDue] = useState('');
  const [pending, setPending] = useState<PreparedContact | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const sending = useRef(false);
  const isAttempt = activities[activity][0] === 'contact_attempt';

  const noConversation = ['contact_attempt','voicemail','filing'].includes(activities[activity][0]);
  const allowsFollowup = !correction && [
    'service_coordination', 'voicemail', 'contact_attempt'
  ].includes(activities[activity][0]);
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;

  useEffect(() => {
    if (!pending) return;
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      event.returnValue = '';
    };
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [pending]);

  useEffect(() => {
    if (!pending) return;

    const acknowledged = (event: Event) => {
      const detail = (event as CustomEvent<{ key: string }>).detail;
      if (detail?.key !== pending.key) return;
      setPending(null);
      onPendingChange(false);
    };

    window.addEventListener(recoveryAcknowledged, acknowledged);
    return () => window.removeEventListener(recoveryAcknowledged, acknowledged);
  }, [pending, onPendingChange]);

  async function send(request: PreparedContact, retry: boolean) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setError('');
    setPending(request);
    onPendingChange(true);

    try {
      const receipt = await browserRequest<Receipt>(
        `${workspacePath(caseId)}/contacts`, {
          method: 'POST',
          csrf,
          write: { key: request.key, version: request.body.previousEventId ?? 'new' },
          body: request.body
        });

      if (!receipt?.event?.id ||
          (request.body.followup && !receipt.derivedTaskId)) {
        throw new Error('Incomplete receipt');
      }

      setPending(null);
      onPendingChange(false);
      onSaved(receipt);
    } catch (failure) {
      const rejected = failure instanceof ApiError
        && [400, 401, 403, 409, 415, 428, 429].includes(failure.status);

      if (rejected && !retry) {
        setPending(null);
        onPendingChange(false);

        if (failure.status === 401) {
          onSessionExpired();
        } else {
          setError(failure.status === 403
            ? 'This operation is not authorized.'
            : failure.status === 409
              ? 'The service rejected this operation because of a conflict.'
              : 'The service rejected the request. Review your entries and retry.');
        }
      } else {
        setError('Save could not be confirmed. Retry the same submission. Do not create another contact until the outcome is known.');
      }
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || sending.current) return;

    try {
      const iso = (value: string) => new Date(value).toISOString();
      const [kind, channel] = activities[activity];
      const confirmed: Fact[] = facts.map((fact, index) => ({
        id: `F${index + 1}`,
        text: fact.text.trim(),
        attributedTo: fact.attributedTo
      }));

      if (confirmed.some(fact => !fact.text))
        throw new Error('Enter each confirmed fact.');

      if (isAttempt && confirmed.some(
          fact => fact.attributedTo !== 'osc'))
        throw new Error(
          'An unanswered call must contain coordinator-reported facts.'
        );

      if (isAttempt && !correction && (!commitment.trim() || !due))
        throw new Error('Enter the retry action and deadline.');

      const body: ContactBody = {
        kind: correction?.kind ?? kind, channel: correction?.channel ?? channel,
        start: correction ? correction.start : start ? iso(start) : null,
        end: correction ? correction.end : end ? iso(end) : null,
        businessEffectiveAt: correction?.businessEffectiveAt ?? iso(effective),
        facts: correction?.confirmedFacts ?? confirmed,
        followup: null,
        papone: { ...papone,
          purpose: papone.purpose?.trim() || null,
          action: papone.action?.trim() || null,
          participantId: noConversation ? null : papone.participantId,
          participantResponse: noConversation ? null : papone.participantResponse?.trim() || null,
          outcome: papone.outcome?.trim() || null,
          nextSteps: papone.nextSteps?.trim() || null,
          evidence: papone.evidence?.trim() || null
        },
        previousEventId: correction?.id ?? null
      };

      if (intakeAllowed && !correction && kind === 'service_coordination' &&
          (initialContact || initialAppointment)) {
        if (!body.papone.participantId || !body.papone.participantResponse ||
            !confirmed.some(fact => fact.attributedTo === 'parent'))
          throw new Error('Record the actual family participant and response, with a parent-reported fact.');
        if (initialContact) body.facts.push({ id: 'intake_initial_contact',
          text: 'Coordinator reports actual initial family contact.', attributedTo: 'osc' });
        if (initialAppointment) {
          if (channel === 'live_phone' && !remoteReason.trim())
            throw new Error('Record the family-driven reason for a remote initial appointment.');
          body.facts.push({ id: 'intake_initial_appointment', attributedTo: 'osc',
            text: channel === 'live_phone' ? remoteReason.trim() : 'Coordinator reports in-person initial appointment.' });
        }
      }

      if (!correction && (delegatedReport.trim() || delegatedFinding.trim())) {
        if (kind !== 'service_coordination' || !['live_phone','in_person'].includes(channel) ||
            !/^[0-9a-f]{32}$/.test(delegatedReport.trim()) || !delegatedFinding.trim() ||
            !body.papone.participantId || !body.papone.participantResponse ||
            !confirmed.some(fact => fact.attributedTo === 'parent'))
          throw new Error('Enter the exact delegated report reference and your actual live family follow-up finding, including participant and parent-reported fact.');
        body.facts.push({id:'delegated_followup:'+delegatedReport.trim(),
          text:delegatedFinding.trim(),attributedTo:'osc'});
      }

      if (allowsFollowup && (commitment.trim() || due)) {
        if (!commitment.trim() || !due)
          throw new Error('Enter both the commitment and its deadline.');

        body.facts.push({
          id: 'commitment',
          text: commitment.trim(),
          attributedTo: 'osc'
        });

        body.followup = { factId: 'commitment', dueAt: iso(due) };

        if (Date.parse(body.followup.dueAt) <
            Date.parse(body.end ?? body.businessEffectiveAt))
          throw new Error('The deadline cannot precede the commitment.');
      }

      if (body.facts.length > 30) throw new Error('A contact may contain at most 30 confirmed facts, including milestone and commitment facts.');
      void send({ key: crypto.randomUUID(), body }, false);
    } catch (failure) {
      setError(failure instanceof Error
        ? failure.message : 'Review the recorded activity times.');
    }
  }

  function updateFact(index: number, change: Partial<typeof facts[number]>) {
    setFacts(items => items.map((fact, i) =>
      i === index ? { ...fact, ...change } : fact));
  }

  return (
    <form className="operational-form" onSubmit={submit}>
      {error && <div className="error-message" role="alert">{error}</div>}

      {correction && <p>Linked narrative correction to {correction.id}.
        Original activity, facts, interval and follow-up are retained.</p>}
      <fieldset disabled={Boolean(correction) || busy || pending !== null}>
        <legend>Activity details</legend>
        <label htmlFor="activity">Activity type</label>
        <select id="activity" value={activity} autoFocus
          onChange={e => setActivity(Number(e.target.value))}>
          {activities.map((item, index) =>
            <option key={index} value={index}>{item[2]}</option>)}
        </select>

        <p className="muted">Enter times in your device's time zone: {zone}.</p>
        <label htmlFor="activity-time">Activity date and time</label>
        <input id="activity-time" type="datetime-local" required
          value={effective} onChange={e => setEffective(e.target.value)} />

        <div className="form-columns">
          <div>
            <label htmlFor="activity-start">Start time (if known)</label>
            <input id="activity-start" type="datetime-local"
              value={start} onChange={e => setStart(e.target.value)} />
          </div>
          <div>
            <label htmlFor="activity-end">End time (if known)</label>
            <input id="activity-end" type="datetime-local"
              value={end} onChange={e => setEnd(e.target.value)} />
          </div>
        </div>
      </fieldset>

      <fieldset disabled={Boolean(correction) || busy || pending !== null}>
        <legend>Confirmed facts</legend>
        {!correction && (activities[activity][0] === 'service_coordination' || delegatedReport || delegatedFinding) && <>
          <details>
            <summary>Document follow-up to a delegated report</summary>
            <p>Use only after accepting the handoff and actually speaking with the family. This records a factual reference; it does not link evidence or close a task.</p>
            <label htmlFor="delegated-reference">Delegated report reference</label>
            <input id="delegated-reference" maxLength={32} value={delegatedReport}
              onChange={e=>setDelegatedReport(e.target.value)} />
            <label htmlFor="delegated-finding">Primary follow-up finding</label>
            <textarea id="delegated-finding" rows={3} maxLength={4000} value={delegatedFinding}
              onChange={e=>setDelegatedFinding(e.target.value)} />
          </details>
        </>}
        {facts.map((fact, index) => (
          <div className="fact-input" key={index}>
            <label htmlFor={`fact-${index}`}>Fact {index + 1}</label>
            <textarea id={`fact-${index}`} required rows={3}
              maxLength={4000} value={fact.text}
              onChange={e => updateFact(index, { text: e.target.value })} />
            <label htmlFor={`source-${index}`}>Reported by</label>
            <select id={`source-${index}`} value={fact.attributedTo}
              onChange={e => updateFact(index, { attributedTo: e.target.value })}>
              <option value="osc">Coordinator</option>
              <option value="parent">Parent</option>
              <option value="staffer">Agency staffer</option>
            </select>
          </div>
        ))}
        <div className="action-row">
          <button type="button" className="secondary-button"
            disabled={facts.length >= 29}
            onClick={() => setFacts(items => [...items, {
              text: '', attributedTo: 'osc'
            }])}>Add fact</button>
          {facts.length > 1 && <button type="button"
            className="text-button"
            onClick={() => setFacts(items => items.slice(0, -1))}>
            Remove last fact
          </button>}
        </div>
      </fieldset>

      <fieldset disabled={busy || pending !== null}>
        <legend>Manual PAPONE documentation</legend>
        <PaponeFields value={papone} onChange={setPapone}
          events={events.filter(item => item.id !== correction?.id)}
          noConversation={noConversation} correction={Boolean(correction)} />
      </fieldset>

      {intakeAllowed && !correction && activities[activity][0] === 'service_coordination' && (
        <fieldset disabled={busy || pending !== null}>
          <legend>Intake milestone (optional)</legend>
          <p>Mark only an actual initial contact or appointment. A report does not close the statutory task or establish consent.</p>
          <label><input type="checkbox" checked={initialContact}
            onChange={e => setInitialContact(e.target.checked)} /> Actual initial family contact</label>
          <label><input type="checkbox" checked={initialAppointment}
            onChange={e => setInitialAppointment(e.target.checked)} /> Actual initial appointment</label>
          {initialAppointment && activities[activity][1] === 'live_phone' && <>
            <label htmlFor="intake-remote-reason">Family-driven reason for phone appointment</label>
            <textarea id="intake-remote-reason" maxLength={4000} value={remoteReason}
              onChange={e => setRemoteReason(e.target.value)} />
          </>}
        </fieldset>
      )}

      {allowsFollowup && (
        <fieldset disabled={busy || pending !== null}>
          <legend>{isAttempt
            ? 'Retry commitment (required)'
            : 'Follow-up commitment (optional)'}</legend>
          <label htmlFor="commitment">What have you agreed to do?</label>
          <textarea id="commitment" rows={3} maxLength={4000}
            required={isAttempt} value={commitment}
            onChange={e => setCommitment(e.target.value)} />
          <label htmlFor="commitment-due">Due date and time</label>
          <input id="commitment-due" type="datetime-local"
            required={isAttempt} value={due}
            onChange={e => setDue(e.target.value)} />
        </fieldset>
      )}

      {isAttempt && <p className="muted">
        Record the attempt, not a conversation. A retry task does not
        confirm service delivery. This activity requires separate
        billing-policy classification before any financial release.
      </p>}

      <p className="muted">Documentation does not establish billing eligibility
        or independently verify clinical evidence.</p>

      {pending ? (
        <button type="button" className="primary-button"
          disabled={busy} onClick={() => void send(pending, true)}>
          {busy ? 'Saving...' : 'Retry same submission'}
        </button>
      ) : (
        <button type="submit" className="primary-button" disabled={busy}>
          {correction ? 'Save linked narrative correction' : 'Save confirmed contact'}
        </button>
      )}
    </form>
  );
}
