import { useEffect, useState } from 'react';
import { flushSync } from 'react-dom';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError } from '../auth';
import { CallFactsPanel } from '../CallFactsPanel';
import ContactForm from '../ContactForm';
import ReferralExceptionForm from '../ReferralExceptionForm';
import { PaponeReview } from '../Papone';
import StaffingReportForm from '../StaffingReportForm';
import StaffingDeliveryForm from '../StaffingDeliveryForm';
import StaffingTimingForm from '../StaffingTimingForm';
import StaffingOutreachForm from '../StaffingOutreachForm';
import MonthlyMonitoringForm from '../MonthlyMonitoringForm';
import TaskCompletion, { canCompleteTask } from '../TaskCompletion';
import type { Session } from '../auth';
import HealthFollowup from '../HealthFollowup';
import FirstVisitTask from '../FirstVisitTask';
import { readCase, readStaffing } from '../coordinator';
import { consentPurpose } from '../consent';
import { assignmentStatus, planAddressText } from '../family';
import type { CaseEvent, CaseSnapshot, CaseTask, StaffingService, MonthlyMonitoring } from '../coordinator';
import { deadlineLabel, formatDeadline, humanize, taskLabel } from '../queue';
import {
  PageHeading, Panel, Notice, EmptyState,
  LoadingState, ErrorState
} from '../WorkspaceComponents';

// Acknowledging a saved report remounts the workspace; keep the same rows open.
const openServicesByCase = new Map<string, string[]>();

