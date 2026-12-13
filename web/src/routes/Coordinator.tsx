import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError } from '../auth';
import ContactForm from '../ContactForm';
import TaskCompletion, { canCompleteTask } from '../TaskCompletion';
import type { Session } from '../auth';
import { readCase, readStaffing } from '../coordinator';
import type { CaseSnapshot, StaffingService } from '../coordinator';
import { formatDeadline, humanize, taskLabel } from '../queue';
import {
  PageHeading, Panel, Notice, EmptyState,
  LoadingState, ErrorState
} from '../WorkspaceComponents';

export default function Coordinator() {
  const { caseId } = useParams();
  return caseId
    ? <CaseWorkspace key={caseId} caseId={caseId} />
    : <ErrorState message="No case was selected." />;
}

function CaseWorkspace({ caseId }: { caseId: string }) {
  const { session, onSessionExpired } = useOutletContext<{
    session: Session;
    onSessionExpired: () => void;
  }>();

  const [snapshot, setSnapshot] = useState<CaseSnapshot | null>(null);
  const [services, setServices] = useState<StaffingService[] | null>(null);
  const [serviceError, setServiceError] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [retry, setRetry] = useState(0);
  const [showContact, setShowContact] = useState(false);
  const [selectedTaskId, setSelectedTaskId] = useState<string | null>(null);
  const [writePending, setWritePending] = useState(false);
  const [savedMessage, setSavedMessage] = useState('');

  const refresh = () => setRetry(value => value + 1);

  useEffect(() => {
    const controller = new AbortController();
    const signal = controller.signal;

    setLoading(true);
    setSnapshot(null);
    setServices(null);
    setServiceError('');
    setError('');

    async function load() {
      try {
        const result = await readCase(caseId, signal);
        if (signal.aborted) return;

        setSnapshot(result);
        setLoading(false);

        if (result.scopes.includes('staffing')) {
          try {
            const staffing = await readStaffing(caseId, signal);
            if (!signal.aborted)
              setServices(staffing.decision.services);
          } catch (failure) {
            if (signal.aborted) return;
            if (failure instanceof ApiError && failure.status === 401) {
              onSessionExpired();
            } else {
              setServiceError('Staffing decisions could not be loaded.');
            }
          }
        }
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof ApiError && failure.status === 401) {
          onSessionExpired();
        } else {
          setError(failure instanceof ApiError && failure.status === 403
            ? 'You do not have access to this case.'
            : 'The case workspace could not be loaded.');
        }
      } finally {
        if (!signal.aborted) setLoading(false);
      }
    }

    void load();
    return () => controller.abort();
  }, [caseId, session.actorId, session.agencyId, retry, onSessionExpired]);

  const outstanding = snapshot?.history.tasks
    .filter(task => task.status !== 'closed') ?? [];

  const completed = snapshot?.history.tasks
    .filter(task => task.status === 'closed') ?? [];

  const next = outstanding[0];

  const events = [...(snapshot?.history.events ?? [])].reverse();

  const canDocument = snapshot?.status === 'open';

  const selectedTask = snapshot?.history.tasks.find(
    task => task.id === selectedTaskId);

  useEffect(() => {
    if (selectedTaskId && !loading) {
      document.getElementById('completion-workspace')?.focus();
    }
  }, [selectedTaskId, loading]);

  function openTask(taskId: string) {
    if (writePending || showContact) return;
    setSavedMessage('');
    setSelectedTaskId(taskId);
  }

  return (
    <>
      <p className="case-breadcrumb">
        <Link to="/queue">Work queue</Link> / Case workspace
      </p>

      <PageHeading
        eyebrow={snapshot?.caseId ?? 'CASE WORKSPACE'}
        title={snapshot?.childName ?? 'Coordinator workspace'}
        description={snapshot
          ? `Referral: ${snapshot.referralDate} | ${humanize(snapshot.status)}`
          : undefined}
        actions={<button className="secondary-button"
          disabled={loading || writePending} onClick={refresh}>Refresh</button>}
      />

      {loading ? <Panel><LoadingState /></Panel>
        : error ? <Panel><ErrorState message={error} retry={refresh} /></Panel>
        : snapshot && (
          <>
            {savedMessage && <div className="notice" role="status">
              {savedMessage}
            </div>}

            <section className="next-action panel">
              <p className="eyebrow">NEXT ACTION</p>
              <h2>{next ? taskLabel(next.kind) : 'No outstanding commitments'}</h2>
              {next && <>
                <p>{next.serviceId && `${next.serviceId} | `}
                  Due {formatDeadline(next.dueAt, snapshot.timeZone)}</p>
                <span className="muted">{humanize(next.deadlineBasis)}</span>
                {canDocument && canCompleteTask(next, snapshot.scopes) && (
                  <div className="action-row">
                    <button className="secondary-button"
                      disabled={writePending || showContact}
                      onClick={() => openTask(next.id)}>
                      Review next task
                    </button>
                  </div>
                )}
              </>}
              {!canDocument && <Notice>Case is not open for new contact documentation.</Notice>}
            </section>

            {canDocument && !showContact && !selectedTaskId && (
              <div className="action-row">
                <button className="primary-button"
                  onClick={() => setShowContact(true)}>
                  Document contact
                </button>
              </div>
            )}

            {canDocument && showContact && (
              <Panel title="Document contact">
                <button className="text-button"
                  disabled={writePending}
                  onClick={() => setShowContact(false)}>
                  Cancel documentation
                </button>
                <ContactForm
                  caseId={caseId}
                  csrf={session.csrfToken}
                  onPendingChange={setWritePending}
                  onSessionExpired={onSessionExpired}
                  onSaved={receipt => {
                    setSavedMessage(receipt.derivedTaskId
                      ? 'Contact saved. Follow-up task recorded.'
                      : 'Contact saved to case history.');
                    setShowContact(false);
                    refresh();
                  }}
                />
              </Panel>
            )}

            {selectedTaskId && (
              <div id="completion-workspace" tabIndex={-1}>
                <Panel title="Complete task">
                  {selectedTask && canDocument
                    && canCompleteTask(selectedTask, snapshot.scopes) ? (
                    <TaskCompletion
                      key={selectedTask.id}
                      caseId={caseId}
                      actorId={session.actorId}
                      csrf={session.csrfToken}
                      task={selectedTask}
                      events={snapshot.history.events}
                      timeZone={snapshot.timeZone}
                      onPendingChange={setWritePending}
                      onSessionExpired={onSessionExpired}
                      onSaved={operation => {
                        setSavedMessage(operation === 'close'
                          ? 'Task closed and confirmed by the service.'
                          : 'Completion evidence recorded. Confirm task closure.');
                        if (operation === 'close') setSelectedTaskId(null);
                        refresh();
                      }}
                    />
                  ) : (
                    <Notice>
                      This task is no longer available for completion.
                    </Notice>
                  )}
                  <button className="text-button"
                    disabled={writePending}
                    onClick={() => setSelectedTaskId(null)}>
                    Return to case overview
                  </button>
                </Panel>
              </div>
            )}

            <Panel title="Service status">
              {!snapshot.scopes.includes('staffing') ? (
                <Notice>Staffing information requires a separate case assignment.</Notice>
              ) : serviceError ? (
                <ErrorState message={serviceError} retry={refresh} />
              ) : services === null ? (
                <LoadingState message="Loading staffing decisions..." />
              ) : services.length === 0 ? (
                <EmptyState message="No service records available." />
              ) : (
                <div className="service-grid">
                  {services.map(service => (
                    <article className="service-card" key={service.serviceId}>
                      <h3>{humanize(service.discipline)}</h3>
                      <small className="muted">{service.serviceId}</small>
                      <p><strong>{humanize(service.effectiveStatus)}</strong></p>
                      <p>{service.firstVisitConfirmed
                        ? `First visit confirmed: ${service.firstVisitOn ?? 'Date unavailable'}`
                        : 'First visit not confirmed'}</p>
                      {(service.needsFirstVisitReview
                        || service.confirmationRequiresReview
                        || service.staffingHistory.requiresReview) &&
                        <Notice>Requires evidence review.</Notice>}
                      {service.staffingHistory.latest && <p>
                        Staffing: {humanize(service.staffingHistory.latest.state)}
                      </p>}
                    </article>
                  ))}
                </div>
              )}
            </Panel>

            <Panel title="Outstanding commitments">
              {!outstanding.length
                ? <EmptyState message="No outstanding tasks." />
                : outstanding.map(task => (
                  <article className="commitment-row" key={task.id}>
                    <strong>{taskLabel(task.kind)}</strong>
                    <p>{task.serviceId ?? 'Case-level task'} &middot; {
                      formatDeadline(task.dueAt, snapshot.timeZone)}</p>
                    <span className="muted">{humanize(task.status)}</span>
                    {canDocument && canCompleteTask(task, snapshot.scopes) ? (
                      <button className="secondary-button"
                        disabled={writePending || showContact}
                        onClick={() => openTask(task.id)}>
                        Review task
                      </button>
                    ) : task.status === 'open' && (
                      <small className="muted">
                        Additional authorization or evidence review required.
                      </small>
                    )}
                  </article>
                ))}
              <details>
                <summary>Completed commitments ({completed.length})</summary>
                {completed.map(task => (
                  <article className="commitment-row" key={task.id}>
                    <strong>{taskLabel(task.kind)}</strong>
                    <p>{task.serviceId ?? 'Case-level task'}</p>
                    <small>Closing evidence: {task.closingEvidenceEventId ?? 'Not available'}</small>
                  </article>
                ))}
              </details>
            </Panel>

            <Panel title="Plans and consents">
              <details>
                <summary>Plan records ({snapshot.scopes.includes('plans')
                  ? snapshot.history.plans.length : 'restricted'})</summary>
                {!snapshot.scopes.includes('plans')
                  ? <p>Separate plan assignment required.</p>
                  : snapshot.history.plans.map(plan => (
                    <p key={plan.id}>{plan.id} v{plan.version}
                      {' | Effective from '}{plan.effectiveFrom}
                      {' | Evidence '}{plan.documentBlobId}</p>
                  ))}
              </details>
              <details>
                <summary>Consent records ({snapshot.scopes.includes('consents')
                  ? snapshot.history.consents.length : 'restricted'})</summary>
                {!snapshot.scopes.includes('consents')
                  ? <p>Separate consent assignment required.</p>
                  : snapshot.history.consents.map(consent => (
                    <p key={consent.id}>{consent.purpose} | {consent.serviceId}
                      {' | '}{consent.revokedAt ? 'Revoked' : 'Revocation not recorded'}
                      {' | Evidence '}{consent.evidenceBlobId}</p>
                  ))}
              </details>
            </Panel>

            <Panel title="Case history">
              {!events.length
                ? <EmptyState message="No recorded events." />
                : events.map(event => (
                  <article className="history-event" key={event.id}>
                    <h3>{humanize(event.kind)}</h3>
                    <p className="muted">{formatDeadline(
                      event.businessEffectiveAt, snapshot.timeZone)}</p>
                    {event.confirmedFacts.map(fact => (
                      <p key={fact.id}>{fact.text}
                        <small className="fact-attribution">
                          Reported by: {fact.attributedTo}
                        </small>
                      </p>
                    ))}
                    <details>
                      <summary>Record details</summary>
                      <p>Event: {event.id}</p>
                      <p>Author: {event.authorId}</p>
                      <p>Channel: {humanize(event.channel)}</p>
                      <p>Known at: {formatDeadline(
                        event.systemKnownAt, snapshot.timeZone)}</p>
                      {event.sourceBlobId && <p>Evidence: {event.sourceBlobId}</p>}
                    </details>
                  </article>
                ))}
            </Panel>
          </>
        )}
    </>
  );
}
