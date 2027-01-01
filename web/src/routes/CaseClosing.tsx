import { useEffect, useRef, useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { ClosingFacts } from '../ClosingFacts';
import { workspacePath } from '../coordinator';
import { casePath, formatDeadline, humanize, taskLabel } from '../queue';
import {
  PageHeading, Panel, Notice, LoadingState, ErrorState
} from '../WorkspaceComponents';

type Operation = 'plan_transition' | 'record_cpse_notification' | 'close_ei';

interface ClosingEvidence {
  evidenceId: string;
  occurredAt: string;
  registeredAt: string;
  reviewerId: string;
  finding: string | null;
}

interface ClosingStep {
  operation: Operation;
  recordedAt: string | null;
  blockers: string[];
  evidence: ClosingEvidence[];
}

interface ClosingSnapshot {
  caseId: string;
  childName: string | null;
  status: string;
  timeZone: string;
  knownAt: string;
  optOutVerified: boolean;
  plan: {
    recordedAt: string | null;
    notificationDeadline: string | null;
    eligibilityStart: string | null;
    lateReferral: boolean | null;
  };
  openTasks: { id: string; kind: string; ownerId: string; dueAt: string }[];
  readinessHolds: string[];
  steps: ClosingStep[];
}

const paths: Record<Operation, string> = {
  plan_transition: 'plan',
  record_cpse_notification: 'notification',
  close_ei: 'closure'
};

const blockers: Record<string, string> = {
  case_not_open: 'The case is not open.',
  assigned_coordinator_required: 'Only the coordinator assigned to this case can do this.',
  birth_date_required: 'The child\'s birth date is not recorded.',
  transition_policy_review_required:
    'The transition policy does not give one clear schedule for this child. An administrator must review it.',
  transition_plan_required: 'Record the transition plan first.',
  written_opt_out: 'The family opted out in writing, so the district must not be notified.',
  written_objection: 'The family objected in writing, so the district must not be notified.',
  transition_notice_required: 'Record the notice given to the parent first, on the Transition to preschool page.',
  objection_period_running: 'The family has 30 full days after the notice to object in writing. The Transition to preschool page shows when that ends.',
  opt_out_evidence_pending:
    'A written opt-out was received but not yet verified. A supervisor must review it first.',
  notification_evidence_required: 'A supervisor has not yet verified proof of the notification.',
  notification_required: 'Record the district notification first.',
  notification_review_required:
    'The notification record was corrected after it was used. A supervisor must review it.',
  open_tasks: 'Tasks are still open on this case. They are listed below.',
  readiness_holds: 'The transition record is incomplete. The missing items are listed below.',
  closure_evidence_required: 'A supervisor has not yet verified the approval to close.',
  closing_reason_required: 'Record the closing reason below.',
  closure_form_signature_required: 'The family withdrew, so record the signed closure form below.',
  official_exit_required: 'Record the official exit from the state record below.'
};

const titles: Record<Operation, string> = {
  plan_transition: '1. Transition plan',
  record_cpse_notification: '2. School district (CPSE) notification',
  close_ei: '3. Close the case'
};

export default function CaseClosing() {
  const { caseId } = useParams();
  return caseId
    ? <ClosingWorkspace key={caseId} caseId={caseId} />
    : <ErrorState message="No case was selected." />;
}

function ClosingWorkspace({ caseId }: { caseId: string }) {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session;
    onSessionExpired: () => void;
  }>();
  const [snapshot, setSnapshot] = useState<ClosingSnapshot | null>(null);
  const [error, setError] = useState('');
  const [submitError, setSubmitError] = useState('');
  const [reload, setReload] = useState(0);
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);

  const refresh = () => { setSubmitError(''); setReload(value => value + 1); };

  useEffect(() => {
    const controller = new AbortController();
    setSnapshot(null);
    setError('');

    browserRequest<ClosingSnapshot>(`${workspacePath(caseId)}/closing`,
      { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setSnapshot(value); })
      .catch(failure => {
        if (controller.signal.aborted) return;
        if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
        else setError(failure instanceof ApiError && failure.status === 403
          ? 'Closing this case requires a current transition assignment on it.'
          : 'The closing steps could not be loaded.');
      });

    return () => controller.abort();
  }, [caseId, session.actorId, session.agencyId, reload, onSessionExpired]);

  // A submission is retained by the recovery panel, which also shows its
  // outcome and reloads this page once it is acknowledged.
  async function submit(operation: Operation, evidenceId?: string) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setSubmitError('');

    try {
      await browserRequest(`${workspacePath(caseId)}/closing/${paths[operation]}`, {
        method: 'POST', csrf: session.csrfToken,
        write: { key: crypto.randomUUID(), version: '0' },
        body: evidenceId ? { evidenceId } : {}
      });
      setReload(value => value + 1);
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired();
      else setSubmitError(failure instanceof ApiError
          && [400, 403, 409, 428].includes(failure.status)
        ? 'This step was not accepted. Refresh to see what is still needed.'
        : 'The outcome is uncertain. Check the recovery status before trying again.');
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  const step = (operation: Operation) =>
    snapshot!.steps.find(item => item.operation === operation)!;

  return (
    <>
      <p className="case-breadcrumb">
        <Link to="/queue">Work queue</Link> /{' '}
        <Link to={casePath(caseId)}>Case workspace</Link> / Close case
      </p>

      <PageHeading
        eyebrow={caseId}
        title={snapshot?.childName ? `Close case: ${snapshot.childName}` : 'Close case'}
        description={snapshot ? `Status: ${humanize(snapshot.status)}` : undefined}
        actions={<button className="secondary-button" disabled={busy}
          onClick={refresh}>Refresh</button>}
      />

      {error ? <Panel><ErrorState message={error} retry={refresh} /></Panel>
        : !snapshot ? <Panel><LoadingState message="Loading closing steps..." /></Panel>
        : <>
          {submitError && <div className="error-message" role="alert">{submitError}</div>}
          {snapshot.status === 'closed' && <Notice>
            This case is closed. Its records remain available in the case workspace.
          </Notice>}

          <StepPanel step={step('plan_transition')} timeZone={snapshot.timeZone}>
            {snapshot.plan.notificationDeadline && <p>
              District notification deadline: {snapshot.plan.notificationDeadline}.
              {' '}Earliest preschool eligibility: {snapshot.plan.eligibilityStart}.
              {snapshot.plan.lateReferral && ' This was a late referral.'}
            </p>}
            <ConfirmStep key={`plan-${reload}`} step={step('plan_transition')} busy={busy}
              timeZone={snapshot.timeZone}
              label="I reviewed these dates with the case record."
              action="Record transition plan"
              onSubmit={() => void submit('plan_transition')} />
          </StepPanel>

          <StepPanel step={step('record_cpse_notification')} timeZone={snapshot.timeZone}
            skipped={snapshot.optOutVerified
              ? 'Not needed. The family opted out in writing.' : undefined}>
            <ConfirmStep key={`notification-${reload}`} step={step('record_cpse_notification')}
              busy={busy} timeZone={snapshot.timeZone}
              label="This is the notification sent to the district for this child."
              action="Record notification"
              onSubmit={id => void submit('record_cpse_notification', id)} />
          </StepPanel>

          <StepPanel step={step('close_ei')} timeZone={snapshot.timeZone}>
            {snapshot.status !== 'closed' && snapshot.openTasks.length > 0 && <>
              <h3>Open tasks ({snapshot.openTasks.length})</h3>
              <ul>{snapshot.openTasks.map(task => <li key={task.id}>
                {taskLabel(task.kind)}, due {formatDeadline(task.dueAt, snapshot.timeZone)}
                {' '}({task.ownerId === session.actorId ? 'yours' : `owner ${task.ownerId}`})
              </li>)}</ul>
            </>}
            {snapshot.status !== 'closed' && snapshot.readinessHolds.length > 0 && <>
              <h3>Missing from the transition record</h3>
              <ul>{snapshot.readinessHolds.map(hold =>
                <li key={hold}>{humanize(hold.replace(/_hold$/, ''))}</li>)}</ul>
            </>}
            <ClosingFacts caseId={caseId} session={session} onSessionExpired={onSessionExpired}
              onSaved={() => setReload(value => value + 1)} />
            <ConfirmStep key={`closure-${reload}`} step={step('close_ei')} busy={busy}
              timeZone={snapshot.timeZone}
              label="I understand that closing cannot be undone here, and that no new work can be recorded on a closed case."
              action="Close case"
              onSubmit={id => void submit('close_ei', id)} />
          </StepPanel>
        </>}
    </>
  );
}