// Recording completion evidence is only the first of two steps. Return to the
// same task after the remount so that it can be closed.
const continueTaskByCase = new Map<string, string>();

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
  const [monitoring,setMonitoring]=useState<MonthlyMonitoring | null>(null);
  const [serviceError, setServiceError] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [retry, setRetry] = useState(0);
  const [showContact, setShowContact] = useState(false);
  const [correction, setCorrection] = useState<CaseEvent | undefined>();
  const [selectedTaskId, setSelectedTaskId] = useState<string | null>(
    () => continueTaskByCase.get(caseId) ?? null);
  const [writePending, setWritePending] = useState(false);
  const [savedMessage, setSavedMessage] = useState('');
  const [openServices, setOpenServices] = useState(
    () => openServicesByCase.get(caseId) ?? []);
  const [openRecords, setOpenRecords] = useState<string[]>([]);

  useEffect(() => {
    openServicesByCase.set(caseId, openServices);
  }, [caseId, openServices]);

  useEffect(() => { continueTaskByCase.delete(caseId); }, [caseId]);

  const refresh = () => setRetry(value => value + 1);

  useEffect(() => {
    const controller = new AbortController();
    const signal = controller.signal;

    setLoading(true);
    setSnapshot(null);
    setServices(null);
    setMonitoring(null);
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
            if (!signal.aborted) {
              setServices(staffing.decision.services);
              setMonitoring(staffing.decision.monitoring);
            }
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

  const taskTitle = (task: CaseTask) =>
    snapshot?.commitments?.[task.id] ?? taskLabel(task.kind);

  const healthTask = outstanding.find(
    task => task.kind === 'obtain_signed_health_evidence');

  const events = [...(snapshot?.history.events ?? [])].reverse();

  const recentContacts = events.filter(event =>
    ['service_coordination', 'staffing_call',
      'voicemail', 'contact_attempt'].includes(event.kind)
  ).slice(0, 6);

  function openSource(eventId: string) {
    // Render the expanded record first so the whole of it scrolls into view.
    flushSync(() => setOpenRecords(ids =>
      ids.includes(eventId) ? ids : [...ids, eventId]));
    reveal(`source-${eventId}`);
  }

  function sourceLink(eventId: string, label: string) {
    return <a href={`#source-${encodeURIComponent(eventId)}`}
      onClick={event => { event.preventDefault(); openSource(eventId); }}>
      {label}
    </a>;
  }

  function serviceLink(serviceId: string) {
    return services?.some(service => service.serviceId === serviceId)
      ? <a href={`#service-${encodeURIComponent(serviceId)}`}
          onClick={event => {
            event.preventDefault();
            reveal(`service-${serviceId}`);
          }}>{serviceId}</a>
      : serviceId;
  }

  function hasSource(eventId: string | null | undefined) {
    return Boolean(eventId &&
      events.some(event => event.id === eventId));
  }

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
        actions={<div className="action-row">
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/documents`}>Documents</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/family`}>Child and family</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/plan`}>Family plan</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/changes`}>Plan changes</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/follow-up`}>Reviews and follow-up</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/service-visits`}>Service starts and visits</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/consents`}>Consent</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/packet`}>Evaluation packet</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/visits`}>Evaluation visits</Link>
          <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId ?? '')}/submission`}>Report submission</Link>
          <button className="secondary-button"
            disabled={loading || writePending} onClick={refresh}>Refresh</button>
        </div>}
      />

      {loading ? <Panel><LoadingState /></Panel>
        : error ? <Panel><ErrorState message={error} retry={refresh} /></Panel>
        : snapshot && (
          <>
            {savedMessage && <div className="notice" role="status">
              {savedMessage}
            </div>}

            {snapshot.assignmentCheck && <div className="notice" data-assignment-check={snapshot.assignmentCheck}>
              Assignment check: {assignmentStatus[snapshot.assignmentCheck]}{' '}
              <Link to={`/cases/${encodeURIComponent(snapshot.caseId)}/family`}>Check this assignment</Link>
            </div>}

            {snapshot.planAddress === 'different' && <div className="notice" data-plan-address="different">
              {planAddressText.different}{' '}
              <Link to={`/cases/${encodeURIComponent(snapshot.caseId)}/family`}>See both addresses</Link>
            </div>}

            {snapshot.referralRouting && (
              <section className="panel" aria-label="Referral routing" data-referral-routing={snapshot.referralRouting.status}>
                <h2>Referral routing</h2>
                <p>{{
                  ordinary_referral: 'Ordinary referral under the original transition policy.',
                  late_referral_review_required: 'Late referral — review transition routing with the family and authorized team.',
                  late_eligibility_review_required: 'Referral 45 to 90 days before age three — review late eligibility and transition timing with the authorized team.',
                  age_boundary_review_required: 'Age boundary — prompt independent eligibility and transition review.',
                  identity_review_required: 'Independent identity review required before routing.',
                  policy_review_required: 'Original transition policy requires review before routing.'
                }[snapshot.referralRouting.status]}</p>
                <p>Original referral: {snapshot.referralRouting.originalReferralDate}
                  {snapshot.referralRouting.lateReferralCutoff && ` | Policy cutoff: ${snapshot.referralRouting.lateReferralCutoff}`}</p>
                {snapshot.referralRouting.policyId && <p className="muted">
                  Policy {snapshot.referralRouting.policyId}, version {snapshot.referralRouting.policyVersion}
                  {' | '}{snapshot.referralRouting.sourceDocumentId}: {snapshot.referralRouting.sourceSection}
                </p>}
                <p>Continue existing assigned work. This route does not authorize notification,
                  consent, a service-start exception, or a deadline change.</p>
              </section>
            )}

            {snapshot.evaluationDelay && (
              <section className="panel" role="status"
                data-evaluation-delay="true">
                <h2>Evaluation delay</h2>
                <p>{snapshot.evaluationDelay.reason ===
                    'missing_signed_health_evidence'
                  ? 'Required health evidence is not verified.'
                  : 'Health evidence requires further review.'}</p>
                <p>Original referral: {snapshot.referralDate}</p>
                <p>{snapshot.evaluationDelay.packetDueDate
                  ? `Packet deadline: ${snapshot.evaluationDelay.packetDueDate}`
                  : 'Applicable deadline policy requires review.'}</p>
                <p>Evaluation staff resolve the evidence deficiency.
                  Monitor the deadline and coordinate follow-up.
                  This warning does not authorize clinical verification.</p>
                {healthTask
                  ? <p>Follow-up assigned to {healthTask.ownerId}, due {
                      formatDeadline(healthTask.dueAt, snapshot.timeZone)}. It can
                      close after a supervisor verifies the signed document.</p>
                  : snapshot.evaluationDelay.followupAssignable && <HealthFollowup
                      caseId={caseId} csrf={session.csrfToken}
                      blocked={!canDocument || writePending || showContact || selectedTaskId !== null}
                      onSessionExpired={onSessionExpired} onSaved={refresh} />}
              </section>
            )}

            {snapshot.scopes.includes('intake') && snapshot.history.tasks.some(task=>task.kind==='referral_day_45') &&
              <ReferralExceptionForm caseId={caseId} events={snapshot.history.events} session={session}
                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}
                onPendingChange={setWritePending} onSessionExpired={onSessionExpired}
                onSaved={message=>{setSavedMessage(message);refresh();}}/>}

            {snapshot.intakeActivity && (
              <section className="panel" aria-label="Intake progress">
                <h2>Intake progress</h2>
                <p>Original referral: {snapshot.referralDate}. Reported milestones do not close statutory tasks or establish consent.</p>
                <p>Unanswered attempts or voicemail: {snapshot.intakeActivity.filter(a => a.kind === 'attempt').length}</p>
                {['initial_contact', 'initial_appointment', 'mde_packet', 'referral_day_45'].map(kind => {
                  const reports = snapshot.intakeActivity?.filter(a => a.kind === `reported_${kind}`) ?? [];
                  const task = snapshot.history.tasks.find(t => t.kind === kind);
                  const completion = snapshot.intakeCompletion?.find(item => item.taskId === task?.id);
                  const statuses = {
                    not_reported: 'Awaiting reported milestone',
                    review_required: 'Independent review required',
                    ready: 'Reviewed evidence available for explicit closure',
                    shared_evidence_hold: 'Report already consumed for an incompatible completion',
                    closed_historical: 'Historically closed against the retained report',
                    reconciliation_required: 'Historically closed; independent reconciliation required',
                    reconciled_historical: 'Historical closure retained; corrected report independently reconciled',
                    reconciliation_rejected: 'Historical closure retained; corrected evidence rejected — supervisor follow-up required'
                  };
                  return <div key={kind} className="commitment-row">
                    <strong>{taskLabel(kind)}</strong>
                    <p>{reports.length ? reports.map(r => `Reported ${r.occurredOn} (${humanize(r.channel)})`).join('; ') : 'No current milestone report'}
                      {task && ` | Original due ${formatDeadline(task.dueAt, snapshot.timeZone)}`}</p>
                    {completion && <p>{statuses[completion.status]}</p>}
                    {task && canDocument && canCompleteTask(task, snapshot.scopes, snapshot.intakeCompletion) &&
                      <button className="secondary-button" disabled={writePending || showContact}
                        onClick={() => openTask(task.id)}>Review completion</button>}
                  </div>;
                })}
              </section>
            )}

            <section className="next-action panel">
              <div className="next-action-facts">
                <p className="eyebrow">NEXT ACTION</p>
                <h2>{next ? taskTitle(next) : 'No outstanding commitments'}</h2>
                {next && <>
                  <p>{next.serviceId && <>{serviceLink(next.serviceId)}{' | '}</>}
                    Due {formatDeadline(next.dueAt, snapshot.timeZone)}</p>
                  <p>Owner: {next.ownerId}</p>
                  <span className="muted">{deadlineLabel(next.deadlineBasis)}</span>
                </>}
              </div>
              {canDocument && (
                <div className="action-row">
                  {next && canCompleteTask(next, snapshot.scopes, snapshot.intakeCompletion) && (
                    <button className="secondary-button"
                      disabled={writePending || showContact}
                      onClick={() => openTask(next.id)}>
                      Review next task
                    </button>
                  )}
                  {!showContact && !selectedTaskId && (
                    <button className="primary-button"
                      onClick={() => { setCorrection(undefined); setShowContact(true); }}>
                      Document contact
                    </button>
                  )}
                </div>
              )}
              {!canDocument && <Notice>Case is not open for new contact documentation.</Notice>}
            </section>

            {snapshot.facts && <CallFactsPanel facts={snapshot.facts} timeZone={snapshot.timeZone} />}

            {canDocument && showContact && (
              <Panel title={correction ? "Correct PAPONE note" : "Document contact"}>
                <button className="text-button"
                  disabled={writePending}
                  onClick={() => { setCorrection(undefined); setShowContact(false); }}>
                  Cancel documentation
                </button>
                <ContactForm key={correction?.id ?? "new"}
                  caseId={caseId}
                  events={snapshot.history.events}
                  intakeAllowed={snapshot.scopes.includes('intake')}
                  correction={correction}
                  csrf={session.csrfToken}
                  onPendingChange={setWritePending}
                  onSessionExpired={onSessionExpired}
                  onSaved={receipt => {
                    setSavedMessage(correction ? 'Linked correction saved.' : receipt.derivedTaskId
                      ? 'Contact saved. Follow-up task recorded.'
                      : 'Contact saved to case history.');
                    setCorrection(undefined);
                    setShowContact(false);
                    refresh();
                  }}
                />
              </Panel>
            )}

            {selectedTaskId && (
              <div id="completion-workspace" tabIndex={-1}
                data-testid={`completion-${selectedTaskId}`}>
                <Panel title="Complete task">
                  {selectedTask && canDocument
                    && canCompleteTask(selectedTask, snapshot.scopes, snapshot.intakeCompletion) ? (
                    <TaskCompletion
                      key={selectedTask.id}
                      caseId={caseId}
                      actorId={session.actorId}
                      csrf={session.csrfToken}
                      task={selectedTask}
                      title={taskTitle(selectedTask)}
                      intakeCompletion={snapshot.intakeCompletion}
                      events={snapshot.history.events}
                      timeZone={snapshot.timeZone}
                      onPendingChange={setWritePending}
                      onSessionExpired={onSessionExpired}
                      onSaved={operation => {
                        setSavedMessage(operation === 'close'
                          ? 'Task closed and confirmed by the service.'
                          : 'Completion evidence recorded. Confirm task closure.');
                        if (operation === 'close') setSelectedTaskId(null);
                        else continueTaskByCase.set(caseId, selectedTask.id);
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

            {monitoring && services && <Panel title="Monthly conversation">
              <MonthlyMonitoringForm
                caseId={caseId}
                services={services}
                monitoring={monitoring}
                session={session}
                onSessionExpired={onSessionExpired}
                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}
              />
            </Panel>}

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
                <div className="queue-table-wrap">
                  <table className="queue-table data-table" aria-label="Services">
                    <thead>
                      <tr>
                        <th scope="col">Service</th>
                        <th scope="col">Status</th>
                        <th scope="col">Schedule</th>
                        <th scope="col">Authorization</th>
                        <th scope="col">First visit</th>
                        <th scope="col">Needs attention</th>
                        <th scope="col">Action</th>
                      </tr>
                    </thead>
                    {services.map(service => {
                      const open = openServices.includes(service.serviceId);
                      const attention = serviceAttention(service);
                      const { planning } = service;
                      const latest = service.staffingHistory.latest;

                      return <tbody className="service-card" key={service.serviceId}
                        id={`service-${service.serviceId}`} tabIndex={-1}>
                        <tr>
                          <td data-label="Service">
                            <strong>{humanize(service.discipline)}</strong>
                            <small>{service.serviceId}</small>
                          </td>
                          <td data-label="Status">
                            {humanize(service.effectiveStatus)}
                            {latest && <small>
                              Reported staffing: {humanize(latest.state)}
                            </small>}
                          </td>
                          <td data-label="Schedule">
                            {service.frequency}, {service.durationMinutes} minutes
                            <small>
                              {humanize(service.location)}, mode: {humanize(service.mode)}
                            </small>
                            {!planning.originalScheduleStillBound && <small>
                              Recorded schedule, not current authority
                            </small>}
                          </td>
                          <td data-label="Authorization">
                            {planning.authorizationId
                              ? <>
                                  {planning.authorizationId} v{planning.authorizationVersion}
                                  <small>
                                    {planning.authorizationStartOn}
                                    {' through '}{planning.authorizationEndOn}
                                  </small>
                                </>
                              : 'Not recorded'}
                          </td>
                          <td data-label="First visit">
                            {service.firstVisitConfirmed
                              ? `Confirmed: ${service.firstVisitOn ?? 'Date unavailable'}`
                              : 'Not confirmed'}
                            {hasSource(service.firstVisitEvidenceEventId) && <small>
                              {sourceLink(service.firstVisitEvidenceEventId!,
                                'Review first-visit evidence')}
                            </small>}
                            {canDocument && <FirstVisitTask caseId={caseId} service={service}
                              tasks={snapshot.history.tasks} timeZone={snapshot.timeZone} session={session}
                              blocked={writePending || showContact || selectedTaskId !== null}
                              onSessionExpired={onSessionExpired} onSaved={() => {
                                setSavedMessage('First-visit task opened.');
                                refresh();
                              }} />}
                          </td>
                          <td data-label="Needs attention">
                            {attention.length === 0
                              ? <span className="muted">None recorded</span>
                              : attention.map(item => <span
                                  className="attention-item" key={item}>{item}</span>)}
                          </td>
                          <td data-label="Action">
                            <button type="button" className="link-button"
                              aria-expanded={open}
                              aria-label={`${open ? 'Hide' : 'Open'} staffing work for ${service.serviceId}`}
                              onClick={() => setOpenServices(ids => toggle(ids, service.serviceId))}>
                              {open ? 'Hide staffing work' : 'Open staffing work'}
                            </button>
                          </td>
                        </tr>
                        {/* Hidden, not removed: an entry in progress survives collapsing. */}
                        <tr hidden={!open}>
                          <td className="expanded-cell" colSpan={7}>
                            <div className="service-detail">
                              <StaffingAuthority
                                service={service}
                                timeZone={snapshot.timeZone}
                              />

                              <StaffingReportForm caseId={caseId} service={service}
                                session={session} timeZone={snapshot.timeZone}
                                onSessionExpired={onSessionExpired}
                                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}/>

                              <StaffingOutreachForm caseId={caseId} service={service}
                                session={session} onSessionExpired={onSessionExpired}
                                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}/>

                              <StaffingTimingForm caseId={caseId} service={service}
                                session={session} onSessionExpired={onSessionExpired}
                                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}/>

                              <StaffingDeliveryForm caseId={caseId} service={service}
                                session={session} timeZone={snapshot.timeZone}
                                onSessionExpired={onSessionExpired}
                                blocked={!canDocument || writePending || showContact || selectedTaskId!==null}/>
                            </div>
                            <div className="fact-line">
                              {latest && <>
                                {latest.providerId && <p>
                                  Reported provider: {latest.providerId}
                                </p>}
                                {hasSource(latest.evidenceEventId) && <p>
                                  {sourceLink(latest.evidenceEventId, 'Review staffing source')}
                                </p>}
                                <p className="muted">
                                  Reported staffing activity does not establish
                                  provider acceptance, current capacity or delivery.
                                </p>
                              </>}
                              {!service.firstVisitConfirmed && <p className="muted">
                                Keep the first-visit task open until delivery
                                is independently verified. An offer, appointment
                                or family choice alone does not establish delivery.
                              </p>}
                            </div>
                          </td>
                        </tr>
                      </tbody>;
                    })}
                  </table>
                </div>
              )}
            </Panel>

            <Panel title="Latest contacts">
              <p className="muted">
                Review the recorded family preferences and the latest
                staffing response before making the next call.
                Confirm any missing or outdated preferences with the family.
              </p>

              {recentContacts.length === 0
                ? <EmptyState message="No recent contacts recorded." />
                : <div className="queue-table-wrap">
                  <table className="queue-table data-table" aria-label="Latest contacts">
                    <thead>
                      <tr>
                        <th scope="col">When</th>
                        <th scope="col">Contact</th>
                        <th scope="col">Recorded facts</th>
                        <th scope="col">Source</th>
                      </tr>
                    </thead>
                    <tbody>
                      {recentContacts.map(event => <tr key={event.id}>
                        <td data-label="When" className="nowrap">{formatDeadline(
                          event.businessEffectiveAt, snapshot.timeZone)}</td>
                        <td data-label="Contact"><strong>{humanize(event.kind)}</strong></td>
                        <td data-label="Recorded facts">{event.confirmedFacts.length === 0
                          ? <span className="muted">None recorded</span>
                          : event.confirmedFacts.map(fact => <Fact key={fact.id} fact={fact} />)}</td>
                        <td data-label="Source">{sourceLink(event.id, event.id)}</td>
                      </tr>)}
                    </tbody>
                  </table>
                </div>}
            </Panel>

            <Panel title="Outstanding commitments">
              {!outstanding.length
                ? <EmptyState message="No outstanding tasks." />
                : <div className="queue-table-wrap">
                  <table className="queue-table data-table" aria-label="Outstanding commitments">
                    <thead>
                      <tr>
                        <th scope="col">Commitment</th>
                        <th scope="col">Service</th>
                        <th scope="col">Due</th>
                        <th scope="col">Status</th>
                        <th scope="col">Owner</th>
                        <th scope="col">Action</th>
                      </tr>
                    </thead>
                    <tbody>
                      {outstanding.map(task => <tr key={task.id}
                        data-testid={`task-${task.id}`}>
                        <td data-label="Commitment"><strong>{taskTitle(task)}</strong></td>
                        <td data-label="Service">{task.serviceId
                          ? serviceLink(task.serviceId) : 'Case-level task'}</td>
                        <td data-label="Due" className="nowrap">{
                          formatDeadline(task.dueAt, snapshot.timeZone)}</td>
                        <td data-label="Status">{humanize(task.status)}</td>
                        <td data-label="Owner">{task.ownerId}</td>
                        <td data-label="Action">
                          {canDocument && canCompleteTask(task, snapshot.scopes, snapshot.intakeCompletion) ? (
                            <button type="button" className="link-button"
                              disabled={writePending || showContact}
                              onClick={() => openTask(task.id)}>
                              Review task
                            </button>
                          ) : task.status === 'open' && (
                            <span className="muted">
                              Additional authorization or evidence review required.
                            </span>
                          )}
                        </td>
                      </tr>)}
                    </tbody>
                  </table>
                </div>}
              <details>
                <summary>Completed commitments ({completed.length})</summary>
                {completed.length > 0 && <div className="queue-table-wrap">
                  <table className="queue-table data-table" aria-label="Completed commitments">
                    <thead>
                      <tr>
                        <th scope="col">Commitment</th>
                        <th scope="col">Service</th>
                        <th scope="col">Closing evidence</th>
                      </tr>
                    </thead>
                    <tbody>
                      {completed.map(task => <tr key={task.id}>
                        <td data-label="Commitment"><strong>{taskTitle(task)}</strong></td>
                        <td data-label="Service">{task.serviceId
                          ? serviceLink(task.serviceId) : 'Case-level task'}</td>
                        <td data-label="Closing evidence">{hasSource(task.closingEvidenceEventId)
                          ? sourceLink(task.closingEvidenceEventId!, task.closingEvidenceEventId!)
                          : task.closingEvidenceEventId ?? 'Not available'}</td>
                      </tr>)}
                    </tbody>
                  </table>
                </div>}
              </details>
            </Panel>

            {(snapshot.scopes.includes('transition') || snapshot.status === 'open') &&
              <Panel title="Closing this case">
                {snapshot.scopes.includes('transition')
                  ? <div className="action-row">
                      <Link to={`/cases/${encodeURIComponent(caseId)}/transition`}>Transition to preschool</Link>
                      <Link to={`/cases/${encodeURIComponent(caseId)}/closing`}>
                        {snapshot.status === 'open' ? 'Review closing steps' : 'Review closing record'}
                      </Link>
                    </div>
                  : <Notice>Closing requires a separate transition assignment.</Notice>}
              </Panel>}

            <Panel title="Records">
              <p><Link to={`/cases/${encodeURIComponent(caseId)}/inspections`}>Inspection requests of this case</Link> records a
                parent&apos;s request to see the record, its due date and its delivery.</p>
              <p><Link to={`/cases/${encodeURIComponent(caseId)}/records`}>Retention and holds</Link> shows how long the
                records are kept, and any legal hold.</p>
            </Panel>

            <Panel title="Plans and consents">
              <details>
                <summary>Plan records ({snapshot.scopes.includes('plans')
                  ? snapshot.history.plans.length : 'restricted'})</summary>
                {!snapshot.scopes.includes('plans')
                  ? <p>Separate plan assignment required.</p>
                  : snapshot.history.plans.length > 0 && <div className="queue-table-wrap">
                    <table className="queue-table data-table" aria-label="Plan records">
                      <thead>
                        <tr>
                          <th scope="col">Plan</th>
                          <th scope="col">Effective from</th>
                          <th scope="col">Evidence</th>
                        </tr>
                      </thead>
                      <tbody>
                        {snapshot.history.plans.map(plan => <tr key={plan.id}>
                          <td data-label="Plan">{plan.id} v{plan.version}</td>
                          <td data-label="Effective from">{plan.effectiveFrom}</td>
                          <td data-label="Evidence">{plan.documentBlobId}</td>
                        </tr>)}
                      </tbody>
                    </table>
                  </div>}
              </details>
              <details>
                <summary>Consent records ({snapshot.scopes.includes('consents')
                  ? snapshot.history.consents.length : 'restricted'})</summary>
                {!snapshot.scopes.includes('consents')
                  ? <p>Separate consent assignment required.</p>
                  : snapshot.history.consents.length > 0 && <div className="queue-table-wrap">
                    <table className="queue-table data-table" aria-label="Consent records">
                      <thead>
                        <tr>
                          <th scope="col">Purpose</th>
                          <th scope="col">Service</th>
                          <th scope="col">Revocation</th>
                          <th scope="col">Decision authority</th>
                          <th scope="col">Evidence</th>
                        </tr>
                      </thead>
                      <tbody>
                        {snapshot.history.consents.map(consent => <tr key={consent.id}>
                          <td data-label="Purpose">{consentPurpose(consent.purpose)}</td>
                          <td data-label="Service">{serviceLink(consent.serviceId)}</td>
                          <td data-label="Revocation">{consent.revokedAt
                            ? 'Revoked' : 'Revocation not recorded'}</td>
                          <td data-label="Decision authority">{
                            consent.currentAuthorityStatus === 'authority_current'
                              ? 'Current reviewed authority (not transfer approval)'
                              : consent.currentAuthorityStatus === 'withdrawn' ? 'Withdrawn'
                              : 'Review required — do not rely on this consent'}</td>
                          <td data-label="Evidence">{consent.evidenceBlobId}</td>
                        </tr>)}
                      </tbody>
                    </table>
                  </div>}
              </details>
            </Panel>

            <Panel title="Case history">
              {!events.length
                ? <EmptyState message="No recorded events." />
                : <div className="queue-table-wrap">
                  <table className="queue-table data-table" aria-label="Case history">
                    <thead>
                      <tr>
                        <th scope="col">When</th>
                        <th scope="col">Event</th>
                        <th scope="col">Recorded facts</th>
                        <th scope="col">Record</th>
                      </tr>
                    </thead>
                    {events.map(event => {
                      const open = openRecords.includes(event.id);

                      return <tbody key={event.id}
                        id={`source-${event.id}`} tabIndex={-1}>
                        <tr>
                          <td data-label="When" className="nowrap">{formatDeadline(
                            event.businessEffectiveAt, snapshot.timeZone)}</td>
                          <td data-label="Event"><strong>{humanize(event.kind)}</strong></td>
                          <td data-label="Recorded facts">
                            {event.confirmedFacts.length === 0
                              ? <span className="muted">None recorded</span>
                              : event.confirmedFacts.map(fact =>
                                <Fact key={fact.id} fact={fact} />)}
                            <PaponeReview event={event} caseId={caseId} timeZone={snapshot.timeZone}
                              reviews={snapshot.paponeSigningReviews} />
                          </td>
                          <td data-label="Record">
                            <button type="button" className="link-button"
                              aria-expanded={open}
                              aria-label={`Record details for ${event.id}`}
                              onClick={() => setOpenRecords(ids => toggle(ids, event.id))}>
                              {open ? 'Hide details' : 'Details'}
                            </button>
                            {event.papone && canDocument && event.authorId === session.actorId &&
                              !showContact && !selectedTaskId && <button type="button"
                                className="link-button" disabled={writePending}
                                onClick={() => { setCorrection(event); setShowContact(true); window.scrollTo(0,0); }}>
                                Correct PAPONE note
                              </button>}
                          </td>
                        </tr>
                        <tr hidden={!open}>
                          <td className="expanded-cell" colSpan={4}>
                            <div className="fact-line">
                              <p>Event: {event.id}</p>
                              <p>Author: {event.authorId}</p>
                              <p>Channel: {humanize(event.channel)}</p>
                              {event.start && <p>
                                Start: {formatDeadline(event.start, snapshot.timeZone)}
                              </p>}
                              {event.end && <p>
                                End: {formatDeadline(event.end, snapshot.timeZone)}
                              </p>}
                              <p>Known at: {formatDeadline(
                                event.systemKnownAt, snapshot.timeZone)}</p>
                              {event.sourceBlobId && <p>Evidence: {event.sourceBlobId}</p>}
                            </div>
                          </td>
                        </tr>
                      </tbody>;
                    })}
                  </table>
                </div>}
            </Panel>
            {Boolean(snapshot.paponeHistory?.length) && <Panel title="Earlier PAPONE versions">
              {snapshot.paponeHistory?.map(event => <PaponeReview key={event.id}
                event={event} caseId={caseId} timeZone={snapshot.timeZone}
                reviews={snapshot.paponeSigningReviews} historical />)}
            </Panel>}
          </>
        )}
    </>
  );
}

