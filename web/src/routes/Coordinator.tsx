import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError } from '../auth';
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
import { readCase, readStaffing } from '../coordinator';
import type { CaseEvent, CaseSnapshot, StaffingService, MonthlyMonitoring } from '../coordinator';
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
  const [monitoring,setMonitoring]=useState<MonthlyMonitoring | null>(null);
  const [serviceError, setServiceError] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [retry, setRetry] = useState(0);
  const [showContact, setShowContact] = useState(false);
  const [correction, setCorrection] = useState<CaseEvent | undefined>();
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

  const events = [...(snapshot?.history.events ?? [])].reverse();

  const recentContacts = events.filter(event =>
    ['service_coordination', 'staffing_call',
      'voicemail', 'contact_attempt'].includes(event.kind)
  ).slice(0, 6);

  function openSource(eventId: string) {
    const record = document.getElementById(`source-${eventId}`);
    if (!record) return;

    const details = record.querySelector('details');
    if (details) details.open = true;

    record.focus();
    record.scrollIntoView({ block: 'nearest' });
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
              <p className="eyebrow">NEXT ACTION</p>
              <h2>{next ? taskLabel(next.kind) : 'No outstanding commitments'}</h2>
              {next && <>
                <p>{next.serviceId && `${next.serviceId} | `}
                  Due {formatDeadline(next.dueAt, snapshot.timeZone)}</p>
                <p>Owner: {next.ownerId}</p>
                <span className="muted">{humanize(next.deadlineBasis)}</span>
                {canDocument && canCompleteTask(next, snapshot.scopes, snapshot.intakeCompletion) && (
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
                  onClick={() => { setCorrection(undefined); setShowContact(true); }}>
                  Document contact
                </button>
              </div>
            )}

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
                <div className="service-grid">
                  {services.map(service => (
                    <article className="service-card" key={service.serviceId}>
                      <h3>{humanize(service.discipline)}</h3>
                      <small className="muted">{service.serviceId}</small>
                      <p><strong>{humanize(service.effectiveStatus)}</strong></p>

                      <p>Schedule: {service.frequency},
                        {' '}{service.durationMinutes} minutes</p>
                      <p>Location: {humanize(service.location)}</p>
                      <p>Mode: {humanize(service.mode)}</p>

                      <StaffingAuthority
                        service={service}
                        timeZone={snapshot.timeZone}
                      />

                      <details>
                        <summary>Service authority</summary>
                        <p>Plan: {service.planId} v{service.planVersion}</p>
                        <p>Authorization: {service.authorizationId ??
                          'Not recorded'}{
                          service.authorizationVersion !== null
                            ? ` v${service.authorizationVersion}` : ''
                        }</p>
                        <p className="muted">
                          A plan or authorization does not establish
                          that the first visit occurred.
                        </p>
                      </details>
                      <p>{service.firstVisitConfirmed
                        ? `First visit confirmed: ${service.firstVisitOn ?? 'Date unavailable'}`
                        : 'First visit not confirmed'}</p>
                      {(service.needsFirstVisitReview
                        || service.confirmationRequiresReview
                        || service.staffingHistory.requiresReview) &&
                        <Notice>Requires evidence review.</Notice>}
                      {service.staffingHistory.latest && <>
                        <p>
                          Staffing: {humanize(service.staffingHistory.latest.state)}
                        </p>
                        {service.staffingHistory.latest.providerId && <p>
                          Reported provider: {service.staffingHistory.latest.providerId}
                        </p>}
                        <p className="muted">
                          Reported staffing activity does not establish
                          provider acceptance, current capacity or delivery.
                        </p>
                      </>}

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

                      {!service.firstVisitConfirmed && <p className="muted">
                        Keep the first-visit task open until delivery
                        is independently verified. An offer, appointment
                        or family choice alone does not establish delivery.
                      </p>}

                      {hasSource(service.staffingHistory.latest?.evidenceEventId)
                        && <button type="button" className="text-button"
                          onClick={() => openSource(
                            service.staffingHistory.latest!.evidenceEventId
                          )}>
                          Review staffing source
                        </button>}

                      {hasSource(service.firstVisitEvidenceEventId)
                        && <button type="button" className="text-button"
                          onClick={() => openSource(
                            service.firstVisitEvidenceEventId!
                          )}>
                          Review first-visit evidence
                        </button>}
                    </article>
                  ))}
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
                : recentContacts.map(event => (
                  <article className="commitment-row" key={event.id}>
                    <strong>{humanize(event.kind)}</strong>
                    <p>{formatDeadline(
                      event.businessEffectiveAt, snapshot.timeZone
                    )}</p>
                    <button type="button" className="text-button"
                      onClick={() => openSource(event.id)}>
                      Review source {event.id}
                    </button>
                  </article>
                ))}
            </Panel>

            <Panel title="Outstanding commitments">
              {!outstanding.length
                ? <EmptyState message="No outstanding tasks." />
                : outstanding.map(task => (
                  <article className="commitment-row" key={task.id}
                    data-testid={`task-${task.id}`}>
                    <strong>{taskLabel(task.kind)}</strong>
                    <p>{task.serviceId ?? 'Case-level task'} &middot; {
                      formatDeadline(task.dueAt, snapshot.timeZone)}</p>
                    <span className="muted">{humanize(task.status)}</span>
                    <p>Owner: {task.ownerId}</p>
                    {canDocument && canCompleteTask(task, snapshot.scopes, snapshot.intakeCompletion) ? (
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

            {(snapshot.scopes.includes('transition') || snapshot.status === 'open') &&
              <Panel title="Closing this case">
                {snapshot.scopes.includes('transition')
                  ? <Link to={`/cases/${encodeURIComponent(caseId)}/closing`}>
                      {snapshot.status === 'open' ? 'Review closing steps' : 'Review closing record'}
                    </Link>
                  : <Notice>Closing requires a separate transition assignment.</Notice>}
              </Panel>}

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
                      {' | Decision authority: '}{consent.currentAuthorityStatus === 'authority_current'
                        ? 'Current reviewed authority (not transfer approval)'
                        : consent.currentAuthorityStatus === 'withdrawn' ? 'Withdrawn'
                        : 'Review required — do not rely on this consent'}
                      {' | Evidence '}{consent.evidenceBlobId}</p>
                  ))}
              </details>
            </Panel>

            <Panel title="Case history">
              {!events.length
                ? <EmptyState message="No recorded events." />
                : events.map(event => (
                  <article className="history-event"
                    key={event.id}
                    id={`source-${event.id}`} tabIndex={-1}>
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
                      {event.start && <p>
                        Start: {formatDeadline(event.start, snapshot.timeZone)}
                      </p>}
                      {event.end && <p>
                        End: {formatDeadline(event.end, snapshot.timeZone)}
                      </p>}
                      <p>Known at: {formatDeadline(
                        event.systemKnownAt, snapshot.timeZone)}</p>
                      {event.sourceBlobId && <p>Evidence: {event.sourceBlobId}</p>}
                    </details>
                    <PaponeReview event={event} caseId={caseId} timeZone={snapshot.timeZone}
                      reviews={snapshot.paponeSigningReviews} />
                    {event.papone && canDocument && event.authorId === session.actorId &&
                      !showContact && !selectedTaskId && <button type="button"
                        className="text-button" disabled={writePending}
                        onClick={() => { setCorrection(event); setShowContact(true); window.scrollTo(0,0); }}>
                        Correct PAPONE note
                      </button>}
                  </article>
                ))}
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

function StaffingAuthority({ service, timeZone }: {
  service: StaffingService;
  timeZone: string;
}) {
  const planning = service.planning;

  const reasons: Record<string, string> = {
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
          {reasons[planning.status] ??
            'Service authority requires review before staffing.'}
        </Notice>}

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
