import { browserRequest } from './auth';
import type { CallFacts } from './callFacts';

export interface Fact {
  id: string;
  text: string;
  attributedTo: string;
}

export interface PaponeContent {
  purpose: string | null;
  action: string | null;
  participantResponse: string | null;
  outcome: string | null;
  nextSteps: string | null;
  evidence: string | null;
  participantId: string | null;
  contactRecipientId: string | null;
  evidenceEventId: string | null;
}

export interface PaponeNote {
  content: PaponeContent;
  serviceRecipientId: string;
  serviceRecipientName: string | null;
  participantName: string | null;
  contactRecipientName: string | null;
  authorName: string | null;
  authorTitle: string;
  commitmentFactId: string | null;
  commitmentDueAt: string | null;
  signatureStatus: 'unsigned';
  signedAt: null;
}

export interface CaseEvent {
  id: string;
  kind: string;
  authorId: string;
  participantId: string | null;
  previousEventId: string | null;
  stamp: { createdAt: string };
  papone?: PaponeNote | null;
  channel: string;
  start: string | null;
  end: string | null;
  businessEffectiveAt: string;
  systemKnownAt: string;
  confirmedFacts: Fact[];
  sourceBlobId: string | null;
}

export interface CaseTask {
  id: string;
  kind: string;
  ownerId: string;
  serviceId: string | null;
  dueAt: string;
  deadlineBasis: string;
  status: string;
  version: number;
  closingEvidenceEventId: string | null;
}

export interface PaponeSigningReview {
  eventId: string;
  reviewId: string;
  version: number;
  decision: 'verified' | 'rejected';
  reviewedAt: string;
  reviewerId: string;
  signerId: string | null;
  signedAt: string | null;
  signingSystem: string | null;
  policyId: string | null;
  policyVersion: number | null;
  status: 'verified_external_evidence' | 'rejected' | 'review_required';
}

export interface IntakeCompletionItem {
  taskId: string;
  status: 'not_reported' | 'review_required' | 'ready' | 'shared_evidence_hold'
    | 'closed_historical' | 'reconciliation_required' | 'reconciled_historical' | 'reconciliation_rejected';
  readyEventIds: string[];
}

export interface CaseSnapshot {
  caseId: string;
  childName: string | null;
  referralDate: string;
  status: string;
  timeZone: string;
  scopes: string[];
  knownAt: string;
  evaluationDelay: {
    reason: 'missing_signed_health_evidence' | 'health_evidence_review_required';
    packetDueDate: string | null;
    followupAssignable: boolean;
  } | null;
  // Whether the family moved after the latest plan was signed.
  planAddress?: 'same' | 'different' | 'unknown' | null;
  // Set while the check of this assignment is still to do.
  assignmentCheck?: 'waiting' | 'late' | 'problem' | null;
  // What to check before a call. Only the coordinator of the case gets it.
  facts?: CallFacts | null;
  referralRouting?: {
    status: 'ordinary_referral' | 'late_referral_review_required'
      | 'late_eligibility_review_required' | 'age_boundary_review_required'
      | 'identity_review_required' | 'policy_review_required';
    originalReferralDate: string;
    lateReferralCutoff: string | null;
    policyId: string | null;
    policyVersion: number | null;
    sourceDocumentId: string | null;
    sourceSection: string | null;
    policyKnownAt: string;
  } | null;
  intakeActivity?: { eventId: string; kind: string; channel: string; occurredOn: string }[] | null;
  intakeCompletion?: IntakeCompletionItem[] | null;
  // What was agreed for a follow-up task, by task ID.
  commitments?: Record<string, string> | null;
  paponeHistory?: CaseEvent[];
  paponeSigningReviews: PaponeSigningReview[];
  history: {
    events: CaseEvent[];
    tasks: CaseTask[];
    plans: {
      id: string;
      version: number;
      effectiveFrom: string;
      effectiveTo: string | null;
      documentBlobId: string;
    }[];
    consents: {
      id: string;
      version: number;
      purpose: string;
      serviceId: string;
      signedAt: string;
      revokedAt: string | null;
      evidenceBlobId: string;
      currentAuthorityStatus: string;
    }[];
  };
}