const authorityReasons: Record<string, string> = {
  case_not_open: 'Case is not open for new staffing work.',
  authorization_missing: 'Exact service authorization is missing.',
  authorization_not_current: 'Authorization is not current.',
  plan_review_required: 'Current signed plan requires review.',
  amended_schedule_review_required:
    'Effective authorization changed. Confirm the approved schedule.',
  authorization_lineage_review_required:
    'Authorization successor history requires review.',
  schedule_review_required:
    'Recorded frequency or duration requires clarification.'
};

function serviceAttention(service: StaffingService): string[] {
  const { planning, delivery } = service;
  return [
    !planning.canPrepareStaffing && (authorityReasons[planning.status] ??
      'Service authority requires review before staffing.'),
    (service.needsFirstVisitReview || service.confirmationRequiresReview
      || service.staffingHistory.requiresReview) && 'Requires evidence review.',
    delivery.replacement.required && 'Replacement follow-up required.',
    delivery.requiresReview && 'Delivery source corrected. Review required.',
    service.reports.preferenceRequiresReview && 'Preference source requires review.',
    service.outreach.sourceReviewRequired && 'Outreach source requires review.',
    service.timingReports.sourceReviewRequired && 'Timing source corrected. Review required.'
  ].filter((item): item is string => Boolean(item));
}