function StepPanel({ step, timeZone, skipped, children }: {
  step: ClosingStep; timeZone: string; skipped?: string; children: ReactNode;
}) {
  const state = step.recordedAt ? 'recorded' : skipped ? 'skipped'
    : step.blockers.length ? 'blocked' : 'ready';

  return <section className="panel" data-closing-step={step.operation} data-state={state}>
    <h2>{titles[step.operation]}</h2>
    {step.recordedAt
      ? <p>Done: {formatDeadline(step.recordedAt, timeZone)}</p>
      : skipped ? <p>{skipped}</p>
      : step.blockers.length > 0 && <div className="notice">
          <strong>Not available yet</strong>
          <ul>{step.blockers.map(code =>
            <li key={code}>{blockers[code] ?? humanize(code)}</li>)}</ul>
        </div>}
    {!skipped && children}
  </section>;
}

function ConfirmStep({ step, busy, timeZone, label, action, onSubmit }: {
  step: ClosingStep; busy: boolean; timeZone: string; label: string; action: string;
  onSubmit: (evidenceId?: string) => void;
}) {
  const needsEvidence = step.operation !== 'plan_transition';
  const [evidenceId, setEvidenceId] = useState(
    step.evidence.length === 1 ? step.evidence[0].evidenceId : '');
  const [confirmed, setConfirmed] = useState(false);

  if (step.recordedAt || step.blockers.length > 0) return null;

  const selected = step.evidence.find(item => item.evidenceId === evidenceId);

  function submit(event: FormEvent) {
    event.preventDefault();
    if (confirmed && (!needsEvidence || selected)) onSubmit(selected?.evidenceId);
  }

  return <form className="operational-form" onSubmit={submit}>
    <fieldset disabled={busy}>
      <legend>{action}</legend>
      {needsEvidence && <>
        <label htmlFor={`evidence-${step.operation}`}>Verified evidence</label>
        <select id={`evidence-${step.operation}`} required value={evidenceId}
          onChange={event => { setEvidenceId(event.target.value); setConfirmed(false); }}>
          <option value="">Select verified evidence</option>
          {step.evidence.map(item => <option key={item.evidenceId} value={item.evidenceId}>
            {formatDeadline(item.occurredAt, timeZone)}, verified by {item.reviewerId}
          </option>)}
        </select>
        {selected && <p>{selected.finding}</p>}
      </>}
      <label className="confirm-line">
        <input type="checkbox" required checked={confirmed}
          onChange={event => setConfirmed(event.target.checked)} /> {label}
      </label>
      <button type="submit" className="primary-button"
        disabled={!confirmed || (needsEvidence && !selected)}>
        {busy ? 'Saving...' : action}
      </button>
    </fieldset>
  </form>;
}