export interface StaffingPlanning {
  status: string;
  businessDate: string;
  recordedWeeklyVisits: number | null;
  currentWeeklyVisits: number | null;
  authorizationId: string | null;
  authorizationVersion: number | null;
  authorizationStartOn: string | null;
  authorizationEndOn: string | null;
  originalScheduleStillBound: boolean;
  canPrepareStaffing: boolean;
}

export interface StaffingSlot { day: number; start: string; end: string }
export interface StaffingReportProjection {
  coverage: {
    status: string;
    potentialVisits: number | null;
    remainingPotentialVisits: number | null;
    familySelectedVisits: number | null;
    remainingSelectedVisits: number | null;
    competingSlots: boolean;
    unidentifiedPractitionerOffers: number;
    commonAvailableFrom: string | null;
  };
  preferenceVersion: number;
  preferenceRequiresReview: boolean;
  preference: { version: number; participantId: string; knownAt: string;
    preferences: { sourceEventId: string; allowedModes: string[];
      allowedLocations: string[]; availability: StaffingSlot[];
      requiredLanguage: string } } | null;
  offers: { revision: number; current: boolean; sourceCurrent: boolean;
    response: string; canRespond: boolean;
    offer: { providerId: string; practitionerId: string | null; mode: string;
      location: string; languages: string[]; visits: StaffingSlot[];
      availableFrom: string; expiresAt: string; sourceEventId: string };
    match: { status: string; matchingVisits: number | null; remainingVisits: number | null;
      practitionerIdentified: boolean } }[];
}

export interface StaffingDeliveryEntry {
  version: number;
  offerRevision: number;
  providerId: string;
  practitionerId: string | null;
  participantId: string;
  sourceEventId: string;
  knownAt: string;
  replacesDisruptionEventId?: string | null;
  report: {
    state: string;
    reportedAt: string;
    plannedStart: string | null;
  };
}

export interface StaffingTimingDeadline {
  activity: string;
  anchor: string;
  due: string;
  policyId: string;
  policyVersion: number;
  sourceDocumentId: string;
  sourceSection: string;
}

export interface StaffingTimingAnchors {
  parentSignatureOn: string | null;
  writtenConsentOn: string | null;
  projectedInitiationOn: string | null;
  laterProjectionOn: string | null;
  laterProjectionReference: string | null;
  deviceApplicability: string;
}

export interface StaffingEvidenceFinding {
  targetEventId: string;
  kind: string;
  version: number;
  status: string;
  reviewId: string;
  knownAt: string;
}

export interface StaffingTimingEntry {
  version: number;
  planId: string;
  planVersion: number;
  authorizationId: string | null;
  authorizationVersion: number | null;
  anchors: StaffingTimingAnchors;
  calculation: {
    nycExpectation: StaffingTimingDeadline | null;
    stateOutsideLimit: StaffingTimingDeadline | null;
    earliestOrdinaryPolicyDate: string | null;
    originalAuthorizedStart: string | null;
    reviewReasons: string[];
  };
  sourceReference: string;
  sourceEventId: string;
  reportedAt: string;
  knownAt: string;
}

export interface StaffingOutreachEntry {
  version: number;
  planId: string;
  planVersion: number;
  authorizationId: string | null;
  authorizationVersion: number | null;
  searchRevision: number;
  ownerId: string;
  sourceEventId: string;
  knownAt: string;
  capacityLeadOnly: boolean;
  report: {
    recipientId: string;
    channel: string;
    recipientApprovalReference: string;
    channelApprovalReference: string;
    disclosureBasis: string;
    recipientAndChannelConfirmed: boolean;
    noIdentifyingInformationConfirmed: boolean;
    outcome: string;
    reportedAt: string;
    internalNote: string;
  };
}

