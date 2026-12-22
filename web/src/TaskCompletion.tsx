import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, browserRequest, recoveryAcknowledged } from './auth';
import { workspacePath } from './coordinator';
import type { CaseTask, CaseEvent, IntakeCompletionItem } from './coordinator';
import { formatDeadline, humanize, taskLabel } from './queue';
import { Notice } from './WorkspaceComponents';

interface PendingWrite {
  key: string;
  version: string;
  operation: 'completion-evidence' | 'close';
  body: {
    text?: string;
    businessEffectiveAt?: string;
    evidenceEventId?: string;
  };
}

interface Props {
  caseId: string;
  actorId: string;
  csrf: string;
  task: CaseTask;
  events: CaseEvent[];
  timeZone: string;
  intakeCompletion?: IntakeCompletionItem[] | null;
  onPendingChange: (pending: boolean) => void;
  onSessionExpired: () => void;
  onSaved: (operation: PendingWrite['operation']) => void;
}

const milestoneKinds = ['initial_contact', 'initial_appointment', 'mde_packet', 'referral_day_45'];

export function canCompleteTask(
  task: CaseTask, scopes: string[], intakeCompletion?: IntakeCompletionItem[] | null
): boolean {
  if (task.status !== 'open' || task.version !== 1) return false;

  if (milestoneKinds.includes(task.kind)) {
    return scopes.includes('intake') && Boolean(intakeCompletion?.some(item =>
      item.taskId === task.id && item.status === 'ready' && item.readyEventIds.length > 0));
  }
  return task.kind === 'coordinator_followup'
    || (task.kind === 'confirm_first_visit' && scopes.includes('staffing'))
    || (task.kind === 'obtain_signed_health_evidence'
      && scopes.includes('evaluation'));
}

