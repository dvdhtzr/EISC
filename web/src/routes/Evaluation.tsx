import { useEffect, useRef, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { ApiError, browserRequest } from '../auth';
import type { Session } from '../auth';
import { packetHoldLabel } from '../evaluationHolds';

type PathwayItem = {
  id: string;
  label: string;
  kind: string;
  status: 'verified' | 'not_verified' | 'restricted' | 'review_required';
  sourceBlobIds: string[];
};

interface EvaluationData {
  caseId: string;
  knownAt: string;
  timeZone: string;
  referralDate: string;
  pathway: {
    status: 'undetermined' | 'mde' | 'mde_review_required' | 'screening' |
      'diagnosed_condition' | 'conflicting' | 'review_required';
    mdeCollectionAllowed: boolean;
    screeningItems: PathwayItem[];
    diagnosedConditionEvidence: PathwayItem;
  };
  team: {
    status: 'missing_verified_plan' | 'review_required' | 'structured_review_required' |
      'reviewed' | 'member_review_required';
    ready: boolean;
    sourceBlobIds: string[];
    review: null | {
      documentId: string; requiredDisciplines: string[];
      members: {actorId: string; discipline: string; qualificationReference: string}[];
      reviewerId: string; finding: string; reviewedAt: string; currentMembers: boolean;
    };
  };
  access: {
    status: 'missing_verified_plan' | 'review_required' | 'structured_review_required' |
      'reviewed' | 'team_review_required' | 'prerequisites_pending';
    ready: boolean;
    sourceBlobIds: string[];
    review: null | {
      documentId: string; teamDocumentId: string; reviewerId: string; finding: string;
      plan: {
        preferredLanguage: string; evaluationLanguage: string; languageReference: string;
        specialistStatus: string; specialistReference: string;
        interpreterStatus: string; interpreterReference: string;
        feasibilityStatus: string; feasibilityReference: string;
      };
    };
  };
  familyAssessmentChoice: {
    status: 'restricted' | 'not_required' | 'not_recorded' | 'recorded';
    ready: boolean;
    choice: 'accepted' | 'declined' | null;
    finding: string | null;
    documentId: string | null;
    reviewerId: string | null;
    sourceBlobIds: string[];
  };
  evaluationDomainEvidence: {
    domain: 'physical' | 'cognitive' | 'communication' | 'social-emotional' | 'adaptive';
    disposition: 'verified' | 'insufficient' | 'conflicting' | 'not_assessed';
    finding: string | null;
    reportDocumentId: string | null;
    reportHash: string | null;
    reviewerId: string | null;
    knownAt: string | null;
  }[];
  evaluationDomainReviewReady: boolean;
  evaluationSourceEvidence: {
    sourceKind: 'family_report' | 'direct_observation' | 'measurement' | 'qualified_interpretation';
    disposition: 'verified' | 'insufficient' | 'conflicting' | 'not_assessed';
    finding: string;
    detail: Record<string, string>;
    reportDocumentId: string | null;
    reportHash: string | null;
    reviewerId: string | null;
    knownAt: string | null;
  }[];
  evaluationSourceEvidenceReady: boolean;
  evaluationTeamConclusion: null | {
    outcome: 'eligible' | 'not_eligible' | 'not_decided' | null;
    disposition: 'verified' | 'insufficient' | 'conflicting' | 'not_concluded';
    finding: string;
    reportDocumentId: string;
    teamDocumentId: string;
    reportHash: string;
    reviewerId: string;
    knownAt: string;
  };
  evaluationPacketReceipt: null | {
    receiptKind: 'transfer' | 'return';
    reportDocumentId: string;
    teamDocumentId: string;
    reportHash: string;
    externalReceiptReference: string;
    externalReceiptHash: string;
    reviewerId: string;
    finding: string;
    knownAt: string;
  };
  ifspReviews: {
    currentPlanId: string | null;
    currentPlanVersion: number;
    readiness: 'review_or_prerequisite_hold' | 'ready_for_explicit_review';
    automaticEffectsDisabled: boolean;
    amendments: { id: string; planId: string; planVersion: number; requestKind: string;
      disposition: string; reason: string; rightsFollowUp: string;
      successorPlanId: string | null; successorPlanVersion: number | null; createdAt: string }[];
    reviews: { id: string; planId: string; planVersion: number; reviewKind: string;
      dueOn: string; state: string; holdReason: string | null; completedAt: string | null;
      overdue: boolean; currentPlan: boolean }[];
  };
  decision: { blocked: boolean; reason: string | null; followupOwnerId: string | null };
  responsibility: {
    status: 'not_required' | 'unassigned' | 'resolved' | 'ambiguous';
    ownerId: string | null;
    assignmentVersion: number;
    persistedOwnerId: string | null;
    persistedOwnerCurrentlyEligible: boolean;
    legacyTaskId: string | null;
    assignedPacketDueDate: string | null;
    canClaim: boolean;
    canComplete: boolean;
    completion: {
      id: string;
      assignmentId: string;
      assignmentVersion: number;
      ownerId: string;
      sourceBlobId: string;
      knownAt: string;
    } | null;
    hasOpenTask: boolean;
  };
  packetChecklist: {
    id: string;
    label: string;
    kind: string;
    status: 'verified' | 'not_verified' | 'restricted' | 'review_required';
    sourceBlobIds: string[];
  }[];
  packetHistory: {
    id: string;
    kind: string;
    blobId: string;
    previousId: string | null;
    submittedBy: string;
    receivedAt: string;
    reviewerId: string | null;
    reviewedAt: string | null;
    decision: 'verified' | 'rejected' | null;
    reason: string | null;
    superseded: boolean;
  }[];
  baseItemsVerified: boolean;
  conditionalRequirementsResolved: boolean;
  packetReadyForReview: boolean;
  packetHolds: string[];
  conditionalItems: {
    id: string;
    label: string;
    kind: string;
    status: 'restricted' | 'applicability_unknown' |
      'applicability_review_required' | 'not_verified' |
      'verified' | 'not_applicable' | 'review_required';
    version: number;
    decision: 'required' | 'not_applicable' | null;
    checklistId: string | null;
    reviewerId: string | null;
    reason: string | null;
    knownAt: string | null;
    sourceBlobIds: string[];
  }[];
  packetDeadline: {
    activity: string;
    anchor: string;
    due: string;
    policyId: string;
    policyVersion: number;
    sourceDocumentId: string;
    sourceSection: string;
  } | null;
  packetOverdue: boolean;
  packetReviewRequired: boolean;
  submissionAuthorized: boolean;
  consentAccess: boolean;
  consents: {
    id: string; version: number; serviceId: string; purpose: string;
    recipients: string[]; fields: string[]; channel: string;
    signedAt: string; revokedAt: string | null; evidenceBlobId: string;
    currentAuthorityStatus: string;
  }[];
  verifiedEvidence: { sourceBlobId: string; kind: string }[];
  followups: {
    id: string; ownerId: string; kind: string; status: string;
    dueAt: string; deadlineBasis: string;
    ownerCurrentlyEligible: boolean;
  }[];
}

type WorkspaceContext = { session: Session; onSessionExpired: () => void };

export default function Evaluation() {
  const { caseId } = useParams();
  const context = useOutletContext<WorkspaceContext>();
  if (!caseId) return <p role="alert">Case reference required.</p>;
  return <EvaluationPanel key={`${context.session.agencyId}:${context.session.actorId}:${caseId}`}
    caseId={caseId} context={context} />;
}

function EvaluationPanel({ caseId, context }: { caseId: string; context: WorkspaceContext }) {
  const [data, setData] = useState<EvaluationData | null>(null);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError('');
    browserRequest<EvaluationData>(
      `/api/workspace/cases/${encodeURIComponent(caseId)}/evaluation`,
      { signal: controller.signal }
    ).then(value => {
      if (!controller.signal.aborted) setData(value);
    }).catch(e => {
      if (controller.signal.aborted) return;
      if (e instanceof ApiError && e.status === 401) context.onSessionExpired();
      else setError(e instanceof ApiError && e.status === 403
        ? 'You do not have an active evaluation assignment for this case.'
        : 'The evaluation workspace is unavailable. Please retry.');
    });
    return () => controller.abort();
  }, [caseId, retry, context.onSessionExpired]);

  return <section className="evaluation-workspace">
    <Link to="/queue">Back to work queue</Link>
    <h1>Evaluation {data ? `- ${data.caseId}` : ''}</h1>
    <div className="action-row">
      <button type="button" className="secondary-button" onClick={() => setRetry(v => v + 1)}>Refresh</button>
      <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/packet`}>Evaluation packet</Link>
      <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/findings`}>Team and findings</Link>
      <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/visits`}>Visits and reports</Link>
      <Link className="secondary-button" to={`/cases/${encodeURIComponent(caseId)}/submission`}>Submission and delivery</Link>
    </div>
    {error && <p className="error-message" role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading evaluation...</p>}
    {data && <EvaluationDetails data={data} context={context} />}
  </section>;
}

function EvaluationDetails({ data, context }: {
  data: EvaluationData;
  context: WorkspaceContext;
}) {
  const local = (value: string) => new Intl.DateTimeFormat(undefined, {
    dateStyle: 'medium', timeStyle: 'short', timeZone: data.timeZone
  }).format(new Date(value));

  const packetPath = `/cases/${encodeURIComponent(data.caseId)}/packet`;

  return <div className="evaluation-grid">
    <section className="evaluation-panel">
      <h2>IFSP amendments and recurring reviews</h2>
      <p role="status"><strong>{data.ifspReviews.readiness === 'ready_for_explicit_review'
        ? 'No amendment or recurring-review hold recorded'
        : 'Explicit amendment or recurring-review hold'}</strong></p>
      <p>Current plan: {data.ifspReviews.currentPlanId
        ? `${data.ifspReviews.currentPlanId} v${data.ifspReviews.currentPlanVersion}`
        : 'Not established — prerequisite hold'}</p>
      {data.ifspReviews.reviews.map(review =>
        <article className="evaluation-record" key={review.id}>
          <strong>{review.reviewKind.replace(/_/g, ' ')} review — due {review.dueOn}</strong>
          <p>{review.currentPlan ? 'Current plan' : 'Historical plan'} · {review.state}
            {review.overdue ? ' · overdue hold' : ''}</p>
          {review.holdReason && <p role="alert">Hold: {review.holdReason}</p>}
          {review.completedAt && <p>Completed: {local(review.completedAt)}</p>}
        </article>)}
      {data.ifspReviews.amendments.map(amendment =>
        <article className="evaluation-record" key={amendment.id}>
          <strong>{amendment.requestKind.replace(/_/g, ' ')} — {amendment.disposition}</strong>
          <p>Bound to plan {amendment.planId} v{amendment.planVersion}</p>
          <p>{amendment.reason}</p>
          <p>Rights follow-up: {amendment.rightsFollowUp}</p>
        </article>)}
      <p className="muted">Evidence and holds only. No clinical, eligibility, service, billing, submission, or production effect is created.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Evaluation pathway</h2>
      <p role="status"><strong>{({
        undetermined: 'Pathway not yet established',
        mde: 'MDE checklist independently verified',
        mde_review_required: 'MDE designation requires review',
        screening: 'Screening plan independently verified',
        diagnosed_condition: 'Diagnosed-condition evidence independently verified',
        conflicting: 'Conflicting pathway evidence — review required',
        review_required: 'Pathway evidence requires independent review'
      })[data.pathway.status]}</strong></p>
      {!data.pathway.mdeCollectionAllowed && <p>Original referral: {data.referralDate}</p>}
      <p className="muted">Pathway evidence does not establish eligibility,
        a clinical conclusion, a signature, or authority to release a packet.</p>
      {!data.pathway.mdeCollectionAllowed && <>
        <p role="alert">MDE readiness and new MDE follow-up actions are on hold.</p>
        {data.pathway.status !== 'diagnosed_condition' && <>
          <h3>Screening evidence checklist</h3>
          {data.pathway.screeningItems.map(item =>
            <PathwayEvidence key={item.id} item={item} />)}
        </>}
        {data.pathway.status !== 'screening' &&
          <PathwayEvidence item={data.pathway.diagnosedConditionEvidence} />}
        <h3>Document and review history</h3>
        {data.packetHistory.map(document =>
          <article className="evaluation-record" key={document.id}>
            <strong>{document.kind.replace(/_/g, ' ')}</strong>
            <p>{document.superseded ? 'Superseded' :
              document.decision === 'verified' ? 'Independently verified' :
              document.decision === 'rejected' ? 'Rejected — correction required' :
              'Pending independent review'}</p>
            <p>Document: {document.id}</p>
            <p>Received: {local(document.receivedAt)}</p>
            <details><summary>Provenance</summary>
              <p>Source: {document.blobId}</p>
              <p>Submitted by: {document.submittedBy}</p>
              {document.previousId && <p>Replaces: {document.previousId}</p>}
              {document.reviewerId && <p>Reviewed by: {document.reviewerId}</p>}
              {document.reason && <p>Finding: {document.reason}</p>}
            </details>
          </article>)}
        <p className="muted">Pathway conflicts require human resolution. This workspace does not switch paths automatically.</p>
      </>}
    </section>
    <section className="evaluation-panel">
      <h2>Evaluation team and disciplines</h2>
      <p role="status"><strong>{({
        missing_verified_plan: 'Independently verified team plan required',
        review_required: 'Conflicting team plan evidence — review required',
        structured_review_required: 'Record the structured independent team review',
        reviewed: 'Team plan reviewed — current evaluator assignments verified',
        member_review_required: 'Team membership changed — fresh review required'
      })[data.team.status]}</strong></p>
      {data.team.review && <>
        <p>Required disciplines: {data.team.review.requiredDisciplines.join(', ')}</p>
        {data.team.review.members.map(member => <article className="evaluation-record" key={member.actorId}>
          <strong>{member.actorId}</strong>
          <p>{member.discipline}</p>
          <p>Reviewed qualification reference: {member.qualificationReference}</p>
        </article>)}
        <details><summary>Independent team review</summary>
          <p>Document: {data.team.review.documentId}</p>
          <p>Reviewer: {data.team.review.reviewerId}</p>
          <p>{data.team.review.finding}</p>
        </details>
      </>}
      <p className="muted">Credential and discipline evidence is independently reviewed by a human.
        This does not verify an external license registry or authorize a clinical conclusion.</p>
      {!data.team.ready && <p role="alert">Team prerequisite not satisfied; MDE final-review readiness remains on hold.</p>}
    </section>
    <section className="evaluation-panel">
      <h2>Specialist, language and evaluation feasibility</h2>
      <p role="status"><strong>{({
        missing_verified_plan: 'Independently verified access plan required',
        review_required: 'Conflicting access evidence requires review',
        structured_review_required: 'Record explicit access and feasibility review',
        reviewed: 'Access prerequisites independently reviewed',
        team_review_required: 'Team review changed or is no longer current',
        prerequisites_pending: 'Unresolved access or feasibility prerequisites'
      })[data.access.status]}</strong></p>
      {data.access.review && <>
        <dl>
          <dt>Documented family language</dt><dd>{data.access.review.plan.preferredLanguage || 'Undetermined'}</dd>
          <dt>Planned evaluation language</dt><dd>{data.access.review.plan.evaluationLanguage || 'Undetermined'}</dd>
          <dt>Specialist</dt><dd>{data.access.review.plan.specialistStatus.replace(/_/g, ' ')}</dd>
          <dt>Interpreter</dt><dd>{data.access.review.plan.interpreterStatus.replace(/_/g, ' ')}</dd>
          <dt>Feasibility</dt><dd>{data.access.review.plan.feasibilityStatus.replace(/_/g, ' ')}</dd>
        </dl>
        <details><summary>Reviewed evidence references</summary>
          <p>Access plan: {data.access.review.documentId}</p>
          <p>Team plan: {data.access.review.teamDocumentId}</p>
          <p>Language: {data.access.review.plan.languageReference || 'Missing'}</p>
          <p>Specialist: {data.access.review.plan.specialistReference || 'Missing'}</p>
          <p>Interpreter: {data.access.review.plan.interpreterReference || 'Missing'}</p>
          <p>Feasibility: {data.access.review.plan.feasibilityReference || 'Missing'}</p>
          <p>Reviewer: {data.access.review.reviewerId}</p>
          <p>{data.access.review.finding}</p>
        </details>
      </>}
      {!data.access.ready && <p role="alert">Access prerequisite not satisfied; MDE final-review readiness remains on hold.</p>}
      <p className="muted">This records reviewed arrangements, not an automatic clinical or eligibility decision.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Voluntary family-directed assessment choice</h2>
      <p role="status"><strong>{({
        restricted: 'Separate consent scope required',
        not_required: 'No family-directed assessment choice is required',
        not_recorded: 'No explicit family choice recorded',
        recorded: 'Explicit family choice recorded'
      })[data.familyAssessmentChoice.status]}</strong></p>
      {data.familyAssessmentChoice.status === 'not_recorded' &&
        <p role="alert">No choice is recorded. Do not infer acceptance, decline, eligibility, or pathway transition from silence.</p>}
      {data.familyAssessmentChoice.choice && <dl>
        <dt>Choice</dt><dd>{data.familyAssessmentChoice.choice}</dd>
        <dt>Finding</dt><dd>{data.familyAssessmentChoice.finding}</dd>
        <dt>Assessment document</dt><dd>{data.familyAssessmentChoice.documentId}</dd>
        <dt>Reviewer</dt><dd>{data.familyAssessmentChoice.reviewerId}</dd>
      </dl>}
      <p className="muted">This is an explicit, voluntary human record. It does not authorize an evaluation, determine eligibility, or submit a packet.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Five-domain evaluation evidence</h2>
      <p className="muted">Each disposition is bound to the exact current MDE report. This review does not infer a clinical conclusion or eligibility.</p>
      {data.evaluationDomainEvidence.map(item => <article className="evaluation-record" key={item.domain}>
        <h3>{item.domain}</h3>
        <p role="status"><strong>{item.disposition.replace(/_/g, ' ')}</strong></p>
        {item.finding && <p>{item.finding}</p>}
        {item.reportDocumentId && <details><summary>Review provenance</summary>
          <p>Current report: {item.reportDocumentId}</p>
          <p>Report hash: {item.reportHash}</p>
          <p>Reviewer: {item.reviewerId}</p>
        </details>}
      </article>)}
      {!data.evaluationDomainReviewReady && <p role="alert">All five domains must be explicitly reviewed as verified before evaluation readiness can advance. Insufficient, conflicting, or unassessed domains remain on hold.</p>}
    </section>
    <section className="evaluation-panel">
      <h2>Source-specific evaluation findings</h2>
      <p className="muted">Family reports, direct observations, measurements and qualified interpretations are recorded separately and bound to the exact current MDE report.</p>
      {data.evaluationSourceEvidence.map(item => <article className="evaluation-record" key={item.sourceKind}>
        <h3>{item.sourceKind.replace(/_/g, ' ')}</h3>
        <p role="status"><strong>{item.disposition.replace(/_/g, ' ')}</strong></p>
        {item.finding && <p>{item.finding}</p>}
        {Object.entries(item.detail).map(([key, value]) => <p key={key}><span className="muted">{key}: </span>{value}</p>)}
        {item.reportDocumentId && <details><summary>Review provenance</summary>
          <p>Current report: {item.reportDocumentId}</p>
          <p>Report hash: {item.reportHash}</p>
          <p>Reviewer: {item.reviewerId}</p>
        </details>}
      </article>)}
      {!data.evaluationSourceEvidenceReady && <p role="alert">Each source type requires an explicit verified finding before this evidence slice is complete. Conflicting, insufficient or unassessed findings remain on hold.</p>}
      <p className="muted">These findings do not create a clinical conclusion, determine eligibility, authorize a signature, or release a packet.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Human team conclusion</h2>
      {!data.evaluationTeamConclusion &&
        <p role="alert">No current human team conclusion is recorded.</p>}
      {data.evaluationTeamConclusion && <>
        <p role="status"><strong>{data.evaluationTeamConclusion.outcome
          ? `Team conclusion: ${data.evaluationTeamConclusion.outcome.replace(/_/g, ' ')}. Evidence: ` : ''}
          {data.evaluationTeamConclusion.disposition.replace(/_/g, ' ')}</strong></p>
        <p>{data.evaluationTeamConclusion.finding}</p>
        <details><summary>Conclusion provenance</summary>
          <p>Current report: {data.evaluationTeamConclusion.reportDocumentId}</p>
          <p>Team plan: {data.evaluationTeamConclusion.teamDocumentId}</p>
          <p>Report hash: {data.evaluationTeamConclusion.reportHash}</p>
          <p>Reviewer: {data.evaluationTeamConclusion.reviewerId}</p>
        </details>
      </>}
      <p className="muted">This is an explicit human team record. It does not infer eligibility, authorize a signature, approve transfer, or submit a packet.</p>
    </section>
    <section className="evaluation-panel">
      <h2>Manual packet transfer and return receipts</h2>
      {!data.evaluationPacketReceipt &&
        <p role="alert">No current external transfer or return receipt is recorded.</p>}
      {data.evaluationPacketReceipt && <>
        <p role="status"><strong>Manual {data.evaluationPacketReceipt.receiptKind} receipt recorded</strong></p>
        <p>{data.evaluationPacketReceipt.finding}</p>
        <details><summary>Receipt provenance</summary>
          <p>Current report: {data.evaluationPacketReceipt.reportDocumentId}</p>
          <p>Team plan: {data.evaluationPacketReceipt.teamDocumentId}</p>
          <p>Report hash: {data.evaluationPacketReceipt.reportHash}</p>
          <p>External receipt reference: {data.evaluationPacketReceipt.externalReceiptReference}</p>
          <p>External receipt hash: {data.evaluationPacketReceipt.externalReceiptHash}</p>
          <p>Reviewer: {data.evaluationPacketReceipt.reviewerId}</p>
        </details>
      </>}
      <p className="muted">Receipts are immutable evidence of a manually performed transfer or return. They do not submit a packet, authorize a signature, infer eligibility, or create production authority.</p>
    </section>
    {data.pathway.mdeCollectionAllowed && <>
    <section className="evaluation-panel">
      <h2>MDE packet checklist</h2>

      <p role="status">
        {data.baseItemsVerified
          ? 'All six base items independently registered; packet review required.'
          : 'Packet requirements outstanding.'}
      </p>

      <p className="emergency-warning">
        Release on hold. Verification of checklist items does
        not establish authority to submit or disclose the packet.
      </p>

      <p>Original referral: {data.referralDate}</p>

      {data.packetDeadline ? <>
        <p>Packet deadline: {data.packetDeadline.due}</p>
        {data.packetOverdue &&
          <p className="error-message">Packet deadline overdue.</p>}
        <details>
          <summary>Deadline policy</summary>
          <p>Anchor: {data.packetDeadline.anchor}</p>
          <p>Policy: {data.packetDeadline.policyId}
            {' '}v{data.packetDeadline.policyVersion}</p>
          <p>Source: {data.packetDeadline.sourceDocumentId}</p>
          <p>Section: {data.packetDeadline.sourceSection}</p>
        </details>
      </> : <p role="alert">
        Applicable packet deadline policy unavailable.
        Review the referral clock with the coordinator.
      </p>}

      {data.packetChecklist.map(item => <article
        className="evaluation-record"
        key={item.id}
        data-checklist-item={item.id}>

        <h3>{item.id} - {item.label}</h3>
        <p><strong>{({
          verified: 'Verified evidence registered',
          not_verified: 'Verification required',
          restricted: 'Separate consent scope required',
          review_required: 'Multiple sources require review'
        })[item.status]}</strong></p>

        {item.sourceBlobIds.length > 0 && <details>
          <summary>Registered source references</summary>
          {item.sourceBlobIds.map(source =>
            <p key={source}>{source}</p>)}
        </details>}

        {item.id === '04' && item.status !== 'verified' &&
          <p>
            Request the missing verification through the
            recorded follow-up. Only an independently
            authorized reviewer can clear this requirement.
          </p>}
      </article>)}

      <h3>Document collection and review history</h3>

      <p className="muted">
        File each document on the <Link to={packetPath}>evaluation packet</Link> page. Refresh this
        page after a supervisor has decided.
      </p>

      {data.packetHistory.length === 0 &&
        <p>No document-intake history recorded.</p>}

      {[...data.packetHistory]
        .sort((a, b) =>
          Date.parse(b.receivedAt) - Date.parse(a.receivedAt))
        .map(document => <article
          className="evaluation-record"
          key={document.id}
          data-document-id={document.id}>

          <h4>{data.packetChecklist.find(
            item => item.kind === document.kind
          )?.label ?? document.kind}</h4>

          <p><strong>
            {document.superseded ? 'Superseded' :
              document.decision === 'verified'
                ? 'Independently verified' :
                document.decision === 'rejected'
                  ? 'Rejected - correction required'
                  : 'Pending independent review'}
          </strong></p>

          <p>Document: {document.id}</p>
          <p>Received: {local(document.receivedAt)}</p>
          <p>Submitted by: {document.submittedBy}</p>

          {document.previousId && <p>
            Replaces: {document.previousId}
          </p>}

          <details>
            <summary>Document and review provenance</summary>
            <p>Source reference: {document.blobId}</p>
            {document.reviewerId && <p>
              Reviewed by: {document.reviewerId}
            </p>}
            {document.reviewedAt && <p>
              Review time: {local(document.reviewedAt)}
            </p>}
            {document.decision && <p>
              Recorded decision: {document.decision}
            </p>}
            {document.reason && <p>
              Review finding: {document.reason}
            </p>}
          </details>

          {document.superseded && <p className="muted">
            Original source and review retained for history.
            This version no longer establishes current readiness.
          </p>}
        </article>)}

      <h3>Conditional requirements</h3>

      <p role="status">
        {data.packetReadyForReview
          ? 'All applicable packet requirements satisfied. Ready for final independent review.'
          : 'Packet readiness outstanding.'}
      </p>
      {data.packetHolds.length > 0 && <ul data-packet-holds>
        {data.packetHolds.map(code => <li key={code}>{packetHoldLabel(code)}</li>)}
      </ul>}

      <p className="muted">
        Applicability requires an explicit independent decision
        against the current reviewed submission checklist.
        A required item also needs verified supporting evidence.
      </p>

      {data.conditionalItems.map(item =>
        <article className="evaluation-record"
          key={item.id}
          data-conditional-item={item.id}>

          <h4>{item.id} - {item.label}</h4>

          <p><strong>{({
            restricted: 'Separate consent scope required',
            applicability_unknown: 'Applicability undetermined',
            applicability_review_required: 'Applicability review required',
            not_verified: 'Required evidence not verified',
            verified: 'Required evidence verified',
            not_applicable: 'Independently determined not applicable',
            review_required: 'Conflicting evidence requires review'
          })[item.status]}</strong></p>

          {item.decision && <details>
            <summary>Recorded applicability decision</summary>
            <p>Decision: {item.decision === 'required'
              ? 'Required' : 'Not applicable'}</p>
            <p>Version: {item.version}</p>
            <p>Checklist: {item.checklistId}</p>
            <p>Reviewed by: {item.reviewerId}</p>
            {item.knownAt && <p>Recorded: {local(item.knownAt)}</p>}
            <p>Reason: {item.reason}</p>
          </details>}

          {item.sourceBlobIds.length > 0 && <details>
            <summary>Verified conditional evidence</summary>
            {item.sourceBlobIds.map(source =>
              <p key={source}>{source}</p>)}
          </details>}

          {item.status === 'applicability_unknown' &&
            <p>Request an authorized applicability review.</p>}

          {item.status === 'applicability_review_required' &&
            <p>The earlier decision no longer establishes readiness.
              Review the current checklist and authority.</p>}
        </article>
      )}

      <p className="muted">
        A supervisor decides on the <Link to={packetPath}>evaluation packet</Link> page which of these
        are needed. Packet readiness does not establish submission,
        acceptance, distribution or receipt.
      </p>
    </section>

    <section className="evaluation-panel">
      <h2>Health evidence readiness</h2>
      <strong>{data.decision.blocked ? 'Blocked' : 'Health evidence requirement satisfied'}</strong>
      {data.decision.blocked && <p>Missing independently verified signed health evidence.</p>}
      <p>Referral date: {data.referralDate}</p>
      <p>Current as of {local(data.knownAt)}</p>
      <h3>Next action</h3>
      <EvaluationResponsibility data={data} context={context} />
      {!data.decision.blocked
        ? <p>Continue the authorized packet workflow. Other packet requirements still apply.</p>
        : <>
          {data.responsibility.status === 'resolved' &&
            <p>Eligible evaluator: {data.responsibility.ownerId}</p>}
          {data.responsibility.status === 'unassigned' &&
            <p role="alert">No current authorized evaluator assignment.</p>}
          {data.responsibility.status === 'ambiguous' &&
            <p role="alert">Multiple eligible evaluators. Explicit owner selection is required.</p>}
          {!data.responsibility.hasOpenTask &&
            <p>Evaluation follow-up assignment is outstanding.</p>}
          <p>Evaluation staff obtain the missing evidence.
            Independent verification is required. The coordinator
            monitors the original referral deadline.</p>
        </>}
    </section>
    </>}
    <EvaluationEvidence data={data} local={local} />
  </div>;
}

function PathwayEvidence({ item }: { item: PathwayItem }) {
  return <article className="evaluation-record" data-pathway-item={item.id}>
    <h4>{item.label}</h4>
    <p><strong>{({
      verified: 'Independently verified',
      not_verified: 'Verification required',
      restricted: 'Separate consent scope required',
      review_required: 'Multiple sources require review'
    })[item.status]}</strong></p>
    {item.sourceBlobIds.length > 0 && <details>
      <summary>Registered source references</summary>
      {item.sourceBlobIds.map(source => <p key={source}>{source}</p>)}
    </details>}
  </article>;
}

function EvaluationResponsibility({ data, context }: {
  data: EvaluationData;
  context: WorkspaceContext;
}) {
  const [submitted, setSubmitted] = useState(false);
  const [notice, setNotice] = useState('');
  const locked = useRef(false);
  const responsibility = data.responsibility;

  async function submit(action: 'claim' | 'complete') {
    if (locked.current) return;

    if (action === 'claim' &&
        (!responsibility.canClaim || !data.packetDeadline)) return;

    if (action === 'complete' &&
        (!responsibility.canComplete ||
          data.verifiedEvidence.length !== 1)) return;

    locked.current = true;
    setSubmitted(true);
    setNotice('');

    try {
      await browserRequest(
        `/api/workspace/cases/${encodeURIComponent(data.caseId)}/evaluation/${action}`,
        {
          method: 'POST',
          body: action === 'claim' ? {} : {
            sourceBlobId: data.verifiedEvidence[0].sourceBlobId
          },
          csrf: context.session.csrfToken,
          write: {
            key: crypto.randomUUID(),
            version: String(responsibility.assignmentVersion)
          }
        }
      );

      setNotice('Review the saved submission before continuing.');
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) {
        context.onSessionExpired();
        return;
      }

      setNotice(
        'Assignment not confirmed. Check submission recovery and refresh before trying again.'
      );
    }
  }

  return <div className="evaluation-record">
    <h4>Evaluation follow-up responsibility</h4>

    {responsibility.persistedOwnerId && <>
      <p>Recorded evaluator: {responsibility.persistedOwnerId}</p>
      <p>Assignment version: {responsibility.assignmentVersion}</p>
      <p>Original packet deadline: {responsibility.assignedPacketDueDate}</p>

      {!responsibility.persistedOwnerCurrentlyEligible &&
        <p role="alert">
          The recorded evaluator is no longer eligible.
          Responsibility requires review.
        </p>}

      {responsibility.completion && <>
        <p role="status">Health-evidence follow-up completed.</p>
        <p>Completed by: {responsibility.completion.ownerId}</p>
        <p>Verified source: {responsibility.completion.sourceBlobId}</p>
        <p className="muted">
          Completion does not authorize packet submission.
        </p>
      </>}

      {responsibility.hasOpenTask &&
        responsibility.persistedOwnerCurrentlyEligible &&
        <p role="status">
          {data.decision.blocked
            ? 'Evaluation follow-up assigned.'
            : 'Verified evidence recorded. Follow-up disposition remains pending.'}
        </p>}
    </>}

    {responsibility.canClaim && data.packetDeadline &&
      <>
        <p>Accept responsibility for obtaining the required
          verification. This does not authorize you to
          independently approve your own evidence.</p>
        <button className="primary-button"
          disabled={submitted}
          onClick={() => void submit('claim')}>
          Accept evaluation follow-up
        </button>
      </>}

    {responsibility.canComplete && <>
      <p>
        Confirm that the assigned health-evidence follow-up is resolved
        using the independently verified document.
      </p>
      <button className="primary-button"
        disabled={submitted}
        onClick={() => void submit('complete')}>
        Complete health-evidence follow-up
      </button>
    </>}

    {notice && <p role="status">{notice}</p>}

    <p className="muted">
      The coordinator retains the original monitoring
      commitment. No historical task or deadline is rewritten.
    </p>
  </div>;
}

function EvaluationEvidence({ data, local }: {
  data: EvaluationData; local: (value: string) => string;
}) {
  return <>
    <section className="evaluation-panel">
      <h2>Consent purpose and scope</h2>
      {!data.consentAccess
        ? <p>Consent details require a separate authorized assignment.</p>
        : data.consents.length === 0
          ? <p>No consent records are available.</p>
          : data.consents.map(c => <article className="evaluation-record" key={c.id}>
            <h3>{c.purpose}</h3>
            <p>Service: {c.serviceId}</p>
            <p>Recipients: {c.recipients.join(', ') || 'None recorded'}</p>
            <p>Permitted fields: {c.fields.join(', ') || 'None recorded'}</p>
            <p>Channel: {c.channel}</p>
            <p>Signed: {local(c.signedAt)}</p>
            <p>{c.revokedAt ? `Revoked: ${local(c.revokedAt)}` : 'No revocation recorded'}</p>
            <p>Decision authority: {c.currentAuthorityStatus === 'authority_current'
              ? 'Current reviewed authority (not transfer approval)'
              : c.currentAuthorityStatus === 'withdrawn' ? 'Withdrawn'
              : 'Review required — do not rely on this consent'}</p>
            <p>Evidence: {c.evidenceBlobId} | Version {c.version}</p>
          </article>)}
    </section>
    <section className="evaluation-panel">
      <h2>Independently verified evidence</h2>
      <p>Reported facts alone do not establish signed clinical evidence.</p>
      {data.verifiedEvidence.length === 0
        ? <p>No qualifying verified health evidence is available.</p>
        : data.verifiedEvidence.map(e => <article className="evaluation-record"
            key={e.sourceBlobId}>
            <strong>Verified signed health evidence</strong>
            <p>Source reference: {e.sourceBlobId}</p>
          </article>)}
    </section>
    <section className="evaluation-panel">
      <h2>Existing follow-up commitments</h2>
      {data.followups.length === 0 && <p>No health-evidence follow-up recorded.</p>}
      {data.followups.map(task => <article className="evaluation-record" key={task.id}>
        <strong>Obtain signed health evidence</strong>
        <p>Recorded owner: {task.ownerId}</p>
        {!task.ownerCurrentlyEligible &&
          <p className="muted">
            Historical ownership retained.
            {task.status === 'open' &&
              ' Current evaluation assignment requires review.'}
          </p>}
        <p>Due: {local(task.dueAt)}</p>
        <p>Status: {task.status}</p>
        <p>Deadline basis: {task.deadlineBasis}</p>
      </article>)}
      <p>Follow-up ownership and independent verification remain separate responsibilities.</p>
    </section>
  </>;
}