export interface StaffingService {
  outreach: {
    version: number;
    sourceReviewRequired: boolean;
    genericInquiry: string;
    identifyingDisclosureAllowed: boolean;
    history: StaffingOutreachEntry[];
  };
  timingReports: {
    version: number;
    sourceReviewRequired: boolean;
    original: StaffingTimingEntry | null;
    history: StaffingTimingEntry[];
    evidence: StaffingEvidenceFinding[];
    currentReview: {
      status: string;
      allRequiredEvidenceReviewed: boolean;
      evidenceReviewedOrdinaryDate: string | null;
      outstandingKinds: string[];
      exceptionDisposition: string | null;
      exceptionReviewId: string | null;
    } | null;
    originalReview: {
      status: string;
      allRequiredEvidenceReviewed: boolean;
      evidenceReviewedOrdinaryDate: string | null;
      outstandingKinds: string[];
      exceptionDisposition: string | null;
      exceptionReviewId: string | null;
    } | null;
  };
  startTiming: {
    originalPlanSignedAt: string | null;
    originalAuthorizedStartOn: string | null;
    originalAuthorizedEndOn: string | null;
    policyReviewRequired: boolean;
    reason: string;
  };
  delivery: {
    version: number;
    requiresReview: boolean;
    history: StaffingDeliveryEntry[];
    evidence: StaffingEvidenceFinding[];
    replacement: {
      required: boolean;
      searchOpen: boolean;
      reason: string | null;
      sourceEventId: string | null;
      knownAt: string | null;
      disruptions: {
        version: number;
        offerRevision: number;
        providerId: string;
        sourceEventId: string;
        state: string;
        reportedAt: string;
        knownAt: string;
        resolved: boolean;
        status: string;
        verifiedReplacementSourceIds: string[];
      }[];
    };
  };
  reports: StaffingReportProjection;
  planning: StaffingPlanning;
  tasks: {
    id: string;
    status: string;
    dueAt: string;
    ownerId: string;
    deadlineBasis: string;
  }[];
  serviceId: string;
  discipline: string;
  frequency: string;
  durationMinutes: number;
  mode: string;
  location: string;
  planId: string;
  planVersion: number;
  authorizationId: string | null;
  authorizationVersion: number | null;
  firstVisitEvidenceEventId: string | null;
  recordedStatus: string;
  effectiveStatus: string;
  firstVisitConfirmed: boolean;
  firstVisitOn: string | null;
  needsFirstVisitReview: boolean;
  confirmationRequiresReview: boolean;
  staffingHistory: {
    requiresReview: boolean;
    latest: {
      state: string;
      revision: number;
      operation: string;
      providerId: string | null;
      evidenceEventId: string;
      knownAt: string;
    } | null;
  };
}

export function workspacePath(caseId: string): string {
  return `/api/workspace/cases/${encodeURIComponent(caseId)}`;
}

export function readCase(caseId: string, signal?: AbortSignal) {
  return browserRequest<CaseSnapshot>(
    `${workspacePath(caseId)}/coordinator`, { signal });
}

export interface MonitoringServiceBinding {
  serviceId: string;
  planId: string;
  planVersion: number;
  authorizationId: string | null;
  authorizationVersion: number | null;
}

export interface MonitoringServiceResponse {
  binding: MonitoringServiceBinding;
  delivery: string;
  missedVisits: string;
  satisfaction: string;
  reportedFacts: string | null;
}

export interface MonitoringConcern {
  id: string;
  question: string;
  openedVersion: number;
  openedAt: string;
}

export interface MonthlyMonitoringEntry {
  version: number;
  reportMonth: string;
  ownerId: string;
  sourceEventId: string;
  knownAt: string;
  roster: MonitoringServiceBinding[];
  report: {
    contactOutcome: string;
    participantId: string | null;
    reportedAt: string;
    contactFacts: string;
    services: MonitoringServiceResponse[];
    dailyRoutines: string | null;
    familyStrategies: string | null;
    requestedSupport: string | null;
    pendingServices: string | null;
    preschoolPlanning: string | null;
    coordinationConcerns: string | null;
    newConcern: string | null;
    resolutions: {
      concernId: string;
      reportedResolution: string;
    }[];
    nextContactOn: string;
    nextContactBasis: string;
  };
  openConcerns: MonitoringConcern[];
}

export interface MonthlyMonitoring {
  version: number;
  currentMonth: string;
  status: string;
  sourceReviewRequired: boolean;
  currentConversation: MonthlyMonitoringEntry | null;
  nextContactOn: string | null;
  nextContactBasis: string | null;
  nextContactOwnerId: string | null;
  nextContactOverdue: boolean;
  openConcerns: MonitoringConcern[];
  history: MonthlyMonitoringEntry[];
  currentRoster: MonitoringServiceBinding[];
  rosterStatus: string;
}

export function readStaffing(caseId: string, signal?: AbortSignal) {
  return browserRequest<{
    knownAt: string;
    decision: { services: StaffingService[]; monitoring: MonthlyMonitoring };
  }>(`${workspacePath(caseId)}/staffing`, { signal });
}