function toggle(ids: string[], id: string): string[] {
  return ids.includes(id) ? ids.filter(item => item !== id) : [...ids, id];
}

function reveal(elementId: string) {
  const target = document.getElementById(elementId);
  target?.focus({ preventScroll: true });
  target?.scrollIntoView({ block: 'nearest' });
}

function Fact({ fact }: { fact: CaseEvent['confirmedFacts'][number] }) {
  return <p>{fact.text}
    <small className="fact-attribution">Reported by: {fact.attributedTo}</small>
  </p>;
}

function StaffingAuthority({ service, timeZone }: {
  service: StaffingService;
  timeZone: string;
}) {
  const planning = service.planning;

  const commitments = service.tasks.filter(
    task => task.status === 'open'
  );

  return <div className="evaluation-record"
    data-staffing-authority={planning.status}>

    <h4>Current staffing requirements</h4>

    <details data-original-start-timing>
      <summary>Original service-start timing</summary>
      <p>Original recorded plan signing: {
        service.startTiming.originalPlanSignedAt
          ? formatDeadline(
              service.startTiming.originalPlanSignedAt,timeZone)
          : 'Not recorded'
      }</p>
      <p>Original authorized start: {
        service.startTiming.originalAuthorizedStartOn ?? 'Not recorded'
      }</p>
      <p>Original authorized end: {
        service.startTiming.originalAuthorizedEndOn ?? 'Not recorded'
      }</p>
      {service.startTiming.policyReviewRequired && <p role="alert">
        Review parent signature, written consent, projected initiation,
        approved later dates and applicable start-clock policy separately.
        These recorded dates do not establish verified statutory deadlines.
      </p>}
    </details>

    {planning.canPrepareStaffing
      ? <p>
          <strong>
            Current authorized schedule: {planning.currentWeeklyVisits}
            {' '}visits per week, {service.durationMinutes} minutes each
          </strong>
        </p>
      : <Notice>
          {authorityReasons[planning.status] ??
            'Service authority requires review before staffing.'}
        </Notice>}

    <details>
      <summary>Service authority</summary>
      <p>Plan: {service.planId} v{service.planVersion}</p>
      <p>Authorization: {service.authorizationId ?? 'Not recorded'}{
        service.authorizationVersion !== null
          ? ` v${service.authorizationVersion}` : ''}</p>
      <p className="muted">
        A plan or authorization does not establish
        that the first visit occurred.
      </p>
    </details>

    {planning.authorizationId && <>
      <p>
        Current authorization: {planning.authorizationId}
        {' '}v{planning.authorizationVersion}
      </p>
      <p className="muted">
        {planning.authorizationStartOn}
        {' through '}{planning.authorizationEndOn}
      </p>
    </>}

    {!planning.originalScheduleStillBound && <p className="muted">
      The recorded service schedule is retained for history.
      Do not use it as amended service authority.
    </p>}

    {commitments.length > 0 && <>
      <p><strong>Open first-visit commitments</strong></p>

      {commitments.map(task => <div key={task.id}>
        <p>
          Due {formatDeadline(task.dueAt,timeZone)}
        </p>
        <small className="muted">
          Owner: {task.ownerId} | {humanize(task.deadlineBasis)}
        </small>
      </div>)}

      <p className="muted">
        These are recorded follow-up commitments, not newly
        calculated statutory service-start deadlines.
      </p>
    </>}
  </div>;
}