export default function TaskCompletion({
  caseId, actorId, csrf, task, events, timeZone, intakeCompletion,
  onPendingChange, onSessionExpired, onSaved
}: Props) {
  const [text, setText] = useState('');
  const [effective, setEffective] = useState('');
  const [evidenceId, setEvidenceId] = useState('');
  const [pending, setPending] = useState<PendingWrite | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const sending = useRef(false);
  const followup = task.kind === 'coordinator_followup';
  const intake = milestoneKinds.includes(task.kind);
  const intakeReady = intakeCompletion?.find(item =>
    item.taskId === task.id && item.status === 'ready')?.readyEventIds ?? [];
  const deviceZone = Intl.DateTimeFormat().resolvedOptions().timeZone;

  const candidates = events.filter(event => {
    if (intake) return intakeReady.includes(event.id);
    if (followup) {
      return event.kind === 'coordinator_followup_completed'
        && event.authorId === actorId
        && event.confirmedFacts.some(fact =>
          fact.id === task.id
          && [actorId, 'osc'].includes(fact.attributedTo));
    }

    return Boolean(event.sourceBlobId)
      && (task.kind === 'confirm_first_visit'
        ? event.kind === 'first_visit'
        : task.kind === 'obtain_signed_health_evidence'
          && event.kind === 'signed_health_evidence_received');
  });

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

  async function send(request: PendingWrite, retry: boolean) {
    if (sending.current) return;

    sending.current = true;
    setBusy(true);
    setError('');
    setPending(request);
    onPendingChange(true);

    try {
      const receipt = await browserRequest<{
        event?: { id: string };
        taskId?: string;
        status?: string;
        evidenceEventId?: string;
      }>(
        `${workspacePath(caseId)}/tasks/${encodeURIComponent(task.id)}/${request.operation}`,
        {
          method: 'POST', csrf,
          write: { key: request.key, version: request.version },
          body: request.body
        });

      const confirmed = request.operation === 'completion-evidence'
        ? Boolean(receipt?.event?.id)
        : receipt?.taskId === task.id
          && receipt.status === 'closed'
          && receipt.evidenceEventId === request.body.evidenceEventId;

      if (!confirmed) throw new Error('Incomplete receipt');

      setPending(null);
      onPendingChange(false);
      onSaved(request.operation);
    } catch (failure) {
      if (!retry && failure instanceof ApiError
          && [400, 401, 403, 409, 415, 428, 429].includes(failure.status)) {
        setPending(null);
        onPendingChange(false);

        if (failure.status === 401) {
          onSessionExpired();
        } else {
          setError(failure.status === 409
            ? 'The task or evidence did not meet the current requirements. Refresh and review the records.'
            : failure.status === 403
              ? 'The required assignment or evidence authorization is missing.'
              : 'The request was rejected. Review your entries.');
        }
      } else {
        setError('The outcome is uncertain. Retry the same request before submitting another operation.');
      }
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  function recordEvidence(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();

    if (pending || sending.current || !text.trim() || !effective) return;

    const recordedAt = new Date(effective);

    if (!Number.isFinite(recordedAt.getTime())
        || recordedAt.getTime() > Date.now()) {
      setError('Enter a valid activity date and time.');
      return;
    }

    void send({
      key: crypto.randomUUID(),
      version: 'new',
      operation: 'completion-evidence',
      body: {
        text: text.trim(),
        businessEffectiveAt: recordedAt.toISOString()
      }
    }, false);
  }

  function closeTask(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();

    if (pending || sending.current
        || !candidates.some(item => item.id === evidenceId)) return;

    void send({
      key: crypto.randomUUID(),
      version: String(task.version),
      operation: 'close',
      body: { evidenceEventId: evidenceId }
    }, false);
  }

  return (
    <div className="task-completion">
      <h3>{taskLabel(task.kind)}</h3>
      <p className="muted">
        Due {formatDeadline(task.dueAt, timeZone)}
      </p>

      {error && <div className="error-message" role="alert">{error}</div>}

      {followup && !pending && candidates.length === 0 && (
        <form className="operational-form" onSubmit={recordEvidence}>
          <fieldset disabled={busy}>
            <legend>1. Record completion evidence</legend>
            <label htmlFor="completion-text">Confirmed outcome</label>
            <textarea id="completion-text" required rows={3}
              maxLength={4000} value={text}
              onChange={e => setText(e.target.value)} />
            <label htmlFor="completion-time">Activity date and time</label>
            <input id="completion-time" type="datetime-local"
              required value={effective}
              onChange={e => setEffective(e.target.value)} />
            <p className="muted">Device time zone: {deviceZone}</p>
            <button type="submit" className="primary-button">
              Save completion evidence
            </button>
          </fieldset>
        </form>
      )}

      {!followup && <Notice>
        This specialized task requires independently verified evidence.
        Recording a contact or selecting an event does not verify it.
        The service will independently check the evidence and assignment.
      </Notice>}

      {!pending && candidates.length > 0 && (
        <form className="operational-form" onSubmit={closeTask}>
          <fieldset disabled={busy}>
            <legend>Confirm task closure</legend>
            <label htmlFor="closing-evidence">Completion evidence</label>
            <select id="closing-evidence" required value={evidenceId}
              onChange={e => setEvidenceId(e.target.value)}>
              <option value="">Select recorded evidence</option>
              {candidates.map(item => <option key={item.id} value={item.id}>
                {humanize(item.kind)} - {
                  formatDeadline(item.businessEffectiveAt, timeZone)} - {item.id}
              </option>)}
            </select>
            {candidates.find(item => item.id === evidenceId)
              ?.confirmedFacts.map(fact => <p key={fact.id}>{fact.text}</p>)}
            <button type="submit" className="primary-button">
              Close task with selected evidence
            </button>
          </fieldset>
        </form>
      )}

      {!followup && candidates.length === 0 && (
        <p className="muted">No candidate evidence is available in the case history.</p>
      )}

      {pending && <button type="button" className="primary-button"
        disabled={busy} onClick={() => void send(pending, true)}>
        {busy ? 'Saving...' : 'Retry same request'}
      </button>}
    </div>
  );
}
